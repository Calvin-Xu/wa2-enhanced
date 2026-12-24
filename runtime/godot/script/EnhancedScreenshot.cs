// SPDX-License-Identifier: MIT
// A separate render of the live canvas; the visible toolbar is never hidden.
using Godot;
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

public partial class EnhancedScreenshot : Node
{
    private const uint ExcludedLayer = 1u << 19;
    public static string DirectoryPath => Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(), "screenshots");
    public static void Exclude(CanvasItem item) => item.VisibilityLayer = ExcludedLayer;
    public bool Busy => capture != null || writer != null;
    public string LastSavedPath { get; private set; }
    public string LastError { get; private set; }
    private SubViewport capture;
    private Wa2EngineMain engine;
    private Task<string> writer;
    private CancellationTokenSource writerCancellation;
    private EnhancedScreenshotReadback readback;
    public sealed record ReadbackTiming(double SubmitMilliseconds, double MaximumPollMilliseconds,
        double MapMilliseconds, double CopyMilliseconds, int FencePolls, int CopyThread, int RenderThread);
    public ReadbackTiming LastReadback { get; private set; }
    public double EncodeMilliseconds { get; private set; }
    public int EncodeThread { get; private set; }
    private string format, folder, filename, workspace, uv;
    private int quality;
    private Vector2I extent;
    private bool cancelled;
    private bool drawn;
    private ulong requestedAt;
    private CanvasLayer noticeLayer;
    private Label notice;
    private double noticeRemaining;

    public override void _Ready()
    {
        RenderingServer.FramePreDraw += BeforeDraw;
        RenderingServer.FramePostDraw += AfterDraw;
        noticeLayer = new CanvasLayer { Name = "ScreenshotNotice", Layer = 129 };
        AddChild(noticeLayer);
        notice = new Label { Visible = false, MouseFilter = Control.MouseFilterEnum.Ignore,
            Position = new Vector2(16, 16) };
        EnhancedUiTheme.Attach(notice); noticeLayer.AddChild(notice);
        workspace = ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString();
        uv = ProjectSettings.GetSetting("wa2/enhanced_uv", "").AsString();
        EnhancedScreenshotCodec.Warmup(workspace, uv);
    }

    private static bool Eligible(Wa2EngineMain value) => EnhancedRuntime.Enabled &&
        GodotObject.IsInstanceValid(value) && value.IsInsideTree() && value == Wa2EngineMain.Engine &&
        value.State == Wa2EngineMain.GameState.GAME && value.Script != null && value.CoreFault == null &&
        !value.IsMoviePending && !value.VideoPlayer.IsPlaying && !EnhancedArtwork.HeldSavedArtwork &&
        !EnhancedLookup.GameplayBlocked && !EnhancedRouteChartOverlay.IsOpen &&
        value.UiMgr.UiQueue.Count > 0 && value.UiMgr.UiQueue.Peek() == value.AdvMain;

    public bool Request(Wa2EngineMain value)
    {
        if (Busy || !Eligible(value)) return false;
        if (EnhancedRuntime.ScreenshotFormat != "heic" && !EnhancedScreenshotCodec.IsReady)
        {
            if (EnhancedScreenshotCodec.PreparationError is string error)
                Failed(new IOException(error));
            else ShowNotice("スクリーンショットを準備中です。少し待って S を押してください");
            return false;
        }
        engine = value; LastSavedPath = null; LastError = null;
        requestedAt = Time.GetTicksMsec(); drawn = false; cancelled = false; LastReadback = null;
        format = EnhancedRuntime.ScreenshotFormat; quality = EnhancedRuntime.ScreenshotQuality;
        folder = DirectoryPath;
        filename = "WA2-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..8] +
            "." + EnhancedScreenshotCodec.Extension(format);
        extent = EnhancedRenderScale.Target(new Vector2I(1280, 720),
            EnhancedRuntime.RenderScale, EnhancedRenderScale.ScreenTransform(value));
        EnhancedFlowTrace.Mark("screenshot.request");
        Viewport source = value.GetViewport();
        capture = new SubViewport { Name = "CleanScreenshot", World2D = source.World2D,
            CanvasCullMask = ~ExcludedLayer, Disable3D = true, TransparentBg = false,
            CanvasItemDefaultTextureFilter = source.CanvasItemDefaultTextureFilter,
            CanvasItemDefaultTextureRepeat = source.CanvasItemDefaultTextureRepeat,
            Snap2DTransformsToPixel = source.Snap2DTransformsToPixel,
            Snap2DVerticesToPixel = source.Snap2DVerticesToPixel, Msaa2D = source.Msaa2D,
            HandleInputLocally = false, GuiDisableInput = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled };
        AddChild(capture);
        // Render after the main native window, whose context owns Godot's
        // offscreen framebuffers. A sibling Settings/backlog window otherwise
        // leaves its context current and the first capture can be empty.
        RenderingServer.ViewportSetParentViewport(capture.GetViewportRid(), default);
        ShowNotice("スクリーンショットを保存中…");
        return true;
    }

    private void BeforeDraw()
    {
        if (capture == null || drawn) return;
        if (!Eligible(engine)) { Cancel(); return; }
        // Map the engine's logical rectangle to its current rendering resolution.
        // Sharing the default canvas retains the scene compositor AND dialogue;
        // CanvasLayers (Enhanced controls and notices) belong to the live window.
        Vector2 size = engine.Size;
        if (!size.IsFinite() || size.X <= 0 || size.Y <= 0) { Cancel(); return; }
        capture.Size = extent;
        capture.CanvasTransform = Transform2D.Identity.Scaled(new Vector2(extent.X / size.X, extent.Y / size.Y)) *
            engine.GetGlobalTransform().AffineInverse();
        capture.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
        drawn = true;
    }

    private void AfterDraw()
    {
        if (capture == null || !drawn || readback != null) return;
        try
        {
            if (!Eligible(engine)) { Cancel(); return; }
            EnhancedFlowTrace.Mark("screenshot.readback.begin");
            readback = EnhancedScreenshotReadback.Begin(
                RenderingServer.ViewportGetTexture(capture.GetViewportRid()), extent);
            EnhancedFlowTrace.Mark("screenshot.readback.submitted");
        }
        catch (Exception ex) { Failed(ex); ReleaseCapture(); }
    }

    private void StartWriter(EnhancedScreenshotPixels pixels)
    {
        // This dedicated low-priority worker owns all CPU allocation, image
        // conversion and filesystem work. The helper is prewarmed at startup.
        // Never encode on the render thread or synchronously during a key event.
        var completed = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellationSource = new CancellationTokenSource();
        CancellationToken cancellation = cancellationSource.Token;
        string outputFolder = folder, name = filename, codec = format, root = workspace, executable = uv;
        int selectedQuality = quality; Vector2I size = extent;
        try
        {
            var worker = new System.Threading.Thread(() => {
                long started = Stopwatch.GetTimestamp();
                EncodeThread = System.Environment.CurrentManagedThreadId;
                EnhancedFlowTrace.Mark("screenshot.encode.begin");
                string saved = null; Exception failure = null;
                try { using (pixels) saved = Save(pixels, size, codec, selectedQuality, root, executable, outputFolder, name, cancellation); }
                catch (Exception ex) { failure = ex; }
                EncodeMilliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                EnhancedFlowTrace.Mark("screenshot.encode.end");
                if (failure == null) completed.TrySetResult(saved); else completed.TrySetException(failure);
            }) { IsBackground = true, Name = "WA2 screenshot encoder", Priority = ThreadPriority.BelowNormal };
            writerCancellation = cancellationSource;
            writer = completed.Task;
            try { worker.Start(); } catch (Exception ex) { pixels.Dispose(); completed.TrySetException(ex); }
        }
        catch { cancellationSource.Dispose(); throw; }
    }

    private static string Save(EnhancedScreenshotPixels pixels, Vector2I size, string format, int quality, string workspace, string uv, string folder, string name, CancellationToken cancellation)
    {
        string temporary = Path.Combine(folder, name + ".tmp");
        bool created = false;
        try
        {
            Directory.CreateDirectory(folder);
            using (var file = new FileStream(temporary, System.IO.FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
            {
                created = true;
                EnhancedScreenshotCodec.Encode(pixels, size, format, quality, workspace, uv, file, cancellation);
                if (file.Length == 0) throw new IOException("Screenshot encoding failed");
            }
            cancellation.ThrowIfCancellationRequested();
            string destination = Path.Combine(folder, name);
            File.Move(temporary, destination, overwrite: false);
            created = false;
            return destination;
        }
        finally { if (created) { try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
    }

    public override void _Process(double delta)
    {
        if (readback != null)
        {
            readback.Poll();
            if (readback.Pixels.IsCompleted)
            {
                // Retain only scalar diagnostics, never a completed Task whose
                // result would keep an entire4K pixel buffer alive after saving.
                LastReadback = new(readback.SubmitMilliseconds, readback.MaximumPollMilliseconds,
                    readback.MapMilliseconds, readback.CopyMilliseconds, readback.FencePolls,
                    readback.CopyThread, readback.RenderThread);
                try
                {
                    EnhancedScreenshotPixels pixels = readback.Pixels.GetAwaiter().GetResult();
                    EnhancedFlowTrace.Mark("screenshot.readback.end");
                    if (cancelled) pixels.Dispose();
                    else { try { StartWriter(pixels); } catch { pixels.Dispose(); throw; } }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Failed(ex); }
                finally { readback.Dispose(); readback = null; ReleaseCapture(); }
            }
        }
        if (writer?.IsCompleted == true)
        {
            try { LastSavedPath = writer.GetAwaiter().GetResult(); ShowNotice("スクリーンショットを保存しました"); }
            catch (Exception ex) { Failed(ex); }
            finally { writer = null; writerCancellation?.Dispose(); writerCancellation = null; }
        }
        if (capture != null && !cancelled && Time.GetTicksMsec() - requestedAt > 5000) Cancel();
        noticeRemaining = Math.Max(0, noticeRemaining - delta);
        notice.Visible = Busy || noticeRemaining > 0;
    }
    private void Failed(Exception ex)
    {
        LastError = ex.Message;
        GD.PushWarning("Screenshot failed: " + ex.Message);
        ShowNotice("スクリーンショットを保存できませんでした");
    }
    private void ShowNotice(string message) { notice.Text = message; noticeRemaining = 3; }
    private void Cancel()
    {
        cancelled = true;
        if (readback != null) readback.Cancel(); else ReleaseCapture();
        ShowNotice("画面の読み込み完了後に S を押してください");
    }
    private void ReleaseCapture()
    {
        if (GodotObject.IsInstanceValid(capture)) { capture.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled; capture.QueueFree(); }
        capture = null; engine = null; drawn = false;
    }
    public override void _ExitTree()
    {
        RenderingServer.FramePreDraw -= BeforeDraw;
        RenderingServer.FramePostDraw -= AfterDraw;
        try { readback?.DrainOnExit(); }
        catch (Exception ex) { GD.PushWarning("Screenshot readback shutdown failed: " + ex.Message); }
        finally
        {
            if (readback?.Pixels.IsCompletedSuccessfully == true) readback.Pixels.Result.Dispose();
            readback = null;
            try { ReleaseCapture(); }
            finally
            {
                // Shutdown only: cancel the helper and join its cleanup before exiting.
                writerCancellation?.Cancel();
                try { writer?.GetAwaiter().GetResult(); }
                catch (Exception ex) { if (writerCancellation?.IsCancellationRequested != true) GD.PushWarning("Screenshot failed: " + ex.Message); }
                writerCancellation?.Dispose(); writerCancellation = null;
                writer = null;
                EnhancedScreenshotCodec.Shutdown();
            }
        }
    }
}
