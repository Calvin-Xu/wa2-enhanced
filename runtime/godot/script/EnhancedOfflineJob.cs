// SPDX-License-Identifier: MIT
// One resumable offline job. No Godot objects are accessed by the I/O task.
using Godot;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

public partial class EnhancedOfflineJob : Node
{
    private static EnhancedOfflineJob current;
    private static string latestMessage = "準備完了";
    private static ProgressReader retainedProgress;
    private static EnhancedGlyphBake.Progress retainedGlyphProgress;
    private static bool glyphOnlyJob;
    private Process process;
    private Task job;
    private string model, component, roles, output, workspace, uv;
    private int outputScale;
    private string outputFormat;
    private string progressPath;
    private ProgressReader progressReader;
    private volatile bool done;
    private readonly object processGate = new();
    private volatile bool closing;
    private volatile bool cancellationRequested;
    private bool includeGlyphs, bakingGlyphs, vectorText;
    private EnhancedGlyphBake.Progress glyphProgress;
    private readonly CancellationTokenSource cancellation = new();
    public static void Start(Node parent, string selectedModel, string selectedComponent, string selectedRoles, bool prepareGlyphs = true)
    {
        if (EnhancedRuntime.OfflineRunning) return;
        if (EnhancedArtwork.ClearingCache || EnhancedVectorText.ClearingCache) { latestMessage = "キャッシュの消去が終わってから開始してください。"; return; }
        retainedGlyphProgress = null;
        glyphOnlyJob = selectedRoles == "glyphs";
        current = new EnhancedOfflineJob { model = selectedModel, component = selectedComponent, roles = selectedRoles,
            includeGlyphs = prepareGlyphs || selectedRoles == "glyphs",
            vectorText = EnhancedVectorText.Enabled &&
                (Wa2EngineMain.Engine == null || Wa2EngineMain.Engine.Lang == Wa2EngineMain.Language.JP),
            outputScale = EnhancedArtworkScale.Effective(selectedModel, EnhancedRuntime.OfflineScale),
            outputFormat = EnhancedRuntime.ArtworkFormat,
            output = EnhancedRuntime.ArtworkDirectory,
            workspace = ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString(),
            uv = ProjectSettings.GetSetting("wa2/enhanced_uv", "uv").AsString() };
        current.progressPath = Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(), "enhanced",
            "offline-progress-" + Guid.NewGuid().ToString("N") + ".json");
        retainedProgress = current.progressReader = new ProgressReader(current.progressPath);
        latestMessage = "事前生成を準備しています…"; EnhancedRuntime.SetOfflineRunning(true);
        parent.GetTree().Root.AddChild(current);
    }
    public override async void _Ready()
    {
        try
        {
            await EnhancedArtwork.QuiesceAsync();
            if (!IsInsideTree()) return;
            if (cancellationRequested) { latestMessage = "キャンセルしました"; done = true; return; }
            // Vector-replaced T0100 cells are excluded from neural work. A
            // menu/icon-only job must still prepare their finished text pairs.
            bool prepareTitlesOnly = !includeGlyphs && vectorText &&
                (roles == "all" || Array.IndexOf(roles.Split(','), "ui") >= 0);
            if (includeGlyphs || prepareTitlesOnly)
            {
                bakingGlyphs = true;
                // Text is prepared for the 3x/4K canvas independently of the
                // neural model's native scale and before GPU inference starts.
                await EnhancedGlyphBake.RunAsync(this, 3, cancellation.Token,
                    value => glyphProgress = retainedGlyphProgress = value, titlesOnly: prepareTitlesOnly);
                bakingGlyphs = false;
                if (!IsInsideTree()) return;
                if (cancellationRequested) { latestMessage = "キャンセルしました"; done = true; return; }
            }
            if (roles == "glyphs") { latestMessage = "文字と影の事前生成が完了しました"; done = true; return; }
            await EnhancedArtwork.PrepareArtworkStoreAsync(workspace, uv);
            if (!IsInsideTree()) return;
            if (cancellationRequested) { latestMessage = "キャンセルしました"; done = true; return; }
            job = Task.Run(Run);
        }
        catch (OperationCanceledException) { latestMessage = "キャンセルしました"; bakingGlyphs = false; done = true; }
        catch (Exception error) { latestMessage = "事前生成を開始できませんでした。"; GD.PushWarning("Enhanced offline setup: " + error.GetType().Name); done = true; }
    }
    private void Run()
    {
        Process child = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(progressPath));
            var start = new ProcessStartInfo(uv) { UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = workspace };
            foreach (string value in new[] { "run", "--offline", "--python", "3.12.8", Path.Combine(workspace, "tools", "enhanced_art_offline.py"),
                "run", "--component", component, "--roles", roles, "--model", model,
                "--scale", outputScale.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "--format", outputFormat, "--uv", uv,
                "--output", output, "--progress", progressPath })
                start.ArgumentList.Add(value);
            if (vectorText) start.ArgumentList.Add("--vector-text");
            start.Environment.Remove("PYTORCH_ENABLE_MPS_FALLBACK");
            lock (processGate)
            {
                if (closing || cancellationRequested) { latestMessage = "キャンセルしました"; return; }
                process = child = Process.Start(start) ?? throw new IOException("Offline process did not start");
            }
            Task stdout = child.StandardOutput.ReadToEndAsync(); Task stderr = child.StandardError.ReadToEndAsync();
            child.WaitForExit(); Task.WaitAll(stdout, stderr);
            latestMessage = child.ExitCode == 0 ? "事前生成の処理が終了しました" : "事前生成が中断しました。状態を確認してください。";
        }
        catch (Exception error) { latestMessage = "事前生成でエラーが発生しました。"; System.Diagnostics.Debug.WriteLine(error.GetType().Name); }
        finally
        {
            lock (processGate) { child?.Dispose(); process = null; }
            // The worker retains the terminal report before the node is freed.
            progressReader.Finish();
            done = true;
        }
    }
    public static void Cancel()
    {
        if (!EnhancedRuntime.OfflineRunning || retainedProgress == null) return;
        if (GodotObject.IsInstanceValid(current)) { current.cancellationRequested = true; current.cancellation.Cancel(); }
        retainedProgress.RequestCancellation();
    }
    public static (double Completed, double Total, string Text) Status()
    {
        if (GodotObject.IsInstanceValid(current) && current.bakingGlyphs && !current.done)
        {
            var p = current.glyphProgress;
            if (p == null) return (0, 1, "文字と影の対象を確認中…");
            string eta = p.Completed > 0 && p.Total > p.Completed
                ? " · 残り約 " + TimeSpan.FromSeconds(p.ElapsedSeconds * (p.Total - p.Completed) / p.Completed).ToString(@"hh\:mm\:ss") : "";
            return (p.Completed, p.Total, $"文字と影 · {p.Completed} / {p.Total} · 再利用 {p.Reused}{eta}");
        }
        if (glyphOnlyJob && retainedGlyphProgress != null)
            return (retainedGlyphProgress.Completed, retainedGlyphProgress.Total, latestMessage);
        return retainedProgress?.Status(latestMessage) ?? (0, 1, latestMessage);
    }
    public override void _Process(double delta)
    {
        if (!done) return;
        progressReader.Stop();
        EnhancedRuntime.SetOfflineRunning(false); QueueFree();
    }
    public override void _ExitTree()
    {
        cancellationRequested = true;
        cancellation.Cancel();
        if (ReferenceEquals(current, this)) current = null;
        closing = true;
        progressReader.Stop();
        if (!done) progressReader.RequestCancellation();
        // Shutdown must retain the existing kill-before-return guarantee:
        // Godot may terminate managed workers immediately after _ExitTree.
        lock (processGate)
        {
            try { if (process != null && !process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (System.ComponentModel.Win32Exception) { }
        }
    }

    // A reader is owned by one immutable job path. In-flight reads or cancel
    // writes for an old job can never publish into the next job's status.
    private sealed class ProgressReader
    {
        private sealed record Snapshot(double Completed, double Total, string Text, bool Terminal);
        private readonly string path;
        private readonly object gate = new();
        private Snapshot snapshot;
        private bool stopped;
        private long nextRead;
        private int reading, cancellationQueued;
        private string cancellationError;

        public ProgressReader(string path) { this.path = path; }

        public (double Completed, double Total, string Text) Status(string fallback)
        {
            bool launch = false;
            Snapshot value;
            string error;
            lock (gate)
            {
                long now = System.Environment.TickCount64;
                if (!stopped && now >= nextRead && Interlocked.CompareExchange(ref reading, 1, 0) == 0)
                { nextRead = now + 500; launch = true; }
                value = snapshot; error = cancellationError;
            }
            if (launch) _ = Task.Run(() =>
            {
                try
                {
                    Snapshot result = Read();
                    lock (gate) { if (!stopped && result != null) snapshot = result; }
                }
                finally { Interlocked.Exchange(ref reading, 0); }
            });
            return (value?.Completed ?? 0, value?.Total ?? 1, error ?? value?.Text ?? fallback);
        }

        public void Stop() { lock (gate) stopped = true; }

        // Called only on the job's I/O worker, never by Status/_Process.
        public void Finish()
        {
            Snapshot result = Read();
            lock (gate)
            {
                stopped = true;
                // A helper that exits before publishing its terminal report
                // must show the launcher's exit result, not stale "running".
                snapshot = result?.Terminal == true ? result : null;
                cancellationError = null;
            }
        }

        public void RequestCancellation()
        {
            if (Interlocked.CompareExchange(ref cancellationQueued, 1, 0) != 0) return;
            _ = Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using var file = new FileStream(path + ".cancel", FileMode.OpenOrCreate, System.IO.FileAccess.Write, FileShare.Read);
                    lock (gate) { if (!stopped) cancellationError = null; }
                }
                catch (Exception failure) when (failure is IOException || failure is UnauthorizedAccessException)
                {
                    lock (gate)
                    {
                        if (!stopped) cancellationError = "キャンセルを要求できませんでした。保存先を確認してください。";
                    }
                    Interlocked.Exchange(ref cancellationQueued, 0);
                }
            });
        }

        private Snapshot Read()
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists || info.Length > 65536 || info.LinkTarget != null) return null;
                // Keep the read bounded even if a producer replaces the file
                // between the metadata check and opening it.
                using var file = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                byte[] buffer = new byte[65537];
                int length = 0, read;
                while (length < buffer.Length && (read = file.Read(buffer, length, buffer.Length - length)) != 0) length += read;
                if (length > 65536) return null;
                using var doc = JsonDocument.Parse(buffer.AsMemory(0, length)); var r = doc.RootElement;
                if (r.GetProperty("schema").GetString() != "wa2.enhanced-art-offline-progress.v1") return null;
                double count = r.GetProperty("completed").GetDouble(), total = r.GetProperty("total").GetDouble();
                if (!double.IsFinite(count) || !double.IsFinite(total) || count < 0 || total < 0 || count > total) return null;
                string state = r.GetProperty("state").GetString();
                string stateText = state switch {
                    "planning" => "対象を確認中", "starting" => "モデルを準備中", "running" => "生成中",
                    "cancelling" => "キャンセル中", "cancelled" => "キャンセル済み", "complete" => "完了",
                    "failed" => "エラー", _ => "処理中"
                };
                string eta = r.TryGetProperty("eta_seconds", out var seconds) && seconds.ValueKind == JsonValueKind.Number &&
                    double.IsFinite(seconds.GetDouble()) && seconds.GetDouble() >= 0 && seconds.GetDouble() < TimeSpan.MaxValue.TotalSeconds
                    ? " · 残り約 " + TimeSpan.FromSeconds(seconds.GetDouble()).ToString(@"hh\:mm\:ss") : "";
                string error = r.TryGetProperty("error", out var fault) && fault.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(fault.GetString())
                    ? "\n生成を完了できませんでした。空き容量・保存先・モデルの配置を確認してください。" : "";
                return new Snapshot(count, total, $"画像 · {stateText} · {count:0} / {total:0}{eta}{error}",
                    state is "complete" or "cancelled" or "failed");
            }
            catch (Exception) { return null; }
        }
    }
}
