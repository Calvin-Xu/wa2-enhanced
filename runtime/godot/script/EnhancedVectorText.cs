// SPDX-License-Identifier: MIT
// A raster backend for already-positioned original glyphs. It does not shape,
// measure, wrap, reveal, translate or otherwise reinterpret scenario text.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

public static class EnhancedVectorText
{
    public const string NumericFileName = "WA2NumericReconstruction.otf";
    public static string FontDirectory => Path.Combine(EnhancedPaths.DataRoot, "fonts");
    public static bool Enabled => EnhancedRuntime.Enabled && EnhancedRuntime.VectorText;
    private static FontFile body, ruby, numeric, brackets;
    private static bool loaded;
    private static Task<byte[][]> fontBytes;
    public static event Action FontsReady;
    private static int fontRenders;
    private static EnhancedGlyphStore.Context store;
    private static int diskFailures;
    private static int clearingCache;
    private const long CacheBudget = 128L << 20;
    private static long cacheBytes;
    internal readonly record struct Key(int Codepoint, bool Ruby, bool Shadow, int Density);
    private sealed class Cell
    {
        public ImageTexture Texture;
        public long Bytes;
        public LinkedListNode<Key> Node;
    }
    private static readonly Dictionary<Key, Cell> cells = new();
    private static readonly LinkedList<Key> recent = new();
    private readonly record struct Pair(int Codepoint, bool Ruby, int Density);
    private sealed class Request
    {
        public Pair Key;
        public bool Urgent;
        public bool DiskChecked;
        public LinkedListNode<Request> Node;
    }
    private sealed record Pixels(Pair Key, Request Owner, int Generation, byte[] Ink, byte[] Shadow, double Milliseconds);
    private sealed record Extraction(Pair Key, Request Owner, float[] Alpha);
    private sealed record Lookup(Request Owner, int Generation, Pixels Hit);
    private static readonly Dictionary<Pair, Request> requested = new();
    private static readonly LinkedList<Request> urgent = new(), forecast = new();
    private static readonly HashSet<Pair> unavailable = new();
    private static readonly HashSet<Wa2Label> visibleLabels = new();
    private static readonly HashSet<Pair> visiblePreparation = new();
    private static readonly HashSet<Wa2Label> visiblePreparationLabels = new();
    private static readonly Action<Wa2Label,CharRenderData,Rect2,Rect2,bool,bool> visiblePreparationObserver = ObserveVisiblePreparation;
    private static Task<Pixels[]> worker;
    private static Task<Lookup[]> diskWorker;
    private static Request[] diskWorking = Array.Empty<Request>();
    private static Extraction[] working = Array.Empty<Extraction>();
    private static readonly Queue<Pixels> ready = new();
    private static int generation, workPending, foregroundWorkPending;
    private static ulong lastPumpFrame = ulong.MaxValue;
    private const int MaximumRequests = 1024;
    private const double SliceBudgetMilliseconds = 1.0;
    private static readonly int[] OutputDensities = { 3, 4, 6, 8, 12, 16 };
    public static bool HasPendingWork => Volatile.Read(ref workPending) != 0;
    // Published only on main. Urgent current-label work conservatively includes
    // unrevealed glyphs; optional forecast and redraw acknowledgments do not.
    public static bool HasPendingForegroundWork => Volatile.Read(ref foregroundWorkPending) != 0;
    // The startup presentation gate calls PrepareVisible before observing this
    // count. Speculative text forecast requests are deliberately not included.
    public static bool HasVisiblePreparation => VisiblePreparationCount != 0 || VisibleRedrawCount != 0;
    public static int VisibleRedrawCount
    {
        get
        {
            if (!Enabled || ClearingCache || loaded && body == null && ruby == null && brackets == null) return 0;
            int count = 0;
            foreach (var label in visiblePreparationLabels)
                if (GodotObject.IsInstanceValid(label) && label.IsInsideTree() && label.IsVisibleInTree() &&
                    label.VectorPreparationDrawPending) count++;
            return count;
        }
    }
    public static int VisiblePreparationCount
    {
        get
        {
            if (!Enabled || ClearingCache) return 0;
            int count = 0;
            foreach (Pair key in visiblePreparation)
            {
                if (unavailable.Contains(key) || loaded && GlyphFont(key.Codepoint, key.Ruby) == null) continue;
                if (!loaded || !cells.ContainsKey(new Key(key.Codepoint, key.Ruby, false, key.Density)) ||
                    !cells.ContainsKey(new Key(key.Codepoint, key.Ruby, true, key.Density))) count++;
            }
            return count;
        }
    }
    internal static bool FontsInitialized => loaded;
    internal static bool TitleFaceAvailable => ruby != null;
    internal static void TrackVisibleLabel(Wa2Label label) => visibleLabels.Add(label);
    internal static void UntrackVisibleLabel(Wa2Label label) => visibleLabels.Remove(label);

    // Visit the real body's/ruby's nondrawing submissions without allocating
    // fixture records or an eligibility set for each label. This
    // discovers exact current-page raster densities even while the engine's
    // processing is paused behind an opaque presentation cover. It never
    // reparses text, advances reveal state or invokes a canvas draw resolver.
    public static void PrepareVisible()
    {
        visiblePreparation.Clear();
        visiblePreparationLabels.Clear();
        // Clearing pauses the producer. Treat that period as original-art
        // fallback so a reveal never waits for work we cannot currently run.
        if (!Enabled || ClearingCache) { RefreshForegroundPending(); return; }
        foreach (Wa2Label label in visibleLabels)
        {
            if (!GodotObject.IsInstanceValid(label) || !label.IsInsideTree() ||
                !label.IsVisibleInTree() || label.PreferOriginalBitmap) continue;
            label.VisitVectorPreparation(visiblePreparationObserver);
        }
        if (visiblePreparation.Count != 0) RequestFonts();
        foreach (Pair key in visiblePreparation)
            if (!loaded || GlyphFont(key.Codepoint, key.Ruby) != null) Enqueue(key, true);
        ProcessPending();
        foreach (var label in visiblePreparationLabels) label.RefreshVectorPreparationDraw();
        RefreshForegroundPending(); // ProcessPending may already have pumped this frame.
    }
    private static void ObserveVisiblePreparation(Wa2Label label,CharRenderData glyph,Rect2 target,Rect2 source,bool ruby,bool shadow)
    {
        if (!Eligible(glyph) || !ruby && label.Rect1Size != 40 ||
            target.Size.X <= 0 || target.Size.Y <= 0 || source.Size.X <= 0 || source.Size.Y <= 0) return;
        visiblePreparationLabels.Add(label);
        var key = new Pair(glyph.UnicodeCodepoint.Value, ruby, Density(label, target, source, ruby));
        if (visiblePreparation.Count < MaximumRequests) visiblePreparation.Add(key);
    }
    public static int PendingGlyphs => requested.Count;
    public static int PublishedGlyphs { get; private set; }
    public static int DrawMissCount { get; private set; }
    public static double ForegroundMilliseconds { get; private set; }
    public static double MaximumSliceMilliseconds { get; private set; }
    public static double WorkerMilliseconds { get; private set; }
    internal static int PublicationVersion { get; private set; }
    internal static int CacheEpoch { get; private set; }
    public static int DiskHits { get; private set; }
    public static int DiskMisses { get; private set; }
    public static int DiskFailures => Volatile.Read(ref diskFailures);
    public static string StoreDirectory => EnhancedGlyphStore.DirectoryPath;
    public static bool ClearingCache => Volatile.Read(ref clearingCache) != 0;
    public static Font NumericFont { get { RequestFonts(); return numeric; } }
    public static bool BodyAvailable { get { RequestFonts(); return body != null; } }
    public static bool RubyAvailable { get { RequestFonts(); return ruby != null; } }
    // Title artwork uses the verified DB face at 24 px, independently of the
    // scenario cell layout and its M-weight glyph/shadow cache.
    internal static FontFile TitleFont { get { RequestFonts(); return ruby; } }
    internal static FontFile TitleRegularFont { get { RequestFonts(); return body; } }
    public static long CachedBytes => cacheBytes;
    public static int CachedGlyphs => cells.Count;
    public static int RasterizationCount { get; private set; }

    private static byte[] Read(string directory, string userFonts, string name, string digest, bool installed)
    {
        foreach (string path in installed ? new[] { Path.Combine(directory, name), Path.Combine(userFonts, name) }
            : new[] { Path.Combine(directory, name) })
        {
            try
            {
                if (!File.Exists(path)) continue;
                var info = new FileInfo(path);
                if (info.Length is <= 0 or > (32 << 20)) continue;
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length != info.Length || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest, StringComparison.OrdinalIgnoreCase)) continue;
                return bytes;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        return null;
    }
    private static FontFile Face(byte[] bytes)
    {
        if (bytes == null) return null;
        var font = new FontFile { Data = bytes };
        font.Hinting = TextServer.Hinting.None;
        font.ForceAutohinter = false;
        font.Antialiasing = TextServer.FontAntialiasing.Gray;
        font.SubpixelPositioning = TextServer.SubpixelPositioning.Disabled;
        font.DisableEmbeddedBitmaps = true;
        font.AllowSystemFallback = false;
        font.MultichannelSignedDistanceField = false;
        font.GenerateMipmaps = false;
        font.Oversampling = 1;
        return font;
    }
    private static void RequestFonts()
    {
        if (loaded || fontBytes != null) return;
        // Resolve settings on the main thread; file I/O and SHA validation use
        // immutable captured paths on a worker, with no Godot calls.
        string directory = FontDirectory;
        string rasterizer = "godot=" + Engine.GetVersionInfo()["string"].AsString() + ";os=" + OS.GetName();
        store = EnhancedGlyphStore.CreateContext(StoreDirectory, rasterizer);
        string userFonts = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile), "Library", "Fonts");
        fontBytes = Task.Run(() => new[] {
            Read(directory, userFonts, "FOT-SeuratPro-M.otf", "3315d9424f3da3f942f6b752aa3b0882af5aacccd7c5e598ea60f4d8617839a4", true),
            Read(directory, userFonts, "FOT-SeuratPro-DB.otf", "f5587739628c4d8eba3f21343bc9260487efa15527ae8b16db8140ad82d87410", true),
            Read(directory, userFonts, NumericFileName, EnhancedGlyphStore.CustomFontHash, false) });
        Volatile.Write(ref workPending, 1);
    }
    private static void BindFonts()
    {
        RequestFonts();
        if (loaded || !fontBytes.IsCompleted) return;
        loaded = true;
        if (fontBytes.IsCompletedSuccessfully)
        {
            byte[][] bytes = fontBytes.Result;
            body = Face(bytes[0]); ruby = Face(bytes[1]); numeric = Face(bytes[2]);
            if (numeric != null) numeric.Oversampling = 4;
            // One custom font file, with separate face raster settings: scenario
            // brackets use the same coverage extraction as the other body glyphs.
            brackets = Face(bytes[2]);
        }
        else _ = fontBytes.Exception;
        fontBytes = null;
        PublicationVersion++;
        FontsReady?.Invoke();
    }

    // Alternate encoded spellings and private glyphs are not interchangeable
    // with their semantic Unicode value. They retain the exact original tile.
    public static bool CanDraw(CharRenderData glyph)
    {
        if (!Eligible(glyph)) return false;
        // Font initialization belongs to the warmup pump, never a draw miss.
        if (!loaded) return false;
        FontFile font = GlyphFont(glyph.UnicodeCodepoint.Value, glyph.Ruby);
        return font != null && font.HasChar(glyph.UnicodeCodepoint.Value);
    }

    private static FontFile GlyphFont(int codepoint, bool small) =>
        EnhancedGlyphStore.UsesCustomBracket(codepoint, small) ? brackets : small ? ruby : body;

    private static bool Eligible(CharRenderData glyph)
    {
        if (!Enabled || Wa2EngineMain.Engine != null && Wa2EngineMain.Engine.Lang != Wa2EngineMain.Language.JP ||
            glyph.AtlasIndex < 0 || glyph.AtlasIndex == JapaneseGlyphMap.FallbackIndex ||
            glyph.UnicodeCodepoint is not int cp || cp < 0x80 ||
            cp is >= 0xe000 and <= 0xf8ff || cp == 0xfffd || cp is >= 0xff61 and <= 0xff9f) return false;
        if (glyph.SourceUnit != null && (glyph.SourceUnit.HalfWidth || glyph.SourceUnit.LookupUnit >= 0xfa00)) return false;
        return true;
    }

    internal static Transform2D LabelRasterTransform(CanvasItem item) =>
        item.GetViewport() is SubViewport viewport && viewport.GetParent() is not SubViewportContainer
            ? item.GetGlobalTransformWithCanvas() : EnhancedRenderScale.ScreenTransform(item);

    private static int Density(CanvasItem item, Rect2 target, Rect2 source, bool small)
    {
        Transform2D screen = LabelRasterTransform(item);
        double ratio = Math.Max(screen.X.Length() * target.Size.X / source.Size.X,
            screen.Y.Length() * target.Size.Y / source.Size.Y);
        return OutputDensity(ratio);
    }
    // Stored masks target a 3x (4K) canvas. Larger original size tags still
    // select enough physical pixels; this is not a cap on actual text size.
    internal static int OutputDensity(double ratio)
    {
        foreach (int candidate in OutputDensities)
            if (ratio <= candidate) return candidate;
        return 16;
    }
    private static int RasterDensity(int output, bool small)
    {
        int quantum = small ? 8 : 4;
        return (output + quantum - 1) / quantum * quantum;
    }

    public static bool TryDraw(Wa2Label label, Rect2 target, Rect2 source, Color colour,
        bool shadow, CharRenderData glyph, bool small, int cellSize)
    {
        if (label.PreferOriginalBitmap || !Eligible(glyph) || cellSize != (small ? 24 : 40) || target.Size.X <= 0 || target.Size.Y <= 0) return false;
        if (loaded && GlyphFont(glyph.UnicodeCodepoint.Value, small) == null) return false;
        int density = Density(label, target, source, small);
        var key = new Key(glyph.UnicodeCodepoint.Value, small, shadow, density);
        ImageTexture texture;
        if (label.TryRetainedVectorTexture(key, out texture)) { }
        else if (!cells.TryGetValue(key, out Cell cell))
        {
            var pair = new Pair(key.Codepoint, small, density);
            if (unavailable.Contains(pair)) return false;
            Enqueue(pair, true);
            DrawMissCount++;
            label.VectorPending();
            // An unpredicted glyph retains the original tile for this draw.
            // No CPU filter, font raster, upload or worker wait occurs here.
            return false;
        }
        else { texture = cell.Texture; recent.Remove(cell.Node); recent.AddFirst(cell.Node); }
        Vector2 tile = new((glyph.AtlasIndex % 80) * cellSize, (glyph.AtlasIndex / 80) * cellSize);
        Rect2 localSource = new((source.Position - tile) * density, source.Size * density);
        label.RetainVectorTexture(key, texture);
        // A physical-size mask must be area filtered when shown below its
        // raster density; sparse bilinear samples would thicken/thin small ink.
        label.TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps;
        label.DrawTextureRectRegion(texture, target, localSource, colour);
        return true;
    }

    private static void Enqueue(Pair key, bool isUrgent)
    {
        if (ClearingCache || unavailable.Contains(key) || cells.ContainsKey(new Key(key.Codepoint, key.Ruby, false, key.Density)) &&
            cells.ContainsKey(new Key(key.Codepoint, key.Ruby, true, key.Density))) return;
        if (requested.TryGetValue(key, out Request existing))
        {
            if (isUrgent) Volatile.Write(ref foregroundWorkPending, 1);
            if (isUrgent && !existing.Urgent)
            {
                existing.Urgent = true;
                if (existing.Node.List != null) { forecast.Remove(existing.Node); urgent.AddLast(existing.Node); }
            }
            return;
        }
        if (requested.Count >= MaximumRequests)
        {
            if (!isUrgent || forecast.Last == null) return;
            Request retired = forecast.Last.Value;
            forecast.RemoveLast(); requested.Remove(retired.Key);
        }
        var request = new Request { Key = key, Urgent = isUrgent };
        if (isUrgent) Volatile.Write(ref foregroundWorkPending, 1);
        request.Node = (isUrgent ? urgent : forecast).AddLast(request);
        requested.Add(key, request);
        Volatile.Write(ref workPending, 1);
    }

    // Speculation can be discarded on a seek, branch/load or density change.
    // A single already-running managed job may finish as harmless cache work.
    public static void DiscardSpeculativeWork()
    {
        foreach (Request request in forecast) requested.Remove(request.Key);
        forecast.Clear();
        UpdatePending();
    }
    public static void Shutdown()
    {
        generation++;
        requested.Clear(); urgent.Clear(); forecast.Clear(); ready.Clear();
        visiblePreparation.Clear();
        visiblePreparationLabels.Clear();
        // Never join a worker from the scene thread. Its managed-only result is
        // rejected by generation when a subsequent host drains it.
        Volatile.Write(ref workPending, 0);
        Volatile.Write(ref foregroundWorkPending, 0);
    }
    public static async Task<EnhancedGlyphStore.Usage> ClearPersistentCacheAsync()
    {
        if (EnhancedGlyphBake.Running) throw new InvalidOperationException("Glyph baking is active");
        if (Interlocked.CompareExchange(ref clearingCache, 1, 0) != 0) throw new InvalidOperationException("Glyph cache cleanup is active");
        try
        {
            RequestFonts();
            Shutdown();
            cells.Clear(); recent.Clear(); cacheBytes = 0;
            unavailable.Clear(); CacheEpoch++; PublicationVersion++;
            EnhancedGlyphStore.Context previous = store;
            try { return await EnhancedGlyphStore.ClearAsync(previous.Directory); }
            finally { store = EnhancedGlyphStore.CreateContext(previous.Directory, previous.Rasterizer); }
        }
        finally { Volatile.Write(ref clearingCache, 0); }
    }
    private static void UpdatePending()
    {
        Volatile.Write(ref workPending,
            Enabled && (requested.Count != 0 || worker != null || diskWorker != null || ready.Count != 0 || fontBytes != null) ? 1 : 0);
        RefreshForegroundPending();
    }
    // Main-thread publication only. Worker callers use the volatile property.
    internal static void RefreshForegroundPending()
    {
        bool pending = false;
        if (Enabled && !ClearingCache)
        {
            foreach (var request in requested.Values)
                if (request.Urgent) { pending = true; break; }
            pending |= VisiblePreparationCount != 0 || EnhancedTitleVectorLabel.VisiblePreparationCount != 0;
        }
        Volatile.Write(ref foregroundWorkPending, pending ? 1 : 0);
    }

    public static void PrewarmSource(JapaneseTextSource source, CanvasItem scaleContext, bool urgent = false)
    {
        if (!Enabled || source == null || !GodotObject.IsInstanceValid(scaleContext) || !scaleContext.IsInsideTree() ||
            Wa2EngineMain.Engine != null && Wa2EngineMain.Engine.Lang != Wa2EngineMain.Language.JP) return;
        Transform2D transform = LabelRasterTransform(scaleContext);
        double screen = Math.Max(transform.X.Length(), transform.Y.Length());
        if (!double.IsFinite(screen) || screen <= 0) return;
        var label = scaleContext as Wa2Label;
        if (label?.PreferOriginalBitmap == true) return;
        int nominal = label?.FontSize ?? 28;
        int denominator = label?.DescriptorFontSize > 0 ? label.DescriptorFontSize : nominal;
        var bodyDensities = new HashSet<int> { OutputDensity(screen * nominal / Math.Max(8, denominator)) };
        string tokens = source.ParserTokens;
        bool hasRuby = tokens.Contains("<R", StringComparison.OrdinalIgnoreCase);
        // This is a conservative density hint, not another layout engine. The
        // unchanged parser still decides exact glyph roles, sizes and positions.
        for (int i = 0; i + 2 < tokens.Length; i++)
            if (tokens[i] == '<' && (tokens[i + 1] == 'F' || tokens[i + 1] == 'f'))
            {
                int at = i + 2, value = 0;
                while (at < tokens.Length && tokens[at] is >= '0' and <= '9' && value <= 56)
                    value = value * 10 + tokens[at++] - '0';
                if (value is >= 8 and <= 56) bodyDensities.Add(OutputDensity(screen * value / Math.Max(8, denominator)));
            }
        int rubyDensity = OutputDensity(Math.Max(1, screen));
        for (int i = 0; i < Math.Min(source.Count, 2048); i++)
        {
            JapaneseTextUnit unit = source[i];
            if (unit.UnicodeCodepoint is not int cp || cp < 0x80 || cp == 0xfffd || cp is >= 0xe000 and <= 0xf8ff ||
                cp is >= 0xff61 and <= 0xff9f || unit.HalfWidth || unit.LookupUnit >= 0xfa00 ||
                unit.AtlasIndex < 0 || unit.AtlasIndex == JapaneseGlyphMap.FallbackIndex) continue;
            foreach (int density in bodyDensities) Enqueue(new Pair(cp, false, density), urgent);
            if (hasRuby) Enqueue(new Pair(cp, true, rubyDensity), urgent);
        }
    }
    public static void PrewarmLabel(Wa2Label label)
    {
        if (!GodotObject.IsInstanceValid(label)) return;
        PrewarmSource(label.EncodedTextSource, label, true);
    }

    public static void ProcessPending()
    {
        ulong frame = Engine.GetProcessFrames();
        if (lastPumpFrame == frame) return;
        lastPumpFrame = frame;
        if (ClearingCache) { Volatile.Write(ref workPending, 0); Volatile.Write(ref foregroundWorkPending, 0); return; }
        if (!Enabled)
        {
            if (requested.Count != 0 || ready.Count != 0) Shutdown();
            if (worker?.IsCompleted == true) { _ = worker.Exception; worker = null; working = Array.Empty<Extraction>(); }
            if (diskWorker?.IsCompleted == true) { _ = diskWorker.Exception; diskWorker = null; diskWorking = Array.Empty<Request>(); }
            Volatile.Write(ref workPending, 0);
            Volatile.Write(ref foregroundWorkPending, 0);
            return;
        }
        long start = Stopwatch.GetTimestamp();
        try
        {
            BindFonts();
            if (!loaded) return;
            if (diskWorker?.IsCompleted == true)
            {
                var finished = diskWorker; diskWorker = null;
                if (finished.IsCompletedSuccessfully)
                {
                    foreach (Lookup lookup in finished.Result)
                    {
                        Request request = lookup.Owner;
                        if (lookup.Generation != generation || !requested.TryGetValue(request.Key, out Request current) ||
                            !ReferenceEquals(current, request)) continue;
                        if (lookup.Hit != null) { DiskHits++; ready.Enqueue(lookup.Hit); }
                        else
                        {
                            DiskMisses++; request.DiskChecked = true;
                            request.Node = (request.Urgent ? urgent : forecast).AddFirst(request);
                        }
                    }
                }
                else
                {
                    _ = finished.Exception; Interlocked.Increment(ref diskFailures);
                    foreach (Request request in diskWorking)
                        if (requested.TryGetValue(request.Key, out Request current) && ReferenceEquals(current, request))
                        {
                            request.DiskChecked = true;
                            request.Node = (request.Urgent ? urgent : forecast).AddFirst(request);
                        }
                }
                diskWorking = Array.Empty<Request>();
            }
            if (worker != null)
            {
                if (!worker.IsCompleted) return;
                Task<Pixels[]> finished = worker; worker = null;
                if (finished.IsCompletedSuccessfully)
                {
                    foreach (Pixels pixels in finished.Result)
                    {
                        WorkerMilliseconds += pixels.Milliseconds;
                        if (pixels.Generation == generation) ready.Enqueue(pixels);
                    }
                }
                else
                {
                    _ = finished.Exception;
                    foreach (Extraction item in working)
                        if (requested.TryGetValue(item.Key, out Request current) && ReferenceEquals(current, item.Owner))
                        { requested.Remove(item.Key); unavailable.Add(item.Key); }
                    PublicationVersion++;
                    GD.PushWarning("文字画像の準備に失敗したため、元の文字画像を使用します。");
                }
                working = Array.Empty<Extraction>();
            }
            // Ink+shadow publish together so a frame never mixes two backends
            // within a newly prepared glyph. Each pair is the indivisible unit;
            // the time budget stops further units, it is not a hard realtime cap.
            while (ready.TryDequeue(out Pixels pixels))
            {
                if (requested.TryGetValue(pixels.Key, out Request current) && ReferenceEquals(current, pixels.Owner))
                    requested.Remove(pixels.Key);
                if (pixels.Generation == generation)
                {
                    Publish(pixels.Key, false, pixels.Ink);
                    Publish(pixels.Key, true, pixels.Shadow);
                    PublicationVersion++;
                }
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= SliceBudgetMilliseconds) return;
            }
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= SliceBudgetMilliseconds) return;
            var batch = new List<Extraction>(8);
            var lookups = new List<Request>(8);
            for (int count = 0; count < 8; count++)
            {
                LinkedList<Request> queue = urgent.Count != 0 ? urgent : forecast;
                if (queue.First == null) break;
                Request request = queue.First.Value;
                if (!request.DiskChecked && diskWorker != null) break;
                queue.RemoveFirst();
                // An absent custom face retains the original bitmap. Do not
                // publish another face's pixels under a custom-font cache key.
                if (GlyphFont(request.Key.Codepoint, request.Key.Ruby) == null)
                { requested.Remove(request.Key); unavailable.Add(request.Key); PublicationVersion++; continue; }
                if (!request.DiskChecked) { lookups.Add(request); continue; }
                float[] alpha = Extract(request.Key);
                if (alpha == null)
                { requested.Remove(request.Key); unavailable.Add(request.Key); PublicationVersion++; }
                else batch.Add(new Extraction(request.Key, request, alpha));
                if (Stopwatch.GetElapsedTime(start).TotalMilliseconds >= SliceBudgetMilliseconds) break;
            }
            int currentGeneration = generation;
            EnhancedGlyphStore.Context capturedStore = store;
            if (lookups.Count != 0)
            {
                diskWorking = lookups.ToArray();
                Request[] capturedLookups = diskWorking;
                diskWorker = Task.Run(() =>
                {
                    var results = new Lookup[capturedLookups.Length];
                    for (int i = 0; i < capturedLookups.Length; i++)
                    {
                        Request request = capturedLookups[i]; Pair key = request.Key;
                        Pixels hit = null;
                        if (EnhancedGlyphStore.TryRead(capturedStore, StoreKey(key), out var masks))
                            hit = new Pixels(key, request, currentGeneration, Encode(masks.Ink), Encode(masks.Shadow), 0);
                        results[i] = new Lookup(request, currentGeneration, hit);
                    }
                    return results;
                });
            }
            if (batch.Count == 0) return;
            working = batch.ToArray();
            Extraction[] captured = working;
            // One bounded CPU-filter worker; cache reads have a separate bounded
            // I/O task. Godot objects stay on the main thread; only arrays cross.
            worker = Task.Run(() =>
            {
                var result = new Pixels[captured.Length];
                for (int i = 0; i < captured.Length; i++) result[i] = BuildPixels(captured[i], currentGeneration, capturedStore);
                return result;
            });
        }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            ForegroundMilliseconds += elapsed;
            MaximumSliceMilliseconds = Math.Max(MaximumSliceMilliseconds, elapsed);
            UpdatePending();
        }
    }
    private static EnhancedGlyphStore.Key StoreKey(Pair pair) => new(pair.Codepoint, pair.Ruby, pair.Density);
    private static Pixels BuildPixels(Extraction extraction, int ownerGeneration, EnhancedGlyphStore.Context capturedStore)
    {
        Pair key = extraction.Key;
        long start = Stopwatch.GetTimestamp();
        var masks = BuildMasks(StoreKey(key), extraction.Alpha);
        try { EnhancedGlyphStore.Write(capturedStore, StoreKey(key), masks); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { Interlocked.Increment(ref diskFailures); } // Optional storage must not hide valid prepared text.
        return new Pixels(key, extraction.Owner, ownerGeneration, Encode(masks.Ink), Encode(masks.Shadow), Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }
    internal static bool PrepareBakeFonts()
    {
        BindFonts();
        if (!loaded) return false;
        if (body == null || ruby == null || brackets == null || store == null)
            throw new InvalidDataException("Verified glyph fonts are unavailable");
        return true;
    }
    internal static EnhancedGlyphStore.Context BakeContext => store;
    internal static float[] ExtractForBake(EnhancedGlyphStore.Key key)
    {
        if (!EnhancedGlyphStore.Valid(key)) throw new ArgumentException("Invalid baked glyph");
        return Extract(new Pair(key.Codepoint, key.Ruby, key.Density)) ??
            throw new InvalidDataException("A requested glyph is unavailable in the verified font");
    }
    internal static EnhancedGlyphStore.Masks BuildMasks(EnhancedGlyphStore.Key key, float[] alpha)
    {
        if (!EnhancedGlyphStore.Valid(key)) throw new InvalidDataException("Invalid glyph mask identity");
        int internalDensity = RasterDensity(key.Density, key.Ruby), cell = key.Ruby ? 24 : 40;
        if (alpha.Length != cell * internalDensity * cell * internalDensity) throw new InvalidDataException("Glyph coverage extent mismatch");
        float[] shadow = Shadow(alpha, cell * internalDensity, internalDensity, key.Ruby);
        return new EnhancedGlyphStore.Masks(ReduceMask(alpha, cell * internalDensity, cell * key.Density),
            ReduceMask(shadow, cell * internalDensity, cell * key.Density));
    }
    // Area integration preserves fractional origins and calibrated edge weight.
    // Compression is lossless after this deliberate output-resolution reduction.
    internal static byte[] ReduceMask(float[] source, int input, int output)
    {
        if (input < output || input > 640 || output < 1 || source.Length != input * input) throw new InvalidDataException("Invalid glyph reduction");
        var result = new byte[output * output];
        if (input == output)
        {
            for (int i = 0; i < source.Length; i++) result[i] = (byte)Math.Clamp((int)MathF.Round(source[i] * 255), 0, 255);
            return result;
        }
        double ratio = (double)input / output;
        for (int y = 0; y < output; y++) for (int x = 0; x < output; x++)
        {
            double left = x * ratio, right = (x + 1) * ratio, top = y * ratio, bottom = (y + 1) * ratio, value = 0;
            for (int yy = (int)Math.Floor(top); yy < Math.Min(input, (int)Math.Ceiling(bottom)); yy++)
            {
                double vertical = Math.Max(0, Math.Min(yy + 1, bottom) - Math.Max(yy, top));
                for (int xx = (int)Math.Floor(left); xx < Math.Min(input, (int)Math.Ceiling(right)); xx++)
                    value += source[yy * input + xx] * vertical * Math.Max(0, Math.Min(xx + 1, right) - Math.Max(xx, left));
            }
            result[y * output + x] = (byte)Math.Clamp((int)Math.Round(value * 255 / (ratio * ratio), MidpointRounding.ToEven), 0, 255);
        }
        return result;
    }
    private static byte[] Encode(byte[] alpha)
    {
        var rgba = new byte[alpha.Length * 4];
        for (int i = 0; i < alpha.Length; i++)
        { rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255; rgba[i * 4 + 3] = alpha[i]; }
        return rgba;
    }
    private static byte[] Encode(float[] alpha)
    {
        byte[] rgba = new byte[alpha.Length * 4];
        for (int i = 0; i < alpha.Length; i++)
        { rgba[i * 4] = rgba[i * 4 + 1] = rgba[i * 4 + 2] = 255; rgba[i * 4 + 3] = (byte)Math.Clamp((int)MathF.Round(alpha[i] * 255), 0, 255); }
        return rgba;
    }
    private static void Publish(Pair pair, bool shadow, byte[] rgba)
    {
        Key key = new(pair.Codepoint, pair.Ruby, shadow, pair.Density);
        int extent = (pair.Ruby ? 24 : 40) * pair.Density;
        using Image image = Image.CreateFromData(extent, extent, false, Image.Format.Rgba8, rgba);
        image.GenerateMipmaps();
        ImageTexture texture = ImageTexture.CreateFromImage(image);
        if (cells.Remove(key, out Cell replaced)) { recent.Remove(replaced.Node); cacheBytes -= replaced.Bytes; }
        var cell = new Cell { Texture = texture, Bytes = (long)texture.GetWidth() * texture.GetHeight() * 16 / 3 };
        cell.Node = recent.AddFirst(key); cells.Add(key, cell); cacheBytes += cell.Bytes;
        PublishedGlyphs++;
        while (cacheBytes > CacheBudget && recent.Count > 2)
        {
            Key oldest = recent.Last.Value;
            // Retire complete pairs as well: another label must not see only
            // vector ink while its shadow falls back to the bitmap backend.
            Key other = new(oldest.Codepoint, oldest.Ruby, !oldest.Shadow, oldest.Density);
            if (cells.Remove(oldest, out Cell first)) { cacheBytes -= first.Bytes; recent.Remove(first.Node); }
            if (cells.Remove(other, out Cell second)) { cacheBytes -= second.Bytes; recent.Remove(second.Node); }
        }
    }

    private static float[] Extract(Pair key)
    {
        FontFile font = GlyphFont(key.Codepoint, key.Ruby);
        if (font == null || !font.HasChar(key.Codepoint)) return null;
        RasterizationCount++;
        int density = RasterDensity(key.Density, key.Ruby), cell = key.Ruby ? 24 : 40;
        int size = key.Ruby ? 85 * density / 8 : 113 * density / 4;
        int glyph = font.GetGlyphIndex(size, key.Codepoint, 0);
        if (glyph == 0) return null;
        Vector2I sizeKey = new(size, 0);
        font.RenderGlyph(0, sizeKey, glyph);
        int page = font.GetGlyphTextureIdx(0, sizeKey, glyph);
        if (page < 0 && key.Codepoint == 0x3000 && font.GetGlyphUVRect(0, sizeKey, glyph).Size == Vector2.Zero)
            return new float[cell * density * cell * density]; // Verified ideographic space has no ink or texture page.
        if (page < 0) return null;
        Rect2 uv = font.GetGlyphUVRect(0, sizeKey, glyph);
        Vector2 offset = font.GetGlyphOffset(0, sizeKey, glyph);
        // Disabled subpixel positioning yields integer coverage origins. Do
        // not silently truncate a future backend's fractional glyph bearings.
        if (!float.IsFinite(offset.X) || !float.IsFinite(offset.Y) ||
            Math.Abs(offset.X - MathF.Round(offset.X)) > .001 || Math.Abs(offset.Y - MathF.Round(offset.Y)) > .001) return null;
        using Image atlas = font.GetTextureImage(0, sizeKey, page);
        if (atlas == null || atlas.IsEmpty()) return null;
        int channels, alphaChannel;
        if (atlas.GetFormat() == Image.Format.La8) { channels = 2; alphaChannel = 1; }
        else if (atlas.GetFormat() == Image.Format.Rgba8) { channels = 4; alphaChannel = 3; }
        else return null; // Never assume a different atlas channel is coverage.
        if (!float.IsFinite(uv.Position.X) || !float.IsFinite(uv.Position.Y) ||
            !float.IsFinite(uv.Size.X) || !float.IsFinite(uv.Size.Y) ||
            uv.Position.X < 0 || uv.Position.Y < 0 || uv.Size.X < 0 || uv.Size.Y < 0 ||
            uv.End.X > atlas.GetWidth() || uv.End.Y > atlas.GetHeight() ||
            Math.Abs(uv.Position.X - MathF.Round(uv.Position.X)) > .001 ||
            Math.Abs(uv.Position.Y - MathF.Round(uv.Position.Y)) > .001 ||
            Math.Abs(uv.Size.X - MathF.Round(uv.Size.X)) > .001 ||
            Math.Abs(uv.Size.Y - MathF.Round(uv.Size.Y)) > .001) return null;
        int glyphWidth = (int)uv.Size.X, glyphHeight = (int)uv.Size.Y;
        byte[] pixels = Array.Empty<byte>();
        if (glyphWidth > 0 && glyphHeight > 0)
        {
            // GetData marshals a managed copy. Copy only this glyph's exact UV
            // region, rather than its potentially multi-megabyte source page.
            // The original integer UV selection and alpha channels stay exact.
            using Image region = atlas.GetRegion(new Rect2I((int)uv.Position.X, (int)uv.Position.Y, glyphWidth, glyphHeight));
            if (region == null || region.IsEmpty() || region.GetFormat() != atlas.GetFormat() ||
                region.GetWidth() != glyphWidth || region.GetHeight() != glyphHeight) return null;
            pixels = region.GetData();
            if (pixels.LongLength != (long)glyphWidth * glyphHeight * channels) return null;
        }
        int extent = cell * density;
        var alpha = new float[extent * extent];
        int left = 5 * density + (int)MathF.Round(offset.X);
        int top = (key.Ruby ? 14 : 29) * density + (int)MathF.Round(offset.Y);
        for (int y = 0; y < glyphHeight; y++)
            for (int x = 0; x < glyphWidth; x++)
            {
                int dx = left + x, dy = top + y;
                if (dx >= 0 && dy >= 0 && dx < extent && dy < extent)
                    alpha[dy * extent + dx] = pixels[(y * glyphWidth + x) * channels + alphaChannel] / 255f;
            }
        // Cells are standalone copies; periodically release FreeType's source
        // pages instead of retaining a second unbounded glyph atlas in memory.
        // ClearCache removes the face/cache itself, including character
        // availability. Only retire this face's raster-size pages here.
        if (++fontRenders % 512 == 0) font.ClearSizeCache(0);
        return alpha;
    }

    private static float[] Shadow(float[] ink, int width, int density, bool small)
    {
        // A round expansion follows the bundled bag-shadow contour more closely
        // than a square maximum, especially around corners and diagonal strokes.
        // Body shadows keep a solid rim with a short falloff; ink and layout are
        // unchanged. These are measured approximations, not the original baker.
        int radius = Math.Max(1, (small ? 1 : 2) * density);
        var expanded = DiskMaxFilter(ink, width, radius);
        var shadow = Gaussian(expanded, width, density * .25f);
        if (!small)
            for (int i = 0; i < shadow.Length; i++)
                shadow[i] = Math.Clamp((shadow[i] - .05f) / .90f, 0, 1);
        return shadow;
    }
    private static float[] Gaussian(float[] source, int width, float sigma)
    {
        int radius = (int)Math.Ceiling(sigma * 3);
        var weights = new float[radius * 2 + 1]; float total = 0;
        for (int n = -radius; n <= radius; n++)
        { weights[n + radius] = MathF.Exp(-n * n / (2 * sigma * sigma)); total += weights[n + radius]; }
        for (int n = 0; n < weights.Length; n++) weights[n] /= total;
        var temporary = new float[source.Length]; var result = new float[source.Length];
        int lanes = System.Numerics.Vector<float>.Count;
        bool vectorized = System.Numerics.Vector.IsHardwareAccelerated;
        for (int axis = 0; axis < 2; axis++)
        {
            float[] input = axis == 0 ? source : temporary, output = axis == 0 ? temporary : result;
            int vectorEnd = axis == 0 ? width - radius : width;
            for (int y = 0; y < width; y++) for (int x = 0; x < width;)
            {
                if (vectorized && (axis != 0 || x >= radius) && x + lanes <= vectorEnd)
                {
                    var sum = System.Numerics.Vector<float>.Zero;
                    // Lanes are independent output pixels. Preserve each
                    // pixel's original n-order and separate multiply/add;
                    // do not use a fused multiply-add or a horizontal sum.
                    for (int n = -radius; n <= radius; n++)
                    {
                        int yy = y + (axis == 1 ? n : 0);
                        if (yy >= 0 && yy < width)
                        {
                            int at = yy * width + x + (axis == 0 ? n : 0);
                            var samples = new System.Numerics.Vector<float>(input, at);
                            var weight = new System.Numerics.Vector<float>(weights[n + radius]);
                            var product = System.Numerics.Vector.Multiply(samples, weight);
                            sum = System.Numerics.Vector.Add(sum, product);
                        }
                    }
                    sum.CopyTo(output, y * width + x);
                    x += lanes;
                    continue;
                }
                // Image boundaries and a partial vector tail retain the
                // exact scalar branch, including its zero-padding behavior.
                float value = 0;
                for (int n = -radius; n <= radius; n++)
                {
                    int xx = x + (axis == 0 ? n : 0), yy = y + (axis == 1 ? n : 0);
                    if (xx >= 0 && yy >= 0 && xx < width && yy < width)
                        value += input[yy * width + xx] * weights[n + radius];
                }
                output[y * width + x] = value;
                x++;
            }
        }
        return result;
    }
    private static float[] DiskMaxFilter(float[] source, int width, int radius)
    {
        // A disk is a union of horizontal spans. Compute each distinct span
        // with a monotonic queue, then combine its shifted rows using SIMD.
        // Reuse one scratch plane rather than retaining a plane per radius.
        var temporary = new float[source.Length]; var result = new float[source.Length];
        var positions = new int[width]; var values = new float[width];
        int previousSpan = -1, lanes = System.Numerics.Vector<float>.Count;
        bool vectorized = System.Numerics.Vector.IsHardwareAccelerated;
        for (int dy = radius; dy >= 0; dy--)
        {
            int span = (int)Math.Sqrt(radius * radius - dy * dy);
            if (span != previousSpan)
            {
                previousSpan = span;
                for (int line = 0; line < width; line++)
                {
                    int head = 0, tail = 0, next = 0;
                    for (int center = 0; center < width; center++)
                    {
                        int right = Math.Min(width - 1, center + span);
                        while (next <= right)
                        {
                            float sample = source[line * width + next];
                            while (tail > head && values[tail - 1] <= sample) tail--;
                            positions[tail] = next++; values[tail++] = sample;
                        }
                        while (positions[head] < center - span) head++;
                        temporary[line * width + center] = values[head];
                    }
                }
            }
            for (int sign = -1; sign <= 1; sign += 2)
            {
                if (dy == 0 && sign == 1) continue;
                int offset = sign * dy;
                int start = Math.Max(0, -offset) * width;
                int end = Math.Min(width, width - offset) * width;
                int at = start, delta = offset * width;
                if (vectorized)
                    for (; at + lanes <= end; at += lanes)
                        System.Numerics.Vector.Max(new System.Numerics.Vector<float>(result, at),
                            new System.Numerics.Vector<float>(temporary, at + delta)).CopyTo(result, at);
                for (; at < end; at++) result[at] = Math.Max(result[at], temporary[at + delta]);
            }
        }
        return result;
    }
}

public partial class Wa2Label
{
    // Also permits exact original-renderer reference panels without touching
    // preferences or changing the source/parser behind either panel.
    [Export] public bool PreferOriginalBitmap { get; set; }
    private readonly Dictionary<EnhancedVectorText.Key, ImageTexture> vectorTextures = new();
    private readonly HashSet<EnhancedVectorText.Key> vectorUsed = new();
    private float vectorScreenScale;
    private ulong vectorRequestedRevision = ulong.MaxValue;
    private int vectorRequestedFont, vectorRequestedDescriptor, vectorPublication;
    private int vectorCacheEpoch;
    private bool vectorPending;
    internal bool TryRetainedVectorTexture(EnhancedVectorText.Key key, out ImageTexture texture)
    {
        if (vectorCacheEpoch != EnhancedVectorText.CacheEpoch)
        { vectorCacheEpoch = EnhancedVectorText.CacheEpoch; vectorTextures.Clear(); vectorRequestedRevision = ulong.MaxValue; }
        return vectorTextures.TryGetValue(key, out texture);
    }
    internal void RetainVectorTexture(EnhancedVectorText.Key key, ImageTexture texture)
    { vectorTextures[key] = texture; vectorUsed.Add(key); }
    internal void VectorPending() => vectorPending = true;
    private void BeginVectorDraw() { vectorUsed.Clear(); vectorPending = false; }
    private void EndVectorDraw()
    {
        var retired = new List<EnhancedVectorText.Key>();
        foreach (var key in vectorTextures.Keys) if (!vectorUsed.Contains(key)) retired.Add(key);
        foreach (var key in retired) vectorTextures.Remove(key);
    }
    public override void _EnterTree()
    { EnhancedRuntime.Changed += QueueRedraw; EnhancedVectorText.TrackVisibleLabel(this); }
    public override void _ExitTree()
    { EnhancedRuntime.Changed -= QueueRedraw; EnhancedVectorText.UntrackVisibleLabel(this); vectorTextures.Clear(); }
    internal bool VectorPreparationDrawPending => vectorPending;
    internal void RefreshVectorPreparationDraw()
    {
        if (vectorPending || vectorPublication != EnhancedVectorText.PublicationVersion)
        { vectorPublication = EnhancedVectorText.PublicationVersion; QueueRedraw(); }
    }
    public override void _Process(double delta)
    {
        if (!EnhancedVectorText.Enabled) { vectorRequestedRevision = ulong.MaxValue; return; }
        if (!IsVisibleInTree()) return;
        if (vectorCacheEpoch != EnhancedVectorText.CacheEpoch)
        {
            vectorCacheEpoch = EnhancedVectorText.CacheEpoch; vectorTextures.Clear();
            vectorRequestedRevision = ulong.MaxValue; QueueRedraw();
        }
        Transform2D transform = EnhancedVectorText.LabelRasterTransform(this);
        float scale = MathF.Round(Math.Max(transform.X.Length(), transform.Y.Length()) * 64) / 64;
        if (scale != vectorScreenScale || vectorRequestedRevision != presentationRevision ||
            vectorRequestedFont != FontSize || vectorRequestedDescriptor != DescriptorFontSize)
        {
            vectorScreenScale = scale; vectorRequestedRevision = presentationRevision;
            vectorRequestedFont = FontSize; vectorRequestedDescriptor = DescriptorFontSize;
            // Whole source includes characters hidden by the reveal animation.
            // It does not advance or reparse the presentation state.
            EnhancedVectorText.PrewarmLabel(this);
            QueueRedraw();
        }
        if (vectorPublication != EnhancedVectorText.PublicationVersion)
        {
            vectorPublication = EnhancedVectorText.PublicationVersion;
            if (vectorPending) QueueRedraw();
        }
    }
}
