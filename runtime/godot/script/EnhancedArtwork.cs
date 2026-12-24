// SPDX-License-Identifier: MIT
// Enhanced presentation only: original resources/geometry remain authoritative.
// Scene/GPU objects stay on main; a bounded worker owns independent CPU Images.
using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
using File = System.IO.File;

public partial class EnhancedArtwork : Node
{
    private static readonly StringName CurTextureParameter = "cur_texture";
    private static readonly StringName NextTextureParameter = "next_texture";
    private static bool IsArtworkShader(Shader shader) => GodotObject.IsInstanceValid(shader) &&
        (shader.ResourcePath.EndsWith("/mask.gdshader", StringComparison.Ordinal) ||
         shader.ResourcePath.EndsWith("/bg_mask.gdshader", StringComparison.Ordinal));
    private static bool IsBackgroundMaskShader(Shader shader) => GodotObject.IsInstanceValid(shader) &&
        shader.ResourcePath.EndsWith("/bg_mask.gdshader", StringComparison.Ordinal);
    private const long TextureBudget = 256L << 20, InputBudget = 128L << 20;
    private const int ResultMetadataLimit = 64; // Bound cheap stale/refusal work per presentation frame.
    private const int ResidentTextureLimit = 256; // Many small UI cells share the same byte budget.
    // Waiting originals only: inference remains serial and uploads retain the
    // same 256 MiB budget. A longer reading pause can warm more sprite variants.
    private const int PrefetchQueueLimit = 8;
    private const int UiWarmRequestLimit = 64, UiWarmPixelLimit = 16384, UiWarmAxisLimit = 256;
    private const int OrdinaryInputLimit = 16 << 20, InputLimit = 18 << 20, OutputLimit = 80 << 20;
    private sealed class Source
    {
        public int Width, Height;
        public string Hash, Path;
        public bool TallTrusted;
        public (string Hash, int Width, int Height, string Model, string Weights) KeyContext;
        public readonly Dictionary<(int Scale, string Format), string> Keys = new();
    }
    // Native instance IDs survive recreation/collection of managed wrappers.
    // The registry does not retain the original resource itself.
    private static readonly Dictionary<ulong, Source> sources = new();
    private static readonly Dictionary<ulong, Vector2I> previews = new();

    // Presentation-only snapshots from the existing save-preview constructors.
    // This is separate from trusted story resources and the generic UI loader.
    public static Texture2D PreparePreview(Image image, ImageTexture texture, bool prewarm = false)
    {
        if (!EnhancedRuntime.Available || image == null || texture == null ||
            image.GetSize() != new Vector2I(256, 144) || texture.GetSize() != new Vector2(256, 144)) return texture;
        if (previews.Count >= 256)
        {
            var expired = new List<ulong>();
            foreach (ulong id in previews.Keys)
                if (GodotObject.InstanceFromId(id) == null) expired.Add(id);
            foreach (ulong id in expired) previews.Remove(id);
        }
        ulong identity = texture.GetInstanceId();
        if (previews.Count < 256 || previews.ContainsKey(identity)) previews[identity] = new Vector2I(256, 144);
        if (GodotObject.IsInstanceValid(currentHost) && !image.HasMipmaps() &&
            currentHost.TryUiSource(texture, out var ui))
        {
            // The caller already owns these CPU pixels. Register their exact
            // RGBA identity now so a reused preview can bind a resident result
            // on its first draw, without a new texture readback/hash cycle.
            using Image rgba = Image.CreateFromData(256, 144, false, image.GetFormat(), image.GetData());
            rgba.Convert(Image.Format.Rgba8);
            byte[] pixels = rgba.GetData();
            if (pixels.Length == 256 * 144 * 4)
            {
                var region = new Rect2I(0, 0, 256, 144);
                ui.Crops[region] = new Source { Width = 256, Height = 144, Path = ui.Path, Hash = Hash(pixels) };
                if (prewarm) currentHost.RegisterUiWarm(texture, ui, region);
            }
        }
        return PrepareUi(texture);
    }

    // UI registration stays separate from story shader eligibility. A registered
    // story image used by a gallery is a whole-image candidate; other textures
    // must match the component/name/extent public UI metadata before wrapping.
    private sealed class UiSource
    {
        public string Component, Path;
        public int Width, Height;
        public EnhancedUiArtworkPolicy.Asset Policy;
        public bool TallTrusted;
        public readonly Dictionary<Rect2I, Source> Crops = new();
        public readonly HashSet<Rect2I> Refused = new();
    }
    private readonly record struct UiRequest(ulong Identity, Rect2I Region);
    // Explicit toolbar cells only. Native identities are weak: no Texture2D or
    // owner is retained, and dead resources are removed before reconciliation.
    private readonly List<UiRequest> uiWarmRequests = new();
    private readonly HashSet<UiRequest> uiWarmRegistered = new(), uiWarmAttempted = new();
    private readonly HashSet<string> uiWarmKeys = new(), uiWarmMissKeys = new();
    private long uiWarmHits, uiWarmMisses;
    private long uiInputPreparedFrame = -1;
    private readonly Dictionary<ulong, UiSource> uiSources = new();
    private readonly Queue<UiRequest> uiRequests = new();
    private readonly HashSet<UiRequest> uiRequested = new();
    private readonly List<WeakReference<CanvasItem>> uiNodes = new();
    private readonly HashSet<ulong> uiNodeIds = new();
    private EnhancedUiArtworkPolicy uiPolicy;
    // Cache only topology and visit order. Textures, materials and shader
    // identities are still inspected each frame, including invisible layers.
    private readonly List<Node> sceneNodes = new();
    private readonly Stack<Node> sceneTraversal = new();
    private Node sceneRoot;
    private bool sceneTopologyDirty = true;
    private long nextUiScan;
    private string uiReadyWeight;

    public static Texture2D PrepareUi(Texture2D texture, string path = null)
    {
        if (texture == null || !GodotObject.IsInstanceValid(texture)) return texture;
        Texture2D original = EnhancedUiArtwork.Original(texture);
        if (path != null && original is not AtlasTexture) original.ResourceName = Path.GetFileName(path).ToLowerInvariant();
        return GodotObject.IsInstanceValid(currentHost) ? currentHost.WrapUi(texture) : texture;
    }

    // Register known small command cells before the toolbar first becomes
    // visible. This schedules cache reads only; a miss never starts inference.
    // Atlas layout, geometry and hit masks remain owned by the original UI.
    public static bool PrewarmUi(Texture2D atlasCell)
    {
        if (!EnhancedRuntime.Available || !GodotObject.IsInstanceValid(currentHost) ||
            atlasCell is not AtlasTexture cell || cell.Margin != default ||
            EnhancedUiArtwork.Original(cell.Atlas) is not ImageTexture original ||
            !GodotObject.IsInstanceValid(original)) return false;
        Rect2 rectangle = cell.Region;
        if (!float.IsFinite(rectangle.Position.X) || !float.IsFinite(rectangle.Position.Y) ||
            !float.IsFinite(rectangle.Size.X) || !float.IsFinite(rectangle.Size.Y) ||
            rectangle.Position.X != MathF.Truncate(rectangle.Position.X) ||
            rectangle.Position.Y != MathF.Truncate(rectangle.Position.Y) ||
            rectangle.Size.X != MathF.Truncate(rectangle.Size.X) ||
            rectangle.Size.Y != MathF.Truncate(rectangle.Size.Y) ||
            rectangle.Position.X < 0 || rectangle.Position.Y < 0 ||
            rectangle.End.X > original.GetWidth() || rectangle.End.Y > original.GetHeight()) return false;
        var requested = new Rect2I((int)rectangle.Position.X, (int)rectangle.Position.Y,
            (int)rectangle.Size.X, (int)rectangle.Size.Y);
        var host = currentHost;
        if (!host.TryUiRegion(original, requested, out var ui, out var region) || ui.Policy?.Kind != "atlas") return false;
        return host.RegisterUiWarm(original, ui, region);
    }

    private bool RegisterUiWarm(ImageTexture original, UiSource ui, Rect2I region)
    {
        if (!UiWarmSourceAllowed(original.GetInstanceId(), ui, region)) return false;
        var request = new UiRequest(original.GetInstanceId(), region);
        if (uiWarmRegistered.Contains(request)) return true;
        if (uiWarmRequests.Count >= UiWarmRequestLimit) return false;
        uiWarmRegistered.Add(request); uiWarmRequests.Add(request);
        return true;
    }

    private static bool UiWarmExtent(int width, int height) => width > 0 && height > 0 &&
        width <= UiWarmAxisLimit && height <= UiWarmAxisLimit && (long)width * height <= UiWarmPixelLimit;

    private static bool UiWarmSourceAllowed(ulong identity, UiSource ui, Rect2I region)
    {
        if (ui.Policy?.Kind == "atlas" && UiWarmExtent(region.Size.X, region.Size.Y)) return true;
        // Explicit exceptions for the two supplied preview panels, without
        // widening the generic small-cell or batch protocol limits.
        if (ui.Path == "sys_00011.tga" && ui.Width == 408 && ui.Height == 288 && ui.Policy?.Kind == "atlas" &&
            (region == new Rect2I(0, 176, 320, 56) || region == new Rect2I(0, 232, 320, 56))) return true;
        return ui.Path == "save-preview" && ui.Policy == null &&
            previews.TryGetValue(identity, out var size) && size == new Vector2I(256, 144) &&
            region == new Rect2I(0, 0, 256, 144);
    }

    public static object ObserveUiPrewarm()
    {
        var host = currentHost;
        int resident = 0;
        if (GodotObject.IsInstanceValid(host))
            foreach (string key in host.uiWarmKeys) if (host.textures.ContainsKey(key)) resident++;
        return new { kind = "enhanced_ui_prewarm", registered = host?.uiWarmRequests.Count ?? 0,
            attempted = host?.uiWarmAttempted.Count ?? 0, resident,
            cache_hits = host?.uiWarmHits ?? 0, cache_misses = host?.uiWarmMisses ?? 0 };
    }

    // Call only from the trusted story BG/CG/character loaders, never from a
    // general UI/font/mask loader. Registration does not read back/upload art.
    public static void Register(Image image, ImageTexture texture, string path)
    {
        if (!EnhancedRuntime.Available || texture == null || image == null ||
            !path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase)) return;
        int width = image.GetWidth(), height = image.GetHeight();
        bool tall = IsTallSource(path, width, height);
        if (!SourceInputExtent(width, height, tall)) return;
        if (sources.Count >= 512)
        {
            var expired = new List<ulong>();
            foreach (ulong id in sources.Keys)
                if (GodotObject.InstanceFromId(id) == null) expired.Add(id);
            foreach (ulong id in expired) sources.Remove(id);
        }
        ulong identity = texture.GetInstanceId();
        if (sources.Count < 512 || sources.ContainsKey(identity))
        {
            // The trusted loader already owns the exact CPU pixels. Preserve
            // their identity before first presentation, without a GPU readback.
            using Image pixels = (Image)image.Duplicate();
            pixels.Convert(Image.Format.Rgba8);
            sources[identity] = new Source { Width = width, Height = height, Path = path.ToLowerInvariant(),
                TallTrusted = tall, Hash = Hash(pixels.GetData()) };
        }
    }

    private sealed record Work(string Key, string Model, string Hash, int Width, int Height, int OutputScale, string OutputFormat, byte[] Rgba,
        bool Prefetch, int ForecastEpoch, bool CacheOnly = false);
    private sealed record Result(int Generation, long RequestId, string Key, int Width, int Height, int OutputScale, string OutputFormat, byte[] Encoded, string Error,
        bool Prefetch, int ForecastEpoch, bool CacheHit, bool CacheOnly = false);
    private sealed class Cached
    {
        public ImageTexture Texture;
        public long Bytes, Used;
        public int OutputScale;
        public string OutputFormat;
    }
    private readonly Dictionary<string, Cached> textures = new();
    private readonly HashSet<string> failed = new();
    private readonly HashSet<string> prefetchDisk = new(), demandKeys = new();
    private readonly HashSet<string> currentDemand = new(), currentForecast = new();
    private CanvasItem resolvingUiOwner;
    private Func<Texture2D, Texture2D> wrapUiCallback;
    private Func<Texture2D, Rect2I, EnhancedUiArtwork.Region?> resolveNativeUiCallback;
    private readonly List<ShaderMaterial> shaderUi = new();
    private readonly EnhancedArtworkInterest uiInterest = new();
    private readonly HashSet<EnhancedArtworkInterest.Request> activeUi = new();
    private readonly Dictionary<string, Source> forecastSources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> forecastPaths = new(StringComparer.OrdinalIgnoreCase);
    private bool collectingDemand, skipIntent;
    private long prunedJobs, staleResults;
    private readonly HashSet<string> appliedDebugKeys = new();
    private readonly HashSet<string> demandPaths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> forecastTried = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<EnhancedArtworkForecast.Candidate> forecastNames = new();
    private Wa2Script forecastOwner;
    private CoreScriptFormat forecastFormat;
    private string forecastComponent, forecastScript, forecastHash;
    private uint forecastCursor, forecastScannedCursor;
    private int? forecastTime;
    private (bool Trial, int Time, string Effect, int BackgroundChroma, int CharacterChroma,
        string BackgroundEffect, string CharacterEffect, string BackgroundCurve) forecastColor;
    private int forecastEpoch;
    private bool forecastScanned, forecastUnavailable;
    private long prefetchSuccesses, prefetchBeforeDemand, prefetchDemandHits, prefetchCacheHits, demandCacheHits;
    private readonly ConcurrentQueue<Result> results = new();
    // Gather the same per-frame shader state without first submitting a
    // false/null state that the current frame immediately replaces.
    private struct ShaderSlot
    {
        public ulong OriginalId;
        public bool Ready, Lanczos;
        public Texture2D Texture;
    }
    private sealed class ShaderBinding
    {
        public long Frame;
        public int Generation;
        public ulong ShaderId;
        public bool Mask, SceneImage, Rendering, RenderingKnown, AppliedRendering;
        public bool CurKnown, NextKnown;
        public ShaderSlot Cur, Next, AppliedCur, AppliedNext;
    }
    private readonly Dictionary<ShaderMaterial, ShaderBinding> materials = new();
    private readonly List<ShaderMaterial> retiredMaterials = new();
    private readonly Dictionary<SubViewport, (Vector2I Size, Transform2D Transform, Vector2I LogicalSize, bool LogicalStretch)> targets = new();
    private readonly Dictionary<SubViewportContainer, (bool Stretch, Vector2 Size, Vector2 Scale)> presenters = new();
    private Vector2I renderSize, pendingRenderSize;
    private double renderResizeDelay, appliedRenderSetting = double.NaN;
    private bool wasNativeResize;
    public static Vector2I SceneRenderSize => GodotObject.IsInstanceValid(currentHost) ? currentHost.renderSize : Vector2I.Zero;
    private Session worker;
    private Wa2EngineMain engine;
    private string workspace, cache, uv, model, warning;
    private int generation;
    private int outputScale = 2;
    private string outputFormat = "webp";
    private long frame, textureBytes;
    private bool neural, stopped;
    private int mainThreadId;
    private long lateSlotReconciliations;
    private string policy;
    private Task stoppingWorker = Task.CompletedTask;
    private static EnhancedArtwork currentHost;
    public static string CacheDirectory => currentHost?.cache ?? EnhancedRuntime.ArtworkDirectory ?? EnhancedPaths.DefaultArtworkDirectory;
    public static Task QuiesceAsync() => currentHost?.stoppingWorker ?? Task.CompletedTask;
    public static bool ClearingCache { get; private set; }
    private static readonly object storePreparationGate = new();
    private static readonly Dictionary<string, Task> storePreparations = new();

    // Both producers await one shared-store admission. Legacy markers are not
    // reinterpreted as a store; unknown existing directories are refused.
    public static Task PrepareArtworkStoreAsync(string workspace, string uv)
        => PrepareArtworkStoreAsync(workspace, uv, EnhancedRuntime.ArtworkDirectory);

    private static Task PrepareArtworkStoreAsync(string workspace, string uv, string store)
    {
        store = Path.TrimEndingDirectorySeparator(store);
        lock (storePreparationGate)
        {
            if (storePreparations.TryGetValue(store, out Task existing))
            {
                if (!existing.IsFaulted && !existing.IsCanceled) return existing;
                storePreparations.Remove(store);
            }
            Task prepared = RunStoreHelperAsync(workspace, uv, "enhanced_art_store.py", "init", "--store", store);
            storePreparations.Add(store, prepared);
            return prepared;
        }
    }

    private static Task<string> RunStoreHelperAsync(string workspace, string uv, string script, params string[] arguments)
        // Startup initialization and explicit cache removal retain this one-shot
        // path. Dispatch keeps their I/O off main; it does not isolate macOS fork
        // stalls. Routine Settings reports use the prewarmed service below.
        => Task.Run(async () =>
    {
        var start = new ProcessStartInfo(uv) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = workspace };
        foreach (string argument in new[] { "run", "--offline", "--python", "3.12.8", Path.Combine(workspace, "tools", script) })
            start.ArgumentList.Add(argument);
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Artwork store helper did not start");
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        string text = await output.ConfigureAwait(false); await error.ConfigureAwait(false);
        if (process.ExitCode != 0) throw new IOException("Artwork store helper refused");
        using var result = JsonDocument.Parse(text);
        if (result.RootElement.GetProperty("status").GetString() != "PASS") throw new IOException("Artwork store helper incomplete");
        return text;
    });

    // Capture Godot configuration on the main thread during application startup.
    // Settings requests only use this existing process, including after failure.
    public static void WarmArtworkStoreStatus(string workspace, string uv, string store)
        => EnhancedArtworkStoreStatus.Warmup(workspace, uv, store,
            () => PrepareArtworkStoreAsync(workspace, uv, store));

    public static Task StopArtworkStoreStatusAsync() => EnhancedArtworkStoreStatus.ShutdownAsync();

    public static Task<(long TemporaryCount, long TemporaryBytes, long PinnedCount, long PinnedBytes)> ArtworkStoreStatusAsync()
        => EnhancedArtworkStoreStatus.QueryAsync(EnhancedRuntime.ArtworkDirectory);

    // Called on the UI thread. Stop and await the actual worker before taking
    // its same disk lease. Pin removal is a distinct, explicitly confirmed action.
    public static async Task<string> ClearGeneratedCacheAsync(bool pinned = false)
    {
        if (ClearingCache || EnhancedRuntime.OfflineRunning) return "処理が終わってから再試行してください。";
        var host = currentHost;
        if (!GodotObject.IsInstanceValid(host)) return "ゲームを起動してから再試行してください。";
        ClearingCache = true;
        try
        {
            Task closed = host.worker?.Stopped ?? host.stoppingWorker;
            host.worker?.Stop(); host.worker = null; host.stoppingWorker = closed;
            host.generation++; host.failed.Clear();
            host.StopSavedArtwork();
            host.InvalidateForecast(true); host.prefetchDisk.Clear(); host.demandKeys.Clear();
            host.ClearBindings();
            EnhancedUiArtworkNative.Invalidate();
            while (host.textures.Count > 0) host.EvictOldest(true);
            EnhancedUiArtwork.Invalidate();
            while (host.results.TryDequeue(out _)) { }
            await Task.WhenAll(closed, host.stoppingSavedReader);
            await PrepareArtworkStoreAsync(host.workspace, host.uv, host.cache);
            string receipts = Path.Combine(EnhancedPaths.DataRoot, "artwork-clear-receipts");
            string receipt = Path.Combine(receipts, Guid.NewGuid().ToString("N") + ".json");
            await RunStoreHelperAsync(host.workspace, host.uv, "enhanced_art_store.py", "clear", "--store", host.cache,
                "--kind", pinned ? "pinned" : "temporary", "--receipt", receipt);
            return pinned ? "保持済みの事前生成画像を削除しました。必要な画像は再生成できます。"
                : "一時画像を消去しました。保持済みの事前生成画像は残しています。";
        }
        catch (Exception failure)
        { GD.PushWarning("Generated cache clear: " + failure.GetType().Name); return "キャッシュを消去できませんでした。使用中の処理やフォルダーを確認してください。"; }
        finally
        {
            ClearingCache = false;
            if (GodotObject.IsInstanceValid(host) && !host.stopped) host.RestartWorker();
        }
    }

    public override void _Ready()
    {
        ProcessPriority = 1000; // After ordinary nodes; Tween callbacks still run later.
        mainThreadId = System.Environment.CurrentManagedThreadId;
        currentHost = this;
        wrapUiCallback = WrapUi; resolveNativeUiCallback = ResolveNativeUiRegion;
        workspace = ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString();
        uv = ProjectSettings.GetSetting("wa2/enhanced_uv", "uv").AsString();
        cache = EnhancedRuntime.ArtworkDirectory;
        EnhancedRuntime.Changed += OnChanged;
        try { uiPolicy = EnhancedUiArtworkPolicy.Load(); }
        catch (Exception failure) { GD.PushWarning("Enhanced UI artwork metadata unavailable: " + failure.GetType().Name); }
        EnhancedUiArtwork.ResolveRegion = ResolveUiRegion;
        EnhancedUiArtwork.RegisterOwner = uiInterest.Track;
        EnhancedUiArtwork.ObservedDraw = ObserveUiDraw;
        GetTree().NodeAdded += OnUiNodeAdded;
        GetTree().TreeChanged += OnSceneTreeChanged;
        RenderingServer.FramePreDraw += ReconcileLateBindings;
        RenderingServer.FramePreDraw += SavedArtworkPreDraw;
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsHash(string value) => value != null && value.Length == 64 &&
        System.Text.RegularExpressions.Regex.IsMatch(value, "\\A[0-9a-f]{64}\\z");
    private static string Key(Source source, string selected, string weights, int scale, string format)
    {
        // Interest collection and sampler binding share these main-thread
        // sources. Hash an output identity once, not twice per asset per frame.
        var context = (source.Hash, source.Width, source.Height, selected, weights);
        if (source.KeyContext != context) { source.KeyContext = context; source.Keys.Clear(); }
        var settings = (scale, format);
        if (source.Keys.TryGetValue(settings, out string retained)) return retained;
        string key = Hash(Encoding.UTF8.GetBytes($"{source.Hash}|{source.Width}|{source.Height}|{selected}|{weights}|{scale}|v4-alpha-zero-extend-tile-batch{EnhancedArtworkFormat.KeySuffix(format)}"));
        if (source.Keys.Count >= 6) source.Keys.Clear(); // 2/3/4x, PNG/WebP.
        source.Keys.Add(settings, key);
        return key;
    }

    private static bool IsTallSource(string path, int width, int height) =>
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" && path.Equals("v200000.tga", StringComparison.OrdinalIgnoreCase) &&
        width == 1280 && height == 3362;
    private static bool SourceInputExtent(int width, int height, bool tall) => width > 0 && height > 0 &&
        ((long)width * height <= OrdinaryInputLimit / 4 || tall && width == 1280 && height == 3362 &&
            (long)width * height <= InputLimit / 4);
    // Geometry cap only; source admission remains the separate trusted loader /
    // typed UI policy. A tall Base CG can use3x under a global4x preference.
    public static int AssetOutputScale(Vector2I size, int requested)
    {
        if (size.X <= 0 || size.Y <= 0 || !EnhancedArtworkScale.IsSetting(requested)) return 0;
        for (int candidate = requested; candidate >= 2; candidate--)
            if ((long)size.X * size.Y <= TextureBudget / (4 * candidate * candidate)) return candidate;
        return 0;
    }

    private void OnChanged()
    {
        if (ClearingCache) return;
        EnhancedUiArtworkNative.Invalidate();
        if (model != EnhancedRuntime.Model || neural != UseWorker || policy != EnhancedRuntime.ArtworkPolicy || cache != EnhancedRuntime.ArtworkDirectory)
            RestartWorker();
        nextUiScan = 0;
        EnhancedUiArtwork.Invalidate();
    }
    private static bool UseWorker => EnhancedRuntime.Enabled && EnhancedRuntime.NeuralArtwork && !EnhancedRuntime.OfflineRunning;
    private void RestartWorker()
    {
        Task previous = worker?.Stopped ?? stoppingWorker;
        worker?.Stop(); worker = null;
        stoppingWorker = previous;
        generation++; failed.Clear(); warning = null;
        InvalidateForecast(true); prefetchDisk.Clear(); demandKeys.Clear();
        appliedDebugKeys.Clear();
        uiRequests.Clear(); uiRequested.Clear(); uiReadyWeight = null;
        uiWarmAttempted.Clear(); uiWarmKeys.Clear(); uiWarmMissKeys.Clear();
        model = EnhancedRuntime.Model; neural = UseWorker;
        outputScale = EnhancedArtworkScale.Effective(model, EnhancedRuntime.ArtworkScale);
        outputFormat = EnhancedRuntime.ArtworkFormat;
        policy = EnhancedRuntime.ArtworkPolicy; cache = EnhancedRuntime.ArtworkDirectory;
        if (neural && Path.IsPathFullyQualified(workspace))
            worker = new Session(workspace, cache, uv, model, policy, generation, results, previous);
        StartSavedArtwork();
    }

    public override void _Process(double delta)
    {
        if (ClearingCache) { RetireInactiveArtworkDecode(); ClearBindings(); return; }
        frame++;
        try { ProcessArtworkFrame(delta); }
        finally { CommitBindings(); }
    }

    private void ProcessArtworkFrame(double delta)
    {
        demandPaths.Clear(); currentDemand.Clear();
        uiInterest.BeginFrame(frame);
        var current = Wa2EngineMain.Engine;
        if (!ReferenceEquals(engine, current)) { ReleaseSavedCover(); RestoreTargets(); InvalidateForecast(true); engine = current; }
        if (model != EnhancedRuntime.Model || neural != UseWorker || policy != EnhancedRuntime.ArtworkPolicy || cache != EnhancedRuntime.ArtworkDirectory)
            RestartWorker();
        if (!EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree())
        { RetireInactiveArtworkDecode(); EnhancedOriginalResources.Shutdown(); RestoreTargets(); if (forecastOwner != null) InvalidateForecast(true);
          worker?.Reconcile(Array.Empty<string>(), Array.Empty<string>()); return; }
        // Original CPU preparation also runs under Lanczos. It never waits for
        // neural output and keeps every existing synchronous demand fallback.
        EnhancedOriginalResources.Tick(engine);
        int selectedScale = EnhancedArtworkScale.Effective(model, EnhancedRuntime.ArtworkScale);
        if (outputScale != selectedScale || outputFormat != EnhancedRuntime.ArtworkFormat)
        { outputScale = selectedScale; outputFormat = EnhancedRuntime.ArtworkFormat; InvalidateForecast(false);
          uiWarmAttempted.Clear(); uiWarmKeys.Clear(); uiWarmMissKeys.Clear();
          savedLookups.Clear(); savedVisibleKeys.Clear(); }
        // Gather real scene/UI interest before pruning or any GPU publication.
        // CanSkip() has script/profile side effects; use sampled intent only.
        skipIntent = engine.State == Wa2EngineMain.GameState.GAME && (engine.SkipMode || engine.Skipping);
        collectingDemand = true;
        try
        {
            RefreshUiNodes();
            if (engine.Viewport is SubViewport interestRoot)
                foreach (Node node in SceneNodes(interestRoot))
                    if (node is Wa2Image image && GodotObject.IsInstanceValid(image) && image.IsVisibleInTree())
                    {
                        if (image.Material is not ShaderMaterial material || !IsBackgroundMaskShader(material.Shader)) CollectSceneInterest(image.GetCurTexture());
                        CollectSceneInterest(image.GetNextTexture());
                    }
            uiInterest.CollectActive(activeUi);
            // Draw-list observations can outlive a settings change. Retire
            // replaced lettering before queue reconciliation as well as at draw.
            activeUi.RemoveWhere(request => !uiSources.TryGetValue(request.TextureIdentity, out var source) || !NeuralUiEligible(source));
            PruneUiRequests();
            foreach (var request in activeUi)
                if (uiSources.TryGetValue(request.TextureIdentity, out var ui) && ui.Crops.TryGetValue(request.Region, out var crop))
                    CollectSourceInterest(crop);
            RefreshForecast();
            RefreshSavedUpcoming(false);
            CollectUiWarmInterest();
            prunedJobs += worker?.Reconcile(currentDemand, currentForecast) ?? 0;
        }
        finally { collectingDemand = false; }
        PublishDecodedArtwork();
        DrainSavedArtwork();
        DrainResults();
        BindShaderUi();
        if (uiReadyWeight != worker?.WeightSha)
        { uiReadyWeight = worker?.WeightSha; EnhancedUiArtwork.Invalidate(); }
        if (worker?.Error is string error && error != warning)
        { warning = error; GD.PushWarning("Neural artwork keeps original textures: " + error); EnhancedUiArtwork.Invalidate(); }
        if (engine.Viewport is not SubViewport outer) return;
        Transform2D sceneToScreen = EnhancedRenderScale.ScreenTransform(engine);
        Vector2I requestedSize = EnhancedRenderScale.Target(new Vector2I(1280, 720),
            EnhancedRuntime.RenderScale, sceneToScreen);
        bool settingChanged = appliedRenderSetting != EnhancedRuntime.RenderScale;
        bool resolutionChanged = false;
        if (requestedSize != pendingRenderSize)
        { pendingRenderSize = requestedSize; renderResizeDelay = .15; }
        else renderResizeDelay -= delta;
        // A brief pause inside a native drag is not the end of that resize.
        // Keep the existing scene buffers until AppKit ends the operation,
        // then let the existing quiet-period debounce commit their new size.
        bool liveResize = EnhancedMainWindowAppearance.IsLiveResizing(engine.GetWindow());
        if (liveResize || wasNativeResize) renderResizeDelay = .15;
        wasNativeResize = liveResize;
        // Explicit changes and first presentation apply immediately. Coalesce
        // window-drag resize events to avoid reallocating all scene buffers on
        // every intermediate pixel; logical framing remains unchanged meanwhile.
        if (renderSize == Vector2I.Zero || settingChanged || !liveResize && renderResizeDelay <= 0 && renderSize != requestedSize)
        {
            renderSize = requestedSize; appliedRenderSetting = EnhancedRuntime.RenderScale;
            resolutionChanged = true;
        }
        foreach (Node node in SceneNodes(outer))
        {
            if (!GodotObject.IsInstanceValid(node)) { sceneTopologyDirty = true; continue; }
            if (node is SubViewport viewport) Enlarge(viewport, renderSize);
            if (node is SubViewportContainer container && container.Material is ShaderMaterial final &&
                final.Shader?.ResourcePath.EndsWith("/scene_image_effect.gdshader", StringComparison.Ordinal) == true)
                Mode(final);
            if (node is Wa2Image image && image.Material is ShaderMaterial material &&
                IsArtworkShader(material.Shader))
            {
                Mode(material, true);
                bool priorCollection = collectingDemand;
                collectingDemand = !image.IsVisibleInTree();
                try { Bind(material, image.GetCurTexture(), "cur"); Bind(material, image.GetNextTexture(), "next"); }
                finally { collectingDemand = priorCollection; }
            }
        }
        if (resolutionChanged && EnhancedRuntime.QaDiagnostics)
        {
            var observed = new List<object>();
            foreach (var target in targets.Keys)
                if (GodotObject.IsInstanceValid(target) && target.IsInsideTree())
                    observed.Add(new { width = target.Size.X, height = target.Size.Y,
                        logical_width = target.Size2DOverride.X, logical_height = target.Size2DOverride.Y,
                        stretch = target.Size2DOverrideStretch });
            GD.Print(JsonSerializer.Serialize(new {
                kind = "enhanced_scene_resolution", configured_scale = appliedRenderSetting,
                width = renderSize.X, height = renderSize.Y, targets = observed,
                window_width = engine.GetWindow().Size.X, window_height = engine.GetWindow().Size.Y,
                screen_x = sceneToScreen.X.Length(), screen_y = sceneToScreen.Y.Length()
            }));
        }
        ProcessUiRequest();
        ProcessUiPrewarm(); // Known small cache reads precede speculative story inference.
        RefreshSavedUpcoming(true);
        TryPrefetch(); // Only after actual scene/UI and independent saved look-ahead.
    }

    private void Mode(ShaderMaterial material, bool sceneImage = false)
    {
        Shader shader = material.Shader;
        ulong shaderId = GodotObject.IsInstanceValid(shader) ? shader.GetInstanceId() : 0;
        if (!materials.TryGetValue(material, out var binding))
        { binding = new ShaderBinding(); materials.Add(material, binding); }
        if (binding.ShaderId != shaderId)
        {
            // A replacement shader has its own defaults, even when the material
            // instance is reused. Re-submit and verify its first ready binding.
            binding.ShaderId = shaderId;
            binding.RenderingKnown = binding.CurKnown = binding.NextKnown = false;
            binding.Frame = 0;
        }
        if (binding.Frame != frame)
        {
            binding.Frame = frame; binding.Cur = binding.Next = default;
            binding.SceneImage = false;
            binding.Mask = IsArtworkShader(shader);
        }
        binding.Generation = generation;
        binding.SceneImage |= sceneImage;
        binding.Rendering = true;
        ApplyRendering(material, binding, true);
    }

    private static void ApplyRendering(ShaderMaterial material, ShaderBinding binding, bool enabled)
    {
        if (!binding.RenderingKnown || binding.AppliedRendering != enabled)
            material.SetShaderParameter("enhanced_rendering", enabled);
        binding.RenderingKnown = true; binding.AppliedRendering = enabled;
    }

    private static void ApplySlot(ShaderMaterial material, ShaderBinding binding, string slot)
    {
        bool current = slot == "cur";
        ref ShaderSlot desired = ref (current ? ref binding.Cur : ref binding.Next);
        ref ShaderSlot applied = ref (current ? ref binding.AppliedCur : ref binding.AppliedNext);
        ref bool known = ref (current ? ref binding.CurKnown : ref binding.NextKnown);
        if (desired.Ready && !GodotObject.IsInstanceValid(desired.Texture))
        { desired.Ready = false; desired.Texture = null; }
        // A false ready flag is installed before releasing its sampler. A new
        // sampler is installed before enabling it; natural drawing is later.
        if ((!known || applied.Ready != desired.Ready) && !desired.Ready)
            material.SetShaderParameter(current ? "enhanced_cur_ready" : "enhanced_next_ready", false);
        if (!known || applied.Lanczos != desired.Lanczos)
            material.SetShaderParameter(current ? "enhanced_cur_lanczos" : "enhanced_next_lanczos", desired.Lanczos);
        if (!known || !ReferenceEquals(applied.Texture, desired.Texture))
        {
            if (desired.Texture == null)
                material.SetShaderParameter(current ? "enhanced_cur_texture" : "enhanced_next_texture", default(Variant));
            else material.SetShaderParameter(current ? "enhanced_cur_texture" : "enhanced_next_texture", desired.Texture);
        }
        if ((!known || applied.Ready != desired.Ready) && desired.Ready)
            material.SetShaderParameter(current ? "enhanced_cur_ready" : "enhanced_next_ready", true);
        applied = desired; known = true;
    }

    private void CommitBindings()
    {
        retiredMaterials.Clear();
        foreach (var item in materials)
        {
            ShaderMaterial material = item.Key; ShaderBinding binding = item.Value;
            if (!GodotObject.IsInstanceValid(material)) { retiredMaterials.Add(material); continue; }
            bool active = binding.Frame == frame;
            ApplyRendering(material, binding, active && binding.Rendering);
            if (!active) binding.Cur = binding.Next = default;
            bool mask = active ? binding.Mask :
                IsArtworkShader(material.Shader);
            if (mask) { ApplySlot(material, binding, "cur"); ApplySlot(material, binding, "next"); }
            if (!active) retiredMaterials.Add(material);
        }
        foreach (var material in retiredMaterials) materials.Remove(material);
        retiredMaterials.Clear();
    }

    private static ulong TextureIdentity(Texture2D texture) =>
        GodotObject.IsInstanceValid(texture) ? texture.GetInstanceId() : 0;

    // Godot runs Tweens after every node's _Process, regardless of priority.
    // Their completion callbacks promote original next -> cur and reset blend.
    // Reconcile those ownership changes on main before any viewport is drawn.
    // This boundary never reads pixels, decodes/uploads, or submits worker jobs.
    private void ReconcileLateBindings()
    {
        if (System.Environment.CurrentManagedThreadId != mainThreadId)
            throw new InvalidOperationException("Artwork presentation must run on its main thread");
        if (stopped) return;
        if (ClearingCache || !EnhancedRuntime.Enabled) { ClearBindings(); return; }
        foreach (var item in materials)
        {
            ShaderMaterial material = item.Key; ShaderBinding binding = item.Value;
            if (!GodotObject.IsInstanceValid(material) || binding.Frame != frame || !binding.Mask) continue;
            Shader shader = material.Shader;
            if (!GodotObject.IsInstanceValid(shader) || shader.GetInstanceId() != binding.ShaderId) continue;
            var cur = material.GetShaderParameter(CurTextureParameter).AsGodotObject() as Texture2D;
            var next = material.GetShaderParameter(NextTextureParameter).AsGodotObject() as Texture2D;
            bool sameGeneration = binding.Generation == generation;
            bool curChanged = !sameGeneration || TextureIdentity(cur) != binding.Cur.OriginalId;
            bool nextChanged = !sameGeneration || TextureIdentity(next) != binding.Next.OriginalId;
            if (!curChanged && !nextChanged) continue;
            // Snapshot both slots before clearing either one: an incoming image
            // can become current in the same callback that clears next.
            ShaderSlot oldCur = sameGeneration ? binding.Cur : default;
            ShaderSlot oldNext = sameGeneration ? binding.Next : default;
            bool ignoresCur = IsBackgroundMaskShader(shader);
            bool curArt = !ignoresCur && KnownWholeShaderArtwork(cur), nextArt = KnownWholeShaderArtwork(next);
            // UI materials also opt into pixel-center changes. Preserve their
            // whole-image gate when a late callback introduces an unknown layer.
            binding.Rendering = binding.SceneImage || (curArt || nextArt) &&
                (ignoresCur || curArt || EmptyShaderLayer(cur)) && (nextArt || EmptyShaderLayer(next));
            if (!binding.Rendering)
            {
                binding.Cur = new ShaderSlot { OriginalId = TextureIdentity(cur) };
                binding.Next = new ShaderSlot { OriginalId = TextureIdentity(next) };
            }
            else
            {
                if (curChanged) binding.Cur = IsBackgroundMaskShader(shader)
                    ? new ShaderSlot { OriginalId = TextureIdentity(cur) } : ResolveLateSlot(cur, oldCur, oldNext);
                if (nextChanged) binding.Next = ResolveLateSlot(next, oldCur, oldNext);
            }
            binding.Generation = generation;
            ApplyRendering(material, binding, binding.Rendering);
            ApplySlot(material, binding, "cur"); ApplySlot(material, binding, "next");
            lateSlotReconciliations += (curChanged ? 1 : 0) + (nextChanged ? 1 : 0);
        }
    }

    private bool KnownWholeShaderArtwork(Texture2D original) => original is ImageTexture &&
        (sources.ContainsKey(original.GetInstanceId()) ||
         uiSources.TryGetValue(original.GetInstanceId(), out var ui) && ui.Policy?.Kind == "image");

    private ShaderSlot ResolveLateSlot(Texture2D original, ShaderSlot oldCur, ShaderSlot oldNext)
    {
        ulong identity = TextureIdentity(original);
        var desired = new ShaderSlot { OriginalId = identity };
        if (identity == 0 || original is not ImageTexture) return desired;
        Source source = null;
        if (sources.TryGetValue(identity, out source)) desired.Lanczos = true;
        else if (uiSources.TryGetValue(identity, out var ui) && ui.Policy?.Kind == "image")
        {
            desired.Lanczos = true;
            ui.Crops.TryGetValue(new Rect2I(0, 0, original.GetWidth(), original.GetHeight()), out source);
        }
        if (!SavedPresentation || ArtworkWeight is not string weights) return desired;
        // A source identity, not dimensions or a filename, owns a sampler.
        // Keep the incoming slot's actual resolution (which may differ from cur).
        if (oldCur.OriginalId == identity && oldCur.Ready && MatchingExtent(oldCur.Texture, original)) return oldCur;
        if (oldNext.OriginalId == identity && oldNext.Ready && MatchingExtent(oldNext.Texture, original)) return oldNext;
        // Mask transitions promote across two materials. Resolve only an already
        // hashed source and resident output; an unknown source uses the original.
        if (source?.Hash == null) return desired;
        int scale = AssetOutputScale(new Vector2I(source.Width, source.Height), outputScale);
        if (scale == 0) return desired;
        Cached ready = FindResident(source, scale, weights, out _, out _);
        if (ready == null || !MatchingExtent(ready.Texture, original, ready.OutputScale)) return desired;
        ready.Used = frame;
        desired.Texture = ready.Texture; desired.Ready = true;
        return desired;
    }

    private static bool MatchingExtent(Texture2D sampled, Texture2D original, int scale = 0)
    {
        if (!GodotObject.IsInstanceValid(sampled) || !GodotObject.IsInstanceValid(original)) return false;
        int width = original.GetWidth(), height = original.GetHeight();
        if (width <= 0 || height <= 0) return false;
        if (scale == 0) scale = sampled.GetWidth() / width;
        return EnhancedArtworkScale.IsSetting(scale) && sampled.GetWidth() == (long)width * scale &&
            sampled.GetHeight() == (long)height * scale;
    }

    // Read-only QA observation on main. Captured ownership and actual uniforms
    // are separate so a pre-draw test can detect the original stale-slot bug.
    public static object ObserveShaderBindings()
    {
        var host = currentHost;
        if (host == null) return new { frame = 0L, late_slot_reconciliations = 0L, bindings = Array.Empty<object>() };
        if (System.Environment.CurrentManagedThreadId != host.mainThreadId)
            throw new InvalidOperationException("Artwork observation must run on its main thread");
        var observed = new List<object>();
        foreach (var item in host.materials)
        {
            if (!GodotObject.IsInstanceValid(item.Key) || !item.Value.Mask) continue;
            observed.Add(new { material = item.Key.GetInstanceId(), generation = item.Value.Generation,
                rendering = item.Key.GetShaderParameter("enhanced_rendering").AsBool(), scene_image = item.Value.SceneImage,
                cur = Slot("cur", item.Value.AppliedCur), next = Slot("next", item.Value.AppliedNext) });
            object Slot(string name, ShaderSlot applied) => new {
                original = TextureIdentity(item.Key.GetShaderParameter(name + "_texture").AsGodotObject() as Texture2D),
                bound_original = applied.OriginalId,
                ready = item.Key.GetShaderParameter("enhanced_" + name + "_ready").AsBool(),
                lanczos = item.Key.GetShaderParameter("enhanced_" + name + "_lanczos").AsBool(),
                sampled = TextureIdentity(item.Key.GetShaderParameter("enhanced_" + name + "_texture").AsGodotObject() as Texture2D)
            };
        }
        return new { host.frame, late_slot_reconciliations = host.lateSlotReconciliations, bindings = observed };
    }

    private void ClearBindings()
    {
        // Explicit cache clear/teardown remains immediate, before textures are
        // disposed. This is separate from gathering a normal frame's state.
        foreach (var material in materials.Keys)
            if (GodotObject.IsInstanceValid(material))
            {
                material.SetShaderParameter("enhanced_rendering", false);
                if (!IsArtworkShader(material.Shader)) continue;
                material.SetShaderParameter("enhanced_cur_ready", false);
                material.SetShaderParameter("enhanced_next_ready", false);
                material.SetShaderParameter("enhanced_cur_lanczos", false);
                material.SetShaderParameter("enhanced_next_lanczos", false);
                material.SetShaderParameter("enhanced_cur_texture", default(Variant));
                material.SetShaderParameter("enhanced_next_texture", default(Variant));
            }
        materials.Clear(); retiredMaterials.Clear();
    }

    private void Bind(ShaderMaterial material, Texture2D original, string slot)
    {
        ShaderBinding binding = materials[material];
        ref ShaderSlot desired = ref (slot == "cur" ? ref binding.Cur : ref binding.Next);
        desired = new ShaderSlot { OriginalId = TextureIdentity(original) };
        if (slot == "cur" && IsBackgroundMaskShader(material.Shader)) return;
        // Title/menu backdrops can live in mask.gdshader's cur/next uniforms
        // rather than TextureRect.Texture. Admit only a typed whole UI image;
        // glyph sheets, control masks and atlases never enter this path.
        if (original is ImageTexture uiTexture && !sources.ContainsKey(uiTexture.GetInstanceId()) &&
            TryUiSource(uiTexture, out var uiImage) && uiImage.Policy?.Kind == "image")
        {
            desired.Lanczos = true;
            var whole = new Rect2I(0, 0, uiTexture.GetWidth(), uiTexture.GetHeight());
            if (ResolveUiRegion(uiTexture, whole) is EnhancedUiArtwork.Region uiReady && uiReady.SourceRegion == whole)
            {
                desired.Texture = uiReady.Texture; desired.Ready = true;
                ApplySlot(material, binding, slot);
                bool bound = material.GetShaderParameter("enhanced_" + slot + "_ready").AsBool() &&
                    material.GetShaderParameter("enhanced_" + slot + "_texture").AsGodotObject() is Texture2D sampledUi &&
                    sampledUi.GetInstanceId() == uiReady.Texture.GetInstanceId();
                if (!bound) { desired.Ready = false; ApplySlot(material, binding, slot); }
                if (bound && OS.IsDebugBuild() && appliedDebugKeys.Count < 512 &&
                    appliedDebugKeys.Add("ui-shader:" + uiReady.Texture.GetInstanceId()))
                    GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_ui_shader_art_applied",
                        width = uiTexture.GetWidth(), height = uiTexture.GetHeight(),
                        output_width = uiReady.Texture.GetWidth(), output_height = uiReady.Texture.GetHeight(),
                        material_binding_checked = true }));
            }
            return;
        }
        if (original is ImageTexture seen && sources.TryGetValue(seen.GetInstanceId(), out var visible))
        {
            demandPaths.Add(visible.Path);
            desired.Lanczos = true;
        }
        if (!SavedPresentation || ArtworkWeight is not string weights ||
            original is not ImageTexture texture || !sources.TryGetValue(texture.GetInstanceId(), out var source)) return;
        bool tall = source.TallTrusted && IsTallSource(source.Path, source.Width, source.Height);
        if (!SourceInputExtent(source.Width, source.Height, tall)) return;
        int effectiveScale = AssetOutputScale(new Vector2I(source.Width, source.Height), outputScale);
        if (effectiveScale == 0) return;
        Cached ready = FindResident(source, effectiveScale, weights, out string key, out string readyKey);
        if (!collectingDemand && key != null) currentDemand.Add(key);
        if (ready != null)
        {
            // Original remains in cur/next_texture, hence original dimensions,
            // clipping, pivots and offsets are unchanged. Only sampling changes.
            if (!GodotObject.IsInstanceValid(ready.Texture) || !EnhancedArtworkScale.IsSetting(ready.OutputScale) ||
                ready.Texture.GetWidth() != original.GetWidth() * ready.OutputScale ||
                ready.Texture.GetHeight() != original.GetHeight() * ready.OutputScale) return;
            ready.Used = frame;
            desired.Texture = ready.Texture; desired.Ready = true;
            ApplySlot(material, binding, slot);
            bool bound = material.GetShaderParameter("enhanced_" + slot + "_ready").AsBool() &&
                material.GetShaderParameter("enhanced_" + slot + "_texture").AsGodotObject() is Texture2D sampled &&
                sampled.GetInstanceId() == ready.Texture.GetInstanceId();
            if (!bound) { desired.Ready = false; ApplySlot(material, binding, slot); return; }
            if (OS.IsDebugBuild() && appliedDebugKeys.Count < 512 && appliedDebugKeys.Add(readyKey))
                GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_art_applied", model,
                    width = original.GetWidth(), height = original.GetHeight(),
                    output_width = ready.Texture.GetWidth(), output_height = ready.Texture.GetHeight(),
                    scale = ready.OutputScale, format = ready.OutputFormat, requested_scale = outputScale, effective_scale = effectiveScale,
                    requested_format = outputFormat, material_binding_checked = true }));
            if (ready.OutputScale == effectiveScale && ready.OutputFormat == outputFormat) return;
            // A resident lower-resolution image remains usable while the
            // separately keyed preferred resolution is generated.
        }
        if (collectingDemand || EnhancedVectorText.HasPendingForegroundWork || worker == null || worker.Error != null || !SavedAllowsInference(source) ||
            (key != null && (worker.Contains(key) || ArtworkDecodeContains(key) || failed.Contains(key))) || worker.DemandCount >= 4) return;
        using Image image = original.GetImage();
        if (image == null || image.IsEmpty() || image.GetWidth() != source.Width || image.GetHeight() != source.Height) return;
        image.Convert(Image.Format.Rgba8);
        byte[] rgba = image.GetData();
        if (rgba.Length != (long)source.Width * source.Height * 4 || !SourceInputExtent(source.Width, source.Height, tall)) return;
        source.Hash = Hash(rgba); key = Key(source, model, weights, effectiveScale, outputFormat);
        if (textures.ContainsKey(key)) return;
        currentDemand.Add(key);
        if (failed.Contains(key)) return;
        if (demandKeys.Count >= 512) demandKeys.Clear();
        demandKeys.Add(key);
        // Content identity joins an existing in-flight owner; no duplicate
        // inference or model restart is needed when an asset reappears.
        worker.TryEnqueue(new Work(key, model, source.Hash, source.Width, source.Height, effectiveScale, outputFormat, rgba, false, 0));
    }

    private Cached FindResident(Source source, int scale, string weights, out string key, out string readyKey)
    {
        key = source.Hash == null ? null : Key(source, model, weights, scale, outputFormat);
        readyKey = key;
        if (readyKey == null) return null;
        if (textures.TryGetValue(readyKey, out var ready)) return ready;
        for (int lower = scale; lower >= 2; lower--)
            foreach (string format in new[] { outputFormat, outputFormat == "png" ? "webp" : "png" })
            {
                string candidate = Key(source, model, weights, lower, format);
                if (textures.TryGetValue(candidate, out ready)) { readyKey = candidate; return ready; }
            }
        return null;
    }

    private void OnSceneTreeChanged() => sceneTopologyDirty = true;
    private List<Node> SceneNodes(Node root)
    {
        if (!sceneTopologyDirty && ReferenceEquals(sceneRoot, root)) return sceneNodes;
        sceneTopologyDirty = false;
        sceneRoot = root;
        sceneNodes.Clear(); sceneTraversal.Clear(); sceneTraversal.Push(root);
        try
        {
            while (sceneTraversal.Count > 0)
            {
                Node node = sceneTraversal.Pop();
                if (node is SubViewport or SubViewportContainer or Wa2Image) sceneNodes.Add(node);
                // Preserve the old stack's reverse child order. GetChild avoids
                // constructing a native Godot.Array for every visited node.
                int count = node.GetChildCount();
                for (int index = 0; index < count; index++) sceneTraversal.Push(node.GetChild(index));
            }
        }
        catch { sceneTopologyDirty = true; throw; }
        finally { sceneTraversal.Clear(); }
        return sceneNodes;
    }

    private void OnUiNodeAdded(Node _) => nextUiScan = 0;
    private void RefreshUiNodes()
    {
        shaderUi.Clear();
        // Discover infrequently (or after NodeAdded), then inspect only known
        // visible texture controls. No full-tree polling in the frame hot path.
        if (frame >= nextUiScan)
        {
            nextUiScan = frame + 120;
            uiNodes.RemoveAll(reference => !reference.TryGetTarget(out var item) || !GodotObject.IsInstanceValid(item));
            uiNodeIds.Clear();
            foreach (var reference in uiNodes)
                if (reference.TryGetTarget(out var item) && GodotObject.IsInstanceValid(item)) uiNodeIds.Add(item.GetInstanceId());
            var nodes = new Stack<Node>(); nodes.Push(GetTree().Root);
            int visited = 0;
            while (nodes.Count > 0 && visited++ < 32768)
            {
                Node node = nodes.Pop();
                if (node is CanvasItem item &&
                    (node is TextureRect or TextureButton or Sprite2D or TextureProgressBar or ScrollBar ||
                     item.Material is ShaderMaterial shader && IsArtworkShader(shader.Shader)) && uiNodes.Count < 4096 &&
                    uiNodeIds.Add(item.GetInstanceId())) uiNodes.Add(new(item));
                foreach (Node child in node.GetChildren()) nodes.Push(child);
            }
        }
        foreach (var reference in uiNodes)
        {
            if (!reference.TryGetTarget(out var item) || !GodotObject.IsInstanceValid(item) || !item.IsVisibleInTree()) continue;
            uiInterest.Track(item);
            if (item is TextureRect rect)
            {
                Texture2D next = WrapUi(rect.Texture);
                if (!ReferenceEquals(next, rect.Texture)) rect.Texture = next;
            }
            else if (item is Sprite2D sprite)
            {
                Texture2D next = WrapUi(sprite.Texture);
                if (!ReferenceEquals(next, sprite.Texture)) sprite.Texture = next;
            }
            else if (item is TextureButton button)
            {
                Texture2D next = WrapUi(button.TextureNormal);
                if (!ReferenceEquals(next, button.TextureNormal)) button.TextureNormal = next;
                next = WrapUi(button.TextureHover);
                if (!ReferenceEquals(next, button.TextureHover)) button.TextureHover = next;
                next = WrapUi(button.TexturePressed);
                if (!ReferenceEquals(next, button.TexturePressed)) button.TexturePressed = next;
                next = WrapUi(button.TextureDisabled);
                if (!ReferenceEquals(next, button.TextureDisabled)) button.TextureDisabled = next;
                next = WrapUi(button.TextureFocused);
                if (!ReferenceEquals(next, button.TextureFocused)) button.TextureFocused = next;
            }
            else if (item is TextureProgressBar progress && !progress.NinePatchStretch)
            {
                // Ordinary bars dispatch texture draws. Native nine-patch
                // consumers are handled by the separate logical-RID adapter.
                Texture2D next = WrapUi(progress.TextureUnder);
                if (!ReferenceEquals(next, progress.TextureUnder)) progress.TextureUnder = next;
                next = WrapUi(progress.TextureProgress);
                if (!ReferenceEquals(next, progress.TextureProgress)) progress.TextureProgress = next;
                next = WrapUi(progress.TextureOver);
                if (!ReferenceEquals(next, progress.TextureOver)) progress.TextureOver = next;
            }
            if (item is Control control)
            {
                resolvingUiOwner = control;
                try { EnhancedUiArtworkNative.Refresh(control, wrapUiCallback ??= WrapUi,
                    resolveNativeUiCallback ??= ResolveNativeUiRegion); }
                finally { resolvingUiOwner = null; }
            }
            if (EnhancedRuntime.Enabled && item is not Wa2Image && item.Material is ShaderMaterial uiMaterial &&
                IsArtworkShader(uiMaterial.Shader))
            {
                // ColorRect title/menu backdrops have no Texture property.
                // Keep original shader uniforms/geometry, supplying only the
                // optional typed-image samplers through the same Bind guard.
                var cur = uiMaterial.GetShaderParameter("cur_texture").AsGodotObject() as Texture2D;
                var next = uiMaterial.GetShaderParameter("next_texture").AsGodotObject() as Texture2D;
                bool ignoresCur = IsBackgroundMaskShader(uiMaterial.Shader);
                bool curArt = !ignoresCur && IsWholeShaderArtwork(cur), nextArt = IsWholeShaderArtwork(next);
                // enhanced_rendering also changes pixel-center sampling. Keep
                // that off for any material containing an unqualified layer.
                // The original shader always treats a missing/4x4 layer as empty.
                if ((curArt || nextArt) && (ignoresCur || curArt || EmptyShaderLayer(cur)) && (nextArt || EmptyShaderLayer(next)))
                {
                    if (!ignoresCur) { CollectSceneInterest(cur); ObserveUiWhole(item, cur); }
                    CollectSceneInterest(next); ObserveUiWhole(item, next);
                    shaderUi.Add(uiMaterial);
                }
            }
        }
    }

    // Admission happens after interest reconciliation and result publication.
    // A shader-backed menu image can be a story source with no hash yet; it
    // must reach the same first-readback path as a visible Wa2Image.
    private void BindShaderUi()
    {
        foreach (var material in shaderUi)
        {
            if (!GodotObject.IsInstanceValid(material)) continue;
            Mode(material);
            Bind(material, material.GetShaderParameter("cur_texture").AsGodotObject() as Texture2D, "cur");
            Bind(material, material.GetShaderParameter("next_texture").AsGodotObject() as Texture2D, "next");
        }
    }

    private static bool EmptyShaderLayer(Texture2D texture) => texture == null ||
        texture.GetWidth() == 4 && texture.GetHeight() == 4;
    private bool IsWholeShaderArtwork(Texture2D texture) => texture is ImageTexture image &&
        (sources.ContainsKey(image.GetInstanceId()) ||
         TryUiSource(image, out var ui) && ui.Policy?.Kind == "image");

    private Texture2D WrapUi(Texture2D texture)
    {
        if (texture == null || !GodotObject.IsInstanceValid(texture) || texture is EnhancedUiArtworkTexture) return texture;
        Texture2D leaf = texture;
        int depth = 0;
        while (leaf is AtlasTexture atlas && depth++ < 16) leaf = atlas.Atlas;
        if (leaf is EnhancedUiArtworkTexture) return EnhancedUiArtwork.Wrap(texture);
        if (leaf is not ImageTexture image || !TryUiSource(image, out _)) return texture;
        return EnhancedUiArtwork.Wrap(texture);
    }

    private bool TryUiSource(Texture2D original, out UiSource source)
    {
        source = null;
        if (original is not ImageTexture texture || !GodotObject.IsInstanceValid(texture)) return false;
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (component is not ("base" or "special")) return false;
        ulong identity = texture.GetInstanceId();
        if (uiSources.TryGetValue(identity, out source) && source.Component == component) return true;
        int width = texture.GetWidth(), height = texture.GetHeight();
        sources.TryGetValue(identity, out var story);
        bool tall = component == "base" && story?.TallTrusted == true;
        if (!SourceInputExtent(width, height, tall)) return false;
        string path = texture.ResourceName?.ToLowerInvariant();
        EnhancedUiArtworkPolicy.Asset asset = null;
        if (story != null) path = story.Path;
        else if (previews.TryGetValue(identity, out var preview) && preview == new Vector2I(width, height)) path = "save-preview";
        else if (uiPolicy == null || !uiPolicy.TryAsset(component, path, new Vector2I(width, height), out asset)) return false;
        if (uiSources.Count >= 1024)
        {
            var expired = new List<ulong>();
            foreach (ulong id in uiSources.Keys)
                if (GodotObject.InstanceFromId(id) == null) expired.Add(id);
            foreach (ulong id in expired) uiSources.Remove(id);
            if (uiSources.Count >= 1024 && !uiSources.ContainsKey(identity)) return false;
        }
        source = new UiSource { Component = component, Path = path, Width = width, Height = height, Policy = asset, TallTrusted = tall };
        uiSources[identity] = source;
        return true;
    }

    private void CollectSourceInterest(Source source)
    {
        if (source?.Hash == null || ArtworkWeight is not string weights) return;
        int scale = AssetOutputScale(new(source.Width, source.Height), outputScale);
        if (scale == 0) return;
        currentDemand.Add(Key(source, model, weights, scale, outputFormat));
        if (FindResident(source, scale, weights, out _, out string readyKey) != null) currentDemand.Add(readyKey);
    }
    private void CollectSceneInterest(Texture2D texture)
    {
        if (texture is ImageTexture image && sources.TryGetValue(image.GetInstanceId(), out var source))
        { demandPaths.Add(source.Path); CollectSourceInterest(source); }
    }
    private static bool NeuralUiEligible(UiSource source) =>
        !(source.Policy?.IsPrimaryTitleLettering == true && EnhancedVectorText.Enabled &&
          Wa2EngineMain.Engine?.Lang == Wa2EngineMain.Language.JP);

    private bool TryUiRegion(Texture2D original, Rect2I requested, out UiSource ui, out Rect2I region)
    {
        region = default;
        if (!TryUiSource(original, out ui) || !NeuralUiEligible(ui)) return false;
        if (ui.Policy != null) return ui.Policy.TryRegion(requested, out region);
        if (requested.Position.X < 0 || requested.Position.Y < 0 || requested.Size.X <= 0 || requested.Size.Y <= 0 ||
            (long)requested.Position.X + requested.Size.X > ui.Width || (long)requested.Position.Y + requested.Size.Y > ui.Height) return false;
        region = new(0, 0, ui.Width, ui.Height); return true;
    }
    private void ObserveUiDraw(Rid canvas, Texture2D original, Rect2I requested)
    {
        if (TryUiRegion(original, requested, out _, out var region))
            uiInterest.Observe(canvas, original.GetInstanceId(), region);
    }
    private void ObserveUiCurrent(CanvasItem owner, Texture2D original, Rect2I requested)
    {
        if (TryUiRegion(original, requested, out _, out var region))
            uiInterest.ObserveCurrent(owner.GetCanvasItem(), original.GetInstanceId(), region);
    }
    private EnhancedUiArtwork.Region? ResolveNativeUiRegion(Texture2D texture, Rect2I region)
    {
        ObserveUiCurrent(resolvingUiOwner, texture, region);
        return ResolveUiRegion(texture, region);
    }
    private void ObserveUiWhole(CanvasItem owner, Texture2D original)
    {
        if (original != null && GodotObject.IsInstanceValid(original))
            ObserveUiCurrent(owner, original, new(0, 0, original.GetWidth(), original.GetHeight()));
    }
    private void PruneUiRequests()
    {
        int count = uiRequests.Count;
        for (int i = 0; i < count; i++)
        {
            var request = uiRequests.Dequeue();
            if (activeUi.Contains(new(request.Identity, request.Region))) uiRequests.Enqueue(request);
            else uiRequested.Remove(request);
        }
        // Static draw lists need no new _Draw callback. Retry current crops
        // whose prior request was pruned or whose admission hit the queue cap.
        if (!neural || worker?.WeightSha is not string weights) return;
        foreach (var request in activeUi)
        {
            if (uiRequests.Count >= 128) break;
            if (!uiSources.TryGetValue(request.TextureIdentity, out var ui) || ui.Refused.Contains(request.Region)) continue;
            if (ui.Crops.TryGetValue(request.Region, out var crop))
            {
                int scale = AssetOutputScale(request.Region.Size, outputScale);
                if (scale == 0) continue;
                string key = Key(crop, model, weights, scale, outputFormat);
                if (textures.ContainsKey(key) || worker.Contains(key) || ArtworkDecodeContains(key) || failed.Contains(key)) continue;
            }
            var staged = new UiRequest(request.TextureIdentity, request.Region);
            if (uiRequested.Add(staged)) uiRequests.Enqueue(staged);
        }
    }

    private EnhancedUiArtwork.Region? ResolveUiRegion(Texture2D original, Rect2I requested)
    {
        ObserveSavedUi(original, requested);
        if (!SavedPresentation || ArtworkWeight is not string weights ||
            !TryUiRegion(original, requested, out var ui, out var region)) return null;
        int effectiveScale = AssetOutputScale(region.Size, outputScale);
        if (effectiveScale == 0) return null;
        if (ui.Refused.Contains(region)) return null;
        Cached ready = null;
        string key = null, readyKey = null;
        if (ui.Crops.TryGetValue(region, out var crop))
        {
            key = Key(crop, model, weights, effectiveScale, outputFormat); readyKey = key;
            if (!textures.TryGetValue(key, out ready))
                for (int lower = effectiveScale; lower >= 2 && ready == null; lower--)
                    foreach (string format in new[] { outputFormat, outputFormat == "png" ? "webp" : "png" })
                    {
                        string candidate = Key(crop, model, weights, lower, format);
                        if (textures.TryGetValue(candidate, out ready)) { readyKey = candidate; break; }
                    }
        }
        EnhancedUiArtwork.Region? binding = null;
        if (ready != null && GodotObject.IsInstanceValid(ready.Texture) && EnhancedArtworkScale.IsSetting(ready.OutputScale) &&
            ready.Texture.GetWidth() == region.Size.X * ready.OutputScale && ready.Texture.GetHeight() == region.Size.Y * ready.OutputScale)
        {
            ready.Used = frame;
            binding = new EnhancedUiArtwork.Region(ready.Texture, region);
            if (OS.IsDebugBuild() && appliedDebugKeys.Count < 512 && appliedDebugKeys.Add("ui:" + readyKey))
                GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_ui_art_applied", model,
                    source_width = ui.Width, source_height = ui.Height, source_region = new[] { region.Position.X, region.Position.Y, region.Size.X, region.Size.Y },
                    output_width = ready.Texture.GetWidth(), output_height = ready.Texture.GetHeight(),
                    scale = ready.OutputScale, format = ready.OutputFormat, requested_scale = outputScale,
                    effective_scale = effectiveScale, requested_format = outputFormat }));
            if (ready.OutputScale == effectiveScale && ready.OutputFormat == outputFormat) return binding;
        }
        if (key != null && (worker?.Contains(key) == true || ArtworkDecodeContains(key) || failed.Contains(key))) return binding;
        var request = new UiRequest(original.GetInstanceId(), region);
        if (uiRequests.Count < 128 && uiRequested.Add(request)) uiRequests.Enqueue(request);
        return binding;
    }

    private void ProcessUiRequest()
    {
        // Draw callbacks only request metadata/cache lookup. One first-use GPU
        // readback/crop is deferred here, after scene demands, never inside _Draw.
        if (EnhancedVectorText.HasPendingForegroundWork || !SavedPresentation || ArtworkWeight is not string weights) return;
        while (uiRequests.TryDequeue(out var request))
        {
            uiRequested.Remove(request);
            if (!activeUi.Contains(new(request.Identity, request.Region)) ||
                !uiSources.TryGetValue(request.Identity, out var ui) || ui.Refused.Contains(request.Region)) continue;
            if (GodotObject.InstanceFromId(request.Identity) is not ImageTexture original) continue;
            if (!ui.Crops.TryGetValue(request.Region, out var source) && !EnsureUiCropSlot(request))
            { ui.Refused.Add(request.Region); continue; }
            // A staged request can survive the worker ticket's acknowledgment.
            // The CPU decoder retains ownership until publication or retirement;
            // do not read back or submit that same known crop again meanwhile.
            if (source != null)
            {
                int knownScale = AssetOutputScale(request.Region.Size, outputScale);
                if (knownScale == 0) continue;
                string knownKey = Key(source, model, weights, knownScale, outputFormat);
                if (textures.ContainsKey(knownKey) || ArtworkDecodeContains(knownKey) || failed.Contains(knownKey) ||
                    worker?.Contains(knownKey) == true) continue;
                // An authenticated saved lookup needs only the existing hash.
                // Read back GPU pixels again only when actual inference can be
                // submitted. This includes saved-only mode during offline work.
                RequestSaved(source);
                if (!SavedAllowsInference(source) || worker == null || worker.Error != null || worker.DemandCount >= 4) continue;
            }
            uiInputPreparedFrame = frame;
            using Image image = original.GetImage();
            if (image == null || image.IsEmpty() || image.GetWidth() != ui.Width || image.GetHeight() != ui.Height)
            { ui.Refused.Add(request.Region); continue; }
            using Image cropped = image.GetRegion(request.Region);
            cropped.Convert(Image.Format.Rgba8);
            byte[] rgba = cropped.GetData();
            bool tall = ui.TallTrusted && ui.Component == "base" && IsTallSource(ui.Path, ui.Width, ui.Height) &&
                request.Region == new Rect2I(0, 0, 1280, 3362);
            if (rgba.Length != (long)request.Region.Size.X * request.Region.Size.Y * 4 ||
                !SourceInputExtent(request.Region.Size.X, request.Region.Size.Y, tall))
            { ui.Refused.Add(request.Region); return; }
            string hash = Hash(rgba);
            if (source != null && source.Hash != hash) { ui.Refused.Add(request.Region); return; }
            source ??= new Source { Width = request.Region.Size.X, Height = request.Region.Size.Y, Path = ui.Path, Hash = hash, TallTrusted = tall };
            ui.Crops[request.Region] = source;
            int effectiveScale = AssetOutputScale(request.Region.Size, outputScale);
            if (effectiveScale == 0) { ui.Refused.Add(request.Region); return; }
            string key = Key(source, model, weights, effectiveScale, outputFormat);
            if (textures.ContainsKey(key))
            {
                // The last draw had no crop hash and used its original image.
                // Identical pixels may already be resident via another asset;
                // there will be no new upload to invalidate this static control.
                EnhancedUiArtwork.Invalidate();
                savedPublicationFrame = frame;
                return;
            }
            currentDemand.Add(key);
            // A newly hashed alias may share an existing decode's identity.
            if (ArtworkDecodeContains(key)) return;
            RequestSaved(source);
            if (!SavedAllowsInference(source) || worker == null || worker.Error != null || worker.DemandCount >= 4) return;
            if (failed.Contains(key)) return;
            if (demandKeys.Count >= 512) demandKeys.Clear();
            demandKeys.Add(key);
            worker.TryEnqueue(new Work(key, model, hash, source.Width, source.Height, effectiveScale, outputFormat, rgba, false, 0));
            return;
        }
    }

    private bool TryUiWarmSource(UiRequest request, out ImageTexture original, out UiSource ui)
    {
        original = GodotObject.InstanceFromId(request.Identity) as ImageTexture;
        ui = null;
        return GodotObject.IsInstanceValid(original) &&
            TryUiRegion(original, request.Region, out ui, out var region) && region == request.Region &&
            UiWarmSourceAllowed(request.Identity, ui, region);
    }

    private void CollectUiWarmInterest()
    {
        uiWarmKeys.Clear();
        if (!neural || worker?.WeightSha is not string weights || worker.Error != null) return;
        for (int i = uiWarmRequests.Count - 1; i >= 0; i--)
        {
            var request = uiWarmRequests[i];
            if (!TryUiWarmSource(request, out _, out var ui))
            {
                uiWarmRequests.RemoveAt(i); uiWarmRegistered.Remove(request); uiWarmAttempted.Remove(request);
                continue;
            }
            if (!ui.Crops.TryGetValue(request.Region, out var source) || source.Hash == null) continue;
            int scale = AssetOutputScale(request.Region.Size, outputScale);
            if (scale != 0) uiWarmKeys.Add(Key(source, model, weights, scale, outputFormat));
        }
        // Warm cells are intentionally relevant while hidden. They are still
        // optional queue entries, so actual scene/UI demand dispatches first.
        currentForecast.UnionWith(uiWarmKeys);
    }

    private void ProcessUiPrewarm()
    {
        if (uiInputPreparedFrame == frame || EnhancedVectorText.HasPendingWork || !neural || worker?.WeightSha is not string weights ||
            worker.Error != null || worker.HasDemand || worker.PrefetchCount >= PrefetchQueueLimit) return;
        foreach (var request in uiWarmRequests)
        {
            if (uiWarmAttempted.Contains(request) ||
                activeUi.Contains(new(request.Identity, request.Region)) ||
                !TryUiWarmSource(request, out var original, out var ui)) continue;
            if (ui.Refused.Contains(request.Region)) { uiWarmAttempted.Add(request); continue; }
            int scale = AssetOutputScale(request.Region.Size, outputScale);
            if (scale == 0) { uiWarmAttempted.Add(request); continue; }
            ui.Crops.TryGetValue(request.Region, out var source);
            if (source != null)
            {
                string knownKey = Key(source, model, weights, scale, outputFormat);
                uiWarmKeys.Add(knownKey); currentForecast.Add(knownKey);
                if (textures.ContainsKey(knownKey)) { uiWarmAttempted.Add(request); continue; }
                if (uiWarmMissKeys.Contains(knownKey)) { uiWarmAttempted.Add(request); continue; }
                if (worker.Contains(knownKey) || ArtworkDecodeContains(knownKey)) continue;
                if (failed.Contains(knownKey)) { uiWarmAttempted.Add(request); continue; }
            }
            if (source == null && !EnsureUiCropSlot(request)) { uiWarmAttempted.Add(request); continue; }
            // One small input per idle frame, using the same original GPU
            // readback/crop path as visible UI. No pixels are read inside Draw.
            uiInputPreparedFrame = frame;
            using Image image = original.GetImage();
            if (image == null || image.IsEmpty() || image.GetWidth() != ui.Width || image.GetHeight() != ui.Height)
            { ui.Refused.Add(request.Region); uiWarmAttempted.Add(request); return; }
            using Image cropped = image.GetRegion(request.Region);
            cropped.Convert(Image.Format.Rgba8);
            byte[] rgba = cropped.GetData();
            if (rgba.Length != (long)request.Region.Size.X * request.Region.Size.Y * 4)
            { ui.Refused.Add(request.Region); uiWarmAttempted.Add(request); return; }
            string hash = Hash(rgba);
            if (source != null && source.Hash != hash)
            { ui.Refused.Add(request.Region); uiWarmAttempted.Add(request); return; }
            source ??= new Source { Width = request.Region.Size.X, Height = request.Region.Size.Y, Path = ui.Path, Hash = hash };
            ui.Crops[request.Region] = source;
            string key = Key(source, model, weights, scale, outputFormat);
            uiWarmKeys.Add(key); currentForecast.Add(key);
            if (textures.ContainsKey(key)) uiWarmAttempted.Add(request);
            else if (!worker.Contains(key) && !ArtworkDecodeContains(key) && !failed.Contains(key))
                // Admission is not completion: foreground demand may retire a
                // reservation before dispatch. Keep retrying after its owner
                // disappears; only a terminal miss/residency/refusal ends it.
                worker.TryEnqueue(new Work(key, model, hash, source.Width, source.Height,
                    scale, outputFormat, rgba, true, 0, CacheOnly: true));
            return;
        }
    }

    // Membership comes only from source/rectangle-qualified registrations.
    // The result's dimensions remain authenticated against its Work request.
    private bool WarmResultIsRelevant(Result result) => result.CacheOnly && uiWarmKeys.Contains(result.Key);

    private void InvalidateForecast(bool dropIndex)
    {
        ResetSavedUpcoming();
        forecastEpoch++;
        forecastTried.Clear(); forecastNames.Clear(); forecastPaths.Clear(); forecastSources.Clear(); currentForecast.Clear();
        forecastOwner = null; forecastFormat = null; forecastScanned = forecastUnavailable = false;
        if (dropIndex) forecastHash = null;
    }

    // Refresh membership even when demand/glyph work prevents optional decoding.
    // A forward cursor move must retire old predictions as well as a rewind.
    private void RefreshForecast()
    {
        currentForecast.Clear();
        if (!SavedPresentation || ArtworkWeight is not string weights) return;
        var script = engine.Script;
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (engine.State != Wa2EngineMain.GameState.GAME || script?.Format == null ||
            !ReferenceEquals(script._engine, engine) || engine.ScriptStack.Count == 0 ||
            !ReferenceEquals(engine.ScriptStack.Peek(), script) || component is not ("base" or "special"))
        { if (forecastOwner != null) InvalidateForecast(true); return; }
        bool changed = !ReferenceEquals(forecastOwner, script) || !ReferenceEquals(forecastFormat, script.Format) ||
            forecastComponent != component || forecastScript != script.ScriptName || forecastHash != script.BnrSha256 ||
            script.ScriptPos < forecastCursor;
        if (changed)
        {
            InvalidateForecast(true);
            forecastOwner = script; forecastFormat = script.Format; forecastComponent = component;
            forecastScript = script.ScriptName; forecastHash = script.BnrSha256;
        }
        forecastCursor = script.ScriptPos;
        var color = (TrialColor.Enabled, engine.TimeMode, engine.EffectMode,
            TrialColor.BackgroundChroma, TrialColor.CharacterChroma,
            TrialColor.BackgroundEffect, TrialColor.CharacterEffect, TrialColor.BackgroundCurve);
        if (forecastColor != color)
        { forecastColor = color; forecastSources.Clear(); forecastScanned = false; }
        if (skipIntent || forecastUnavailable)
        { forecastNames.Clear(); forecastScanned = false; return; }
        try
        {
            if (!forecastScanned || forecastScannedCursor != script.ScriptPos || forecastTime != engine.TimeMode)
            {
                if (!EnhancedOriginalResources.TryForecast(script, engine.TimeMode, out var candidates))
                { forecastNames.Clear(); forecastScanned = false; return; }
                forecastNames.Clear(); forecastPaths.Clear(); forecastTried.Clear();
                savedUpcomingCandidates.Clear();
                foreach (var candidate in candidates)
                {
                    if (savedUpcomingCandidates.Count < 8) savedUpcomingCandidates.Add(candidate);
                    if (forecastPaths.Count < 128 && forecastPaths.Add(candidate.Path)) forecastNames.Enqueue(candidate);
                }
                var retired = new List<string>();
                foreach (string path in forecastSources.Keys) if (!forecastPaths.Contains(path)) retired.Add(path);
                foreach (string path in retired) forecastSources.Remove(path);
                forecastScanned = true; forecastScannedCursor = script.ScriptPos; forecastTime = engine.TimeMode;
            }
            foreach (var source in forecastSources.Values)
            {
                int scale = AssetOutputScale(new(source.Width, source.Height), outputScale);
                if (scale != 0) currentForecast.Add(Key(source, model, weights, scale, outputFormat));
            }
        }
        catch (Exception) { forecastUnavailable = true; currentForecast.Clear(); forecastNames.Clear(); }
    }

    private void TryPrefetch()
    {
        if (skipIntent || forecastPreparedFrame == frame || EnhancedVectorText.HasPendingWork || !neural || worker?.WeightSha is not string weights ||
            worker.Error != null || worker.HasDemand || worker.PrefetchCount >= PrefetchQueueLimit || forecastUnavailable) return;
        try
        {
            while (forecastNames.TryPeek(out var candidate))
            {
                if (forecastTried.Count >= 128) return;
                if (demandPaths.Contains(candidate.Path) || forecastTried.Contains(candidate.Path) ||
                    !Wa2Resource.FileDic.ContainsKey(candidate.Path))
                { forecastNames.Dequeue(); continue; }
                if (forecastSources.TryGetValue(candidate.Path, out var known))
                {
                    int knownScale = AssetOutputScale(new(known.Width, known.Height), outputScale);
                    string knownKey = knownScale == 0 ? null : Key(known, model, weights, knownScale, outputFormat);
                    if (knownKey == null || FindResident(known, knownScale, weights, out _, out _) != null || worker.Contains(knownKey) || ArtworkDecodeContains(knownKey) ||
                        failed.Contains(knownKey) || prefetchDisk.Contains(knownKey))
                    { forecastNames.Dequeue(); forecastTried.Add(candidate.Path); continue; }
                    if (savedUpcomingKeys.Contains(knownKey) && savedLookups.TryGetValue(knownKey, out var lookup))
                    {
                        if (lookup.Status == "PASS")
                        { forecastNames.Dequeue(); forecastTried.Add(candidate.Path); continue; }
                        if (lookup.Status is not ("MISS" or "FAILED")) return;
                    }
                }
                byte[] rgba = Wa2Resource.ReadStoryArtworkPixels(candidate.Path, candidate.Kind == "character",
                    out int width, out int height);
                if (rgba == null)
                {
                    // The original-resource look-ahead warms only its nearest
                    // two images. Neural work may have already consumed those
                    // (often saved background/CG hits) while this later sprite
                    // still needs CPU preparation. Request it asynchronously;
                    // staying on the same dialogue must not strand it forever.
                    var preparation = EnhancedOriginalResources.RequestPreparationStatus(
                        engine.Script, engine.TimeMode, candidate.Path);
                    if (preparation == EnhancedOriginalResources.PreparationStatus.Unavailable)
                    { forecastNames.Dequeue(); forecastTried.Add(candidate.Path); continue; }
                    // Keep the next path at the head until its CPU result can
                    // be consumed. Rotating a larger forecast before consuming
                    // ready images repeatedly evicts them from the 64 MiB cache.
                    return;
                }
                forecastNames.Dequeue();
                forecastTried.Add(candidate.Path);
                bool tall = IsTallSource(candidate.Path, width, height);
                if (!SourceInputExtent(width, height, tall)) return;
                var source = new Source { Width = width, Height = height, Hash = Hash(rgba), Path = candidate.Path, TallTrusted = tall };
                forecastPreparedFrame = frame;
                forecastSources[candidate.Path] = source;
                int scale = AssetOutputScale(new(width, height), outputScale);
                if (scale == 0) return;
                string key = Key(source, model, weights, scale, outputFormat);
                currentForecast.Add(key);
                if (!textures.ContainsKey(key) && !worker.Contains(key) && !ArtworkDecodeContains(key) && !failed.Contains(key) && !prefetchDisk.Contains(key))
                    worker.TryEnqueue(new Work(key, model, source.Hash, width, height, scale, outputFormat, rgba, true, forecastEpoch));
                return; // One ready image preparation per otherwise idle frame.
            }
        }
        catch (Exception)
        { forecastUnavailable = true; currentForecast.Clear(); forecastNames.Clear();
          currentForecast.UnionWith(uiWarmKeys); worker.Reconcile(currentDemand, currentForecast); }
    }

    private void DrainResults()
    {
        // A completed neural job may wait; its decode/upload must not compete
        // with pending glyphs. Already resident artwork remains usable.
        if (EnhancedVectorText.VisiblePreparationCount != 0) return;
        int examined = 0;
        while (examined < ResultMetadataLimit && results.TryPeek(out var next))
        {
            // Keep a second eligible demand at the head with its pending key
            // intact. Cheap metadata does not consume the one-image budget,
            // and a failed decode still counts as that frame's expensive work.
            bool requiresDecode = next.Generation == generation &&
                (currentDemand.Contains(next.Key) || WarmResultIsRelevant(next) || next.CacheHit && UpcomingArtwork(next.Key)) &&
                next.Error == null && !textures.ContainsKey(next.Key) && ValidResultExtent(next);
            if (artworkDecodeTask != null && requiresDecode) break;
            if (!results.TryDequeue(out var result)) continue;
            examined++;
            if (result.Generation != generation || worker == null || !worker.Acknowledge(result.RequestId, result.Key)) continue;
            if (result.Error == null) RevalidateSavedProducerResult(result.Key);
            if (result.CacheOnly && result.Error == "offline_miss")
            {
                // A prewarm miss says nothing about whether future visible
                // demand may generate this key. Do not add it to failed.
                uiWarmMisses++;
                if (uiWarmKeys.Contains(result.Key)) uiWarmMissKeys.Add(result.Key);
                continue;
            }
            if (!currentDemand.Contains(result.Key) && !WarmResultIsRelevant(result) && !(result.CacheHit && UpcomingArtwork(result.Key)))
            {
                // The validated output already lives in the shared disk store.
                // Retiring interest is not failure and must not consume a GPU
                // upload or evict any visible resident artwork.
                staleResults++;
                if (result.Error == null)
                {
                    if (prefetchDisk.Count >= 128) prefetchDisk.Clear();
                    prefetchDisk.Add(result.Key);
                    if (result.Prefetch)
                    {
                        prefetchSuccesses++;
                        if (result.CacheHit) prefetchCacheHits++;
                        if (!demandKeys.Contains(result.Key)) prefetchBeforeDemand++;
                        PrefetchCounts();
                    }
                }
                continue;
            }
            if (result.Error != null)
            { failed.Add(result.Key); if (result.Error != "offline_miss") GD.PushWarning("Artwork fallback: " + result.Error); continue; }
            if (textures.ContainsKey(result.Key)) continue;
            if (!ValidResultExtent(result)) { failed.Add(result.Key); continue; }
            BeginArtworkDecode(new ArtworkDecodeJob(Volatile.Read(ref artworkDecodeEpoch), generation, null, result,
                result.Key, result.Width, result.Height, result.OutputScale, result.OutputFormat, result.Encoded));
            break;
        }
    }
    private static bool ValidResultExtent(Result result) =>
        EnhancedArtworkScale.IsSetting(result.OutputScale) &&
        EnhancedArtworkFormat.IsSetting(result.OutputFormat) &&
        (long)result.Width * result.Height * result.OutputScale * result.OutputScale * 4 <= TextureBudget;

    private void PrefetchCounts()
    {
        if (OS.IsDebugBuild()) GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_art_prefetch",
            completed = prefetchSuccesses, before_demand = prefetchBeforeDemand, prefetch_cache_hits = prefetchCacheHits,
            demand_cache_hits = demandCacheHits, prefetch_demand_cache_hits = prefetchDemandHits }));
    }
    private bool EvictOldest(bool force = false)
    {
        string oldest = null; long used = long.MaxValue;
        foreach (var item in textures)
            if ((force || !currentDemand.Contains(item.Key) && !savedVisibleKeys.Contains(item.Key)) && item.Value.Used < used)
            { oldest = item.Key; used = item.Value.Used; }
        if (oldest == null) return false;
        var entry = textures[oldest]; textures.Remove(oldest); textureBytes -= entry.Bytes; entry.Texture.Dispose();
        return true;
    }

    private void Enlarge(SubViewport viewport, Vector2I physicalSize)
    {
        if (!targets.TryGetValue(viewport, out var original))
        {
            if (viewport.Size != new Vector2I(1280, 720)) return;
            original = (viewport.Size, viewport.CanvasTransform, viewport.Size2DOverride, viewport.Size2DOverrideStretch); targets.Add(viewport, original);
        }
        var container = viewport.GetParent() as SubViewportContainer;
        if (container != null)
        {
            if (!presenters.TryGetValue(container, out var layout))
            { layout = (container.Stretch, container.Size, container.Scale); presenters.Add(container, layout); }
            container.Stretch = false;
        }
        // Logical dimensions drive anchors, pivots, hit areas and shader UVs.
        // CanvasTransform scaling plus physical Size also resized anchored Controls,
        // effectively magnifying them twice. Let Godot scale the logical canvas.
        viewport.Size2DOverride = original.Size;
        viewport.Size2DOverrideStretch = true;
        if (viewport.Size != physicalSize) viewport.Size = physicalSize;
        viewport.CanvasTransform = original.Transform;
        // A non-stretching presenter's minimum size depends on its child.
        // Resize the child first so an old, larger target cannot clamp a new
        // smaller presenter size or introduce drift on repeated application.
        if (container != null)
        {
            var layout = presenters[container];
            Vector2 factor = (Vector2)physicalSize / (Vector2)original.Size;
            container.Size = layout.Size * factor; container.Scale = layout.Scale / factor;
        }
    }
    private void RestoreTargets()
    {
        // Restore viewport sizes before enabling presenter stretch. A detached
        // canvas during teardown no longer has a live layout to restore.
        foreach (var item in targets)
            if (GodotObject.IsInstanceValid(item.Key) && item.Key.IsInsideTree())
            { item.Key.Size = item.Value.Size; item.Key.Size2DOverride = item.Value.LogicalSize;
              item.Key.Size2DOverrideStretch = item.Value.LogicalStretch; item.Key.CanvasTransform = item.Value.Transform; }
        foreach (var item in presenters)
            if (GodotObject.IsInstanceValid(item.Key) && item.Key.IsInsideTree())
            { item.Key.Size = item.Value.Size; item.Key.Scale = item.Value.Scale; item.Key.Stretch = item.Value.Stretch; }
        presenters.Clear(); targets.Clear();
        renderSize = pendingRenderSize = Vector2I.Zero;
        wasNativeResize = false;
        sceneNodes.Clear(); sceneTraversal.Clear(); sceneRoot = null; sceneTopologyDirty = true;
        appliedRenderSetting = double.NaN;
    }

    public override void _ExitTree()
    {
        StopSavedArtwork();
        if (GodotObject.IsInstanceValid(savedCoverLayer)) savedCoverLayer.QueueFree();
        if (stopped) return;
        stopped = true; EnhancedRuntime.Changed -= OnChanged;
        ResetArtworkDecode(true);
        RenderingServer.FramePreDraw -= ReconcileLateBindings;
        RenderingServer.FramePreDraw -= SavedArtworkPreDraw;
        EnhancedOriginalResources.Shutdown();
        EnhancedUiArtworkNative.Invalidate();
        GetTree().NodeAdded -= OnUiNodeAdded;
        GetTree().TreeChanged -= OnSceneTreeChanged;
        if (ReferenceEquals(currentHost, this))
        { EnhancedUiArtwork.ResolveRegion = null; EnhancedUiArtwork.RegisterOwner = null; EnhancedUiArtwork.ObservedDraw = null; }
        uiInterest.Dispose();
        if (ReferenceEquals(currentHost, this)) currentHost = null;
        InvalidateForecast(true);
        ClearBindings(); RestoreTargets();
        Task closingWorker = worker?.Stopped ?? stoppingWorker;
        worker?.Stop(); worker = null; generation++;
        // Process lifetime is independent of Godot once cancelled, so join on
        // final host exit before the CLR can abandon its retirement tasks.
        try
        {
            if (!Task.WhenAll(closingWorker, stoppingSavedReader).Wait(TimeSpan.FromSeconds(10)))
                GD.PushWarning("Artwork helpers exceeded their shutdown deadline");
        }
        catch (Exception failure) { GD.PushWarning("Artwork helper shutdown: " + failure.GetType().Name); }
        while (textures.Count > 0) EvictOldest(true);
        uiRequests.Clear(); uiRequested.Clear(); uiNodes.Clear(); uiNodeIds.Clear(); uiSources.Clear();
        uiWarmRequests.Clear(); uiWarmRegistered.Clear(); uiWarmAttempted.Clear(); uiWarmKeys.Clear(); uiWarmMissKeys.Clear();
        EnhancedUiArtwork.Invalidate();
    }

    // No Godot API below this line. The process, files and queues belong only
    // to this session. New model startup waits for the killed old worker to end.
    private sealed class Session
    {
        private readonly EnhancedArtworkQueue<Work> queue = new(job => job.Key, job => job.Prefetch,
            job => job with { Prefetch = false, ForecastEpoch = 0 }, prefetchCapacity: PrefetchQueueLimit);
        private readonly SemaphoreSlim available = new(0, 1);
        public int DemandCount => queue.DemandCount;
        public int PrefetchCount => queue.PrefetchCount;
        public bool HasDemand => queue.HasDemand;
        public bool Contains(string key) => queue.Contains(key);
        public readonly Task Stopped;
        private readonly CancellationTokenSource cancellation = new();
        private readonly object gate = new();
        private Process process;
        private string weightSha, error;
        public string WeightSha => Volatile.Read(ref weightSha);
        public string Error => Volatile.Read(ref error);
        private void Wake()
        { try { available.Release(); } catch (SemaphoreFullException) { } }
        public int Reconcile(IReadOnlyCollection<string> demand, IReadOnlyCollection<string> forecast)
        {
            int dropped = queue.Reconcile(demand, forecast).Length;
            if (queue.DemandCount != 0 || queue.PrefetchCount != 0) Wake();
            return dropped;
        }
        public bool TryEnqueue(Work job)
        {
            if (cancellation.IsCancellationRequested || !queue.TryEnqueue(job, out _)) return false;
            Wake(); return true;
        }
        public bool Acknowledge(long id, string key)
        {
            if (!queue.Acknowledge(id, key)) return false;
            Wake(); return true;
        }
        private static bool SmallBatchCompatible(Work first, Work next) =>
            first.Width <= 256 && first.Height <= 256 && (long)first.Width * first.Height <= 16384 &&
            next.Width == first.Width && next.Height == first.Height && next.Model == first.Model &&
            next.OutputScale == first.OutputScale && next.OutputFormat == first.OutputFormat &&
            next.Prefetch == first.Prefetch && next.ForecastEpoch == first.ForecastEpoch &&
            next.CacheOnly == first.CacheOnly;
        private async Task<EnhancedArtworkQueue<Work>.Ticket[]> Next(CancellationToken token)
        {
            while (true)
            {
                await available.WaitAsync(token).ConfigureAwait(false);
                var batch = await queue.ReserveWhenReadyAsync(SmallBatchCompatible,
                    ForegroundTextPending, AnyTextPending, token).ConfigureAwait(false);
                if (batch.Length != 0) return batch;
            }
        }
        private static bool ForegroundTextPending() => EnhancedVectorText.HasPendingForegroundWork;
        private static bool AnyTextPending() => EnhancedVectorText.HasPendingWork;
        private static bool NoTextPending() => false;
        private static bool StartupAllowed() => true;
        private Task WaitForDispatchText(IReadOnlyList<EnhancedArtworkQueue<Work>.Ticket> batch, CancellationToken token)
        {
            return EnhancedArtworkTextGate.WaitAsync(ForegroundTextPending, AnyTextPending,
                () => queue.HasWaitingDemand || batch.Any(ticket => queue.IsDemanded(ticket.Key)), token);
        }
        public Session(string workspace, string cache, string uv, string model, string policy, int generation,
            ConcurrentQueue<Result> results, Task previous)
        { Stopped = Task.Run(async () => {
            try { await previous.ConfigureAwait(false); }
            catch (Exception failure) { Volatile.Write(ref error, "Previous worker did not close: " + failure.Message); throw; }
            await Run(workspace, cache, uv, model, policy, generation, results).ConfigureAwait(false); }); }
        public void Stop()
        {
            cancellation.Cancel();
            lock (gate) { try { Kill(); } catch (Exception failure) { Volatile.Write(ref error, failure.Message); } }
        }
        private void Kill()
        {
            if (process == null) return;
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
        private async Task Run(string workspace, string cache, string uv, string model, string policy, int generation,
            ConcurrentQueue<Result> results)
        {
            var current = new List<EnhancedArtworkQueue<Work>.Ticket>();
            CancellationToken token = cancellation.Token;
            try
            {
                await EnhancedArtworkTextGate.WaitAsync(ForegroundTextPending, NoTextPending,
                    StartupAllowed, token).ConfigureAwait(false);
                await PrepareArtworkStoreAsync(workspace, uv, cache).WaitAsync(token).ConfigureAwait(false);
                string inputRoot = Path.Combine(cache, "inputs"), outputRoot = Path.Combine(cache, "images");
                Directory.CreateDirectory(inputRoot); Directory.CreateDirectory(outputRoot);
                if (new DirectoryInfo(cache).LinkTarget != null || new DirectoryInfo(inputRoot).LinkTarget != null ||
                    new DirectoryInfo(outputRoot).LinkTarget != null) throw new IOException("Linked artwork cache");
                var start = new ProcessStartInfo(uv) { UseShellExecute = false, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = workspace };
                foreach (string arg in new[] { "run", "--offline", "--python", "3.12.8", Path.Combine(workspace, "tools", "enhanced_art_worker.py"),
                    "--registry", Path.Combine(workspace, "research", "enhanced", "upscaler-candidates-v1.json"),
                    "--weights", Path.Combine(workspace, "local", "enhanced", "models"), "--model", model, "--cache", cache }) start.ArgumentList.Add(arg);
                start.Environment.Remove("PYTORCH_ENABLE_MPS_FALLBACK");
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    process = Process.Start(start) ?? throw new IOException("Artwork worker did not start");
                }
                Task stderr = DrainError(process.StandardError, token);
                using (var ready = JsonDocument.Parse(await ReadLine(process.StandardOutput, token).ConfigureAwait(false)))
                {
                    var root = ready.RootElement;
                    if (root.GetProperty("op").GetString() != "ready" ||
                        !root.GetProperty("models").TryGetProperty(model, out var modelHash) || !IsHash(modelHash.GetString()))
                        throw new IOException("Artwork worker handshake");
                    if (root.GetProperty("algorithm").GetString() != "v4-alpha-zero-extend-tile-batch" ||
                        root.GetProperty("batch_max_items").GetInt32() != 4 ||
                        root.GetProperty("batch_max_pixels").GetInt32() != 16384 ||
                        root.GetProperty("batch_max_axis").GetInt32() != 256)
                        throw new IOException("Artwork worker batch capabilities");
                    var capabilities = root.GetProperty("output_scales").GetProperty(model);
                    int nativeScale = EnhancedArtworkScale.Native(model);
                    if (capabilities.GetArrayLength() != (nativeScale == 2 ? 1 : 3))
                        throw new IOException("Artwork worker resolution capabilities");
                    for (int index = 0; index < capabilities.GetArrayLength(); index++)
                        if (capabilities[index].GetInt32() != index + 2)
                            throw new IOException("Artwork worker resolution capabilities");
                    var formats = root.GetProperty("output_formats");
                    if (formats.GetArrayLength() != 2 || formats[0].GetString() != "png" || formats[1].GetString() != "webp")
                        throw new IOException("Artwork worker format capabilities");
                    Volatile.Write(ref weightSha, modelHash.GetString());
                }
                while (true)
                {
                    var batch = await Next(token).ConfigureAwait(false);
                    var created = new Dictionary<string, Work>();
                    foreach (var ticket in batch)
                    {
                        Work job = ticket.Job;
                        string input = Path.Combine(inputRoot, job.Key + ".rgba");
                        if (File.Exists(input))
                        {
                            byte[] retained = ReadFile(input, InputLimit);
                            if (retained.Length != job.Rgba.Length || Hash(retained) != job.Hash) throw new IOException("Retained RGBA input changed");
                        }
                        else
                        {
                            long size = 0;
                            foreach (string path in Directory.EnumerateFiles(inputRoot))
                            { var info = new FileInfo(path); if (info.LinkTarget != null) throw new IOException("Linked RGBA input"); size += info.Length; }
                            if (size + job.Rgba.Length > InputBudget) throw new IOException("Preserved input budget reached; originals remain active");
                            using var file = new FileStream(input, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
                            file.Write(job.Rgba); file.Flush(true);
                            created.Add(job.Key, job);
                        }
                    }
                    // Inputs may have become obsolete during file I/O or a
                    // glyph wait. Recheck reservations at the dispatch boundary.
                    await WaitForDispatchText(batch, token).ConfigureAwait(false);
                    batch = queue.RecheckDispatch(batch, allowPrefetch: !EnhancedVectorText.HasPendingWork);
                    current.AddRange(batch);
                    RetireUndispatchedInputs(inputRoot, created, batch);
                    Wake();
                    if (batch.Length == 0) continue;
                    var requests = new List<object>(batch.Length);
                    foreach (var ticket in batch)
                    {
                        Work job = ticket.Job;
                        requests.Add(new { op = "upscale", model = job.Model, width = job.Width,
                            height = job.Height, output_scale = job.OutputScale, output_format = job.OutputFormat,
                            rgba_path = Path.Combine(inputRoot, job.Key + ".rgba"), rgba_sha256 = job.Hash, key = job.Key,
                            offline_only = job.CacheOnly || policy == "offline" ||
                                policy == "hybrid" && (long)job.Width * job.Height >= 600000 });
                    }
                    string request = batch.Length == 1 ? JsonSerializer.Serialize(requests[0])
                        : JsonSerializer.Serialize(new { op = "upscale_batch", requests });
                    await process.StandardInput.WriteLineAsync(request.AsMemory(), token).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(token).ConfigureAwait(false);
                    using var reply = JsonDocument.Parse(await ReadLine(process.StandardOutput, token).ConfigureAwait(false));
                    JsonElement rows = default;
                    if (batch.Length > 1)
                    {
                        if (reply.RootElement.GetProperty("op").GetString() != "batch_result") throw new IOException("Artwork batch reply");
                        rows = reply.RootElement.GetProperty("results");
                        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() != batch.Length)
                            throw new IOException("Artwork batch result count");
                    }
                    for (int index = 0; index < batch.Length; index++)
                    {
                        var ticket = batch[index];
                        Work job = ticket.Job;
                        var row = batch.Length == 1 ? reply.RootElement : rows[index];
                        if (row.GetProperty("op").GetString() != "result" || row.GetProperty("key").GetString() != job.Key)
                            throw new IOException("Artwork worker result identity");
                        Result completed;
                        if (row.GetProperty("status").GetString() == "MISS")
                            completed = new Result(generation, ticket.Id, job.Key, job.Width, job.Height, job.OutputScale, job.OutputFormat, null,
                                "offline_miss", job.Prefetch, job.ForecastEpoch, false, job.CacheOnly);
                        else if (row.GetProperty("status").GetString() == "FAILED")
                            completed = new Result(generation, ticket.Id, job.Key, job.Width, job.Height, job.OutputScale, job.OutputFormat, null,
                                row.GetProperty("error").GetString() ?? "Worker rejected artwork", job.Prefetch, job.ForecastEpoch, false, job.CacheOnly);
                        else
                        {
                            if (row.GetProperty("status").GetString() != "PASS") throw new IOException("Unknown artwork result status");
                            if (row.GetProperty("output_scale").GetInt32() != job.OutputScale ||
                                row.GetProperty("output_format").GetString() != job.OutputFormat)
                                throw new IOException("Artwork output resolution identity");
                            bool cacheHit = row.GetProperty("cache_hit").GetBoolean();
                            if (job.CacheOnly && !cacheHit) throw new IOException("Cache-only artwork unexpectedly ran inference");
                            string output = Path.GetFullPath(row.GetProperty("output_path").GetString());
                            if (output != Path.GetFullPath(Path.Combine(outputRoot, job.Key + "." + job.OutputFormat)))
                                throw new IOException("Artwork output path");
                            byte[] encoded = ReadFile(output, OutputLimit);
                            if (Hash(encoded) != row.GetProperty("output_sha256").GetString()) throw new IOException("Artwork output digest");
                            // Bound decoded allocation before any main-thread decoder.
                            if (!EnhancedArtworkFormat.Matches(encoded, job.OutputFormat, job.Width * job.OutputScale, job.Height * job.OutputScale))
                                throw new IOException("Artwork output must match selected resolution and lossless format");
                            // Bound unread PNG memory even when cache hits complete immediately.
                            while (results.Count >= 2) await Task.Delay(10, token).ConfigureAwait(false);
                            completed = new Result(generation, ticket.Id, job.Key, job.Width, job.Height, job.OutputScale, job.OutputFormat,
                                encoded, null, job.Prefetch, job.ForecastEpoch, cacheHit, job.CacheOnly);
                        }
                        if (queue.Complete(ticket)) results.Enqueue(completed);
                        current.Remove(ticket);
                    }
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure)
            {
                Volatile.Write(ref error, failure.Message);
                foreach (var ticket in current)
                {
                    Work job = ticket.Job;
                    if (queue.Complete(ticket)) results.Enqueue(new Result(generation, ticket.Id, job.Key, job.Width, job.Height, job.OutputScale, job.OutputFormat,
                        null, failure.Message, job.Prefetch, job.ForecastEpoch, false, job.CacheOnly));
                }
            }
            finally
            {
                lock (gate) Kill();
                if (process != null)
                {
                    // A close timeout faults Stopped, preventing a replacement
                    // process from silently overlapping an unclosed old worker.
                    try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
                    catch (Exception failure) { Volatile.Write(ref error, failure.Message); throw; }
                    finally { process.Dispose(); }
                }
            }
        }
        // Only retire successful temporary writes from this reservation which
        // never reached the worker. Existing inputs and failed/changed writes
        // remain untouched. All authentication and deletion is off-thread.
        private static void RetireUndispatchedInputs(string inputRoot, Dictionary<string, Work> created,
            IReadOnlyList<EnhancedArtworkQueue<Work>.Ticket> dispatched)
        {
            if (new DirectoryInfo(inputRoot).LinkTarget != null) throw new IOException("Linked RGBA input root");
            foreach (var item in created)
            {
                bool retained = false;
                foreach (var ticket in dispatched) if (ticket.Key == item.Key) { retained = true; break; }
                if (retained) continue;
                Work job = item.Value;
                if (!IsHash(item.Key) || item.Key != job.Key) throw new IOException("Invalid temporary input identity");
                string input = Path.Combine(inputRoot, item.Key + ".rgba");
                byte[] bytes = ReadFile(input, InputLimit);
                if (bytes.Length != job.Rgba.Length || Hash(bytes) != job.Hash)
                    throw new IOException("Undispatched RGBA input changed");
                File.Delete(input);
            }
        }

        private static byte[] ReadFile(string path, int limit)
        {
            var info = new FileInfo(path);
            if (info.LinkTarget != null || info.Length <= 0 || info.Length > limit) throw new IOException("Artwork file bound/link");
            using var stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            if (stream.Length != info.Length) throw new IOException("Artwork file changed");
            byte[] bytes = new byte[(int)stream.Length]; stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("Artwork file grew");
            return bytes;
        }
        private static async Task<string> ReadLine(StreamReader reader, CancellationToken token)
        {
            var line = new StringBuilder(); char[] one = new char[1];
            while (await reader.ReadAsync(one.AsMemory(), token).ConfigureAwait(false) != 0)
            { if (one[0] == '\n') return line.ToString();
                if (line.Length >= 32768) throw new IOException("Artwork protocol line bound"); line.Append(one[0]); }
            throw new EndOfStreamException("Artwork worker closed stdout");
        }
        private static async Task DrainError(StreamReader reader, CancellationToken token)
        {
            // Drain without retaining an unbounded log or blocking the worker.
            char[] buffer = new char[2048];
            try { while (await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false) != 0) { } }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
