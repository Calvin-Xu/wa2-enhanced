// SPDX-License-Identifier: MIT
// Enhanced mining media, recorded from natural completed-dialogue draws. This
// never replays a scenario, loads a save, changes flags, or starts an audio bus.
using Godot;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using File = System.IO.File;

public partial class EnhancedMiningContext : Node
{
    public const int ScreenshotByteCap = 4 << 20;
    private const int EntryCap = 2048, MapByteCap = 128 << 10, CacheFileCap = 12288;
    private const long MemoryByteCap = 128L << 20;
    private static EnhancedMiningContext current;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    public sealed record VoiceClip(int Label, int Id, int Character, int Volume)
    {
        public string ResourceName => $"{Label:D4}_{Id:D4}_{Character:D2}.ogg";
        /// <summary>Original decoded Ogg member, without playback or bus changes.</summary>
        public byte[] ReadBytes()
        {
            if (Label < 0 || Label > 9999 || Id < 0 || Id > 9999 || Character < 0 || Character > 99)
                throw new InvalidDataException("mining_voice_identity");
            if (!Wa2Resource.FileDic.TryGetValue(ResourceName, out var member) || member.Size > 32 << 20)
                throw new InvalidDataException("mining_voice_unavailable");
            byte[] bytes = Wa2Resource.LoadFileBuffer(ResourceName);
            if (bytes == null || bytes.Length < 4 || bytes.Length > 32 << 20 ||
                bytes[0] != 'O' || bytes[1] != 'g' || bytes[2] != 'g' || bytes[3] != 'S')
                throw new InvalidDataException("mining_voice_format");
            return bytes;
        }
    }
    public sealed class Snapshot
    {
        public string Id { get; internal init; }
        public string Name { get; internal init; }
        public string Text { get; internal init; }
        public int Segment { get; internal init; }
        public string Script { get; internal init; }
        public uint Cursor { get; internal init; }
        public string RowFingerprint { get; internal init; }
        private string unavailableReason;
        public string ScreenshotUnavailableReason { get => ScreenshotAvailable ? null : unavailableReason ?? "retained_scene_cache_unavailable"; internal init => unavailableReason = value; }
        public string ScreenshotScope => ScreenshotAvailable ? "observed_completed_dialogue_frame" : "unavailable";
        public bool ScreenshotAvailable => png != null || pngPath != null && File.Exists(pngPath);
        private readonly byte[] png;
        private readonly string pngPath, pngHash;
        internal bool Retained => pngPath != null;
        private readonly VoiceClip[] voices;
        public IReadOnlyList<VoiceClip> Voices => Array.AsReadOnly(voices);
        public byte[] ScreenshotPng
        {
            get
            {
                if (png != null) return (byte[])png.Clone();
                if (pngPath == null) return null;
                byte[] bytes = ReadSmall(pngPath, ScreenshotByteCap);
                if (Hash(bytes) != pngHash || !ValidPng(bytes)) throw new InvalidDataException("mining_retained_scene_identity");
                return bytes;
            }
        }
        internal Snapshot(byte[] image, VoiceClip[] audio, string storedPath = null, string storedHash = null)
        { png = image; voices = (VoiceClip[])audio.Clone(); pngPath = storedPath; pngHash = storedHash; }
    }
    private sealed record EntryState(string Name, string Text, int Segment, byte[] NameBytes, byte[] TextBytes, VoiceClip[] Voices);
    private sealed record Manifest(int Version, string Id, string Component, string RowFingerprint,
        string Script, uint Cursor, int Message, string BinaryHash, string TextHash,
        string ScreenshotSha256, int ScreenshotBytes, EntryState Entry);
    private sealed record SlotMap(int Version, string Component, string SaveSha256, string[] Rows, string[] ContextIds);
    private sealed record Bound(string Fingerprint, Snapshot Value);
    private readonly ConditionalWeakTable<BacklogEntry, Bound> entries = new();
    private readonly HashSet<string> failed = new(StringComparer.Ordinal);
    private readonly Queue<(BacklogEntry Row, string Id, int Bytes)> memoryOnly = new();
    private readonly Queue<string> recentFrames = new();
    private long memoryBytes;
    private Wa2EngineMain engine;
    private string folder, component;
    private bool closing, pending;
    private const int WorkerJobCap = 2, SaveRequestCap = 8, StorageRequestCap = 16;
    private const long WorkerRawByteCap = 64L << 20;
    private const long WorkerPixelCap = 3840L * 2160;
    private readonly object workerGate = new();
    private readonly Queue<CaptureJob> jobs = new();
    private readonly ConcurrentQueue<CaptureResult> results = new();
    private readonly Queue<StorageJob> storageJobs = new();
    private readonly ConcurrentQueue<StorageResult> storageResults = new();
    private readonly CancellationTokenSource workerCancel = new();
    private readonly CancellationTokenSource storageReadCancel = new();
    private readonly Dictionary<BacklogEntry, CaptureTicket> inFlight = new();
    private readonly HashSet<CaptureTicket> tickets = new();
    private readonly Dictionary<string, SaveRequest> saveRequests = new(StringComparer.Ordinal);
    private readonly HashSet<RestoreRequest> restoreRequests = new(ReferenceEqualityComparer.Instance);
    private CaptureTicket pendingTicket;
    private RestoreRequest pendingRestore;
    private Task workerTask;
    private bool workerRunning, workerStopped;
    private int workerJobs, storageRequests, storageReads, historyEpoch;
    private long workerRawBytes, workerCacheByteLimit;

    private sealed class CaptureTicket
    {
        public readonly BacklogEntry Row;
        public readonly Manifest Draft;
        public readonly int Epoch;
        public readonly TaskCompletionSource<Snapshot> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Settled, Stored;
        public string UnavailableReason;
        public CaptureTicket(BacklogEntry row, Manifest draft, int epoch) { Row = row; Draft = draft; Epoch = epoch; }
    }
    private sealed record CaptureJob(CaptureTicket Ticket, Image Image, Rect2I Crop, long RawBytes, long CacheByteLimit);
    private sealed record CaptureResult(CaptureTicket Ticket, byte[] Png, string Failure, Manifest Manifest, bool Stored, bool CacheFailed);
    // Storage jobs own only frozen data. Publication callbacks are main-thread
    // work and must never be called from WorkLoop.
    private sealed record StorageJob(Func<object> Work, Action<object, string> Publish, bool Durable, long CacheByteLimit, RestoreRequest Restore);
    private sealed record StorageResult(StorageJob Job, object Value, string Failure);
    private sealed record SaveRequest(string Save, string[] Rows, string[] CompletedIds, CaptureTicket[] Dependencies,
        BacklogEntry[] Entries, RestoreRequest Restore)
    {
        public bool Queued;
    }
    private sealed record RestoreRequest(int Epoch, string Save, BacklogEntry[] Entries, string[] Rows)
    {
        public readonly TaskCompletionSource<bool> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public volatile bool PreserveForSave;
        public bool Queued, ReadSettled;
        public Bound[] Verified;
    }
    private static bool CaptureEnabled
    {
        get
        {
            // Matching mode must not initialize personal mining settings or
            // touch any mining cache directories as a side effect of a save.
            if (!EnhancedRuntime.Available || !EnhancedRuntime.Enabled) return false;
            EnhancedLookupSettings.Initialize();
            return EnhancedLookupSettings.Active && EnhancedLookupSettings.CaptureHistory;
        }
    }

    /// <summary>Install once per engine; safe to call from the Enhanced host every frame.</summary>
    public static void Observe(Wa2EngineMain owner)
    {
        if (!CaptureEnabled ||
            !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
            !ReferenceEquals(Wa2EngineMain.Engine, owner)) return;
        if (GodotObject.IsInstanceValid(current) && ReferenceEquals(current.engine, owner)) return;
        CloseForSession();
        var node = new EnhancedMiningContext { Name = "EnhancedMiningContext", engine = owner };
        current = node;
        owner.AddChild(node);
    }
    public static void CloseForSession(Wa2EngineMain owner = null)
    {
        if (GodotObject.IsInstanceValid(current) && (owner == null || ReferenceEquals(current.engine, owner)))
        { current.StopWorker(); current.QueueFree(); current = null; }
    }
    public override void _Ready()
    {
        ProcessPriority = 1100;
        component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (component is not ("base" or "special")) { closing = true; return; }
        folder = Path.Combine(EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir(), "enhanced", "mining-context-v1", component);
        RenderingServer.FramePostDraw += OnPostDraw;
    }
    public override void _ExitTree()
    {
        RenderingServer.FramePostDraw -= OnPostDraw;
        StopWorker();
        if (ReferenceEquals(current, this)) current = null;
    }
    private bool Owns() => !closing && CaptureEnabled && GodotObject.IsInstanceValid(engine) &&
        engine.IsInsideTree() && ReferenceEquals(Wa2EngineMain.Engine, engine);
    private bool Eligible()
    {
        if (!Owns() || EnhancedLookup.GameplayBlocked || engine.State != Wa2EngineMain.GameState.GAME || engine.CoreFault != null ||
            engine.Backlogs.Count == 0 || engine.Script == null || engine.HasSceneAnimation || engine.ScreenFade.Active ||
            engine.IsMoviePending || !GodotObject.IsInstanceValid(engine.AdvMain) || !engine.AdvMain.IsVisibleInTree() ||
            engine.AdvMain.Modulate.A < 0.999f || engine.AdvMain.SelectMessageContainer.Visible ||
            engine.UiMgr.UiQueue.Count == 0 || engine.UiMgr.UiQueue.Peek() != engine.AdvMain ||
            engine.AdvMain.State != Wa2AdvMain.AdvState.WAIT_CLICK) return false;
        var row = engine.Backlogs[^1];
        return row.Text == engine.AdvMain.TextLabel.Text && row.Name == engine.AdvMain.NameLabel.Text &&
            row.Text?.Length > 0;
    }
    public override void _Process(double delta)
    {
        if (!Owns()) { StopWorker(); QueueFree(); return; }
        DrainResults();
        PublishSaveRequests();
        StartRestoreRequests();
        PreparePending();
    }
    private void PreparePending()
    {
        if (pending || !Eligible()) return;
        var row = engine.Backlogs[^1];
        EntryState state;
        try { state = Copy(row); }
        catch (InvalidDataException) { return; }
        string fingerprint = Fingerprint(state);
        if ((entries.TryGetValue(row, out var old) && old.Fingerprint == fingerprint && old.Value.ScreenshotAvailable) ||
            failed.Contains(fingerprint)) return;
        if (inFlight.TryGetValue(row, out var existing) && existing.Draft.RowFingerprint == fingerprint) return;
        // Saturation is retryable while this exact entry is still naturally
        // displayed. Never replace a missed historical frame with a later one.
        lock (workerGate) if (workerStopped || workerJobs >= WorkerJobCap) return;
        var draft = new Manifest(1, Guid.NewGuid().ToString("N"), component, fingerprint,
            engine.Script.ScriptName, engine.Script.ScriptPos, engine.CurMessageIdx,
            engine.Script.BnrSha256, engine.Script.TextSha256, null, 0, state);
        pendingTicket = new CaptureTicket(row, draft, historyEpoch);
        inFlight[row] = pendingTicket; tickets.Add(pendingTicket); pending = true;
    }
    private void OnPostDraw()
    {
        if (!pending) return;
        var ticket = pendingTicket; pending = false; pendingTicket = null;
        Image image = null;
        try
        {
            // Physics/update may have advanced since scheduling. Capture only
            // if the same exact boundary is still the naturally displayed one.
            if (ticket == null || ticket.Epoch != historyEpoch || !Eligible() ||
                !ReferenceEquals(engine.Backlogs[^1], ticket.Row) ||
                Fingerprint(Copy(ticket.Row)) != ticket.Draft.RowFingerprint ||
                engine.Script.ScriptName != ticket.Draft.Script ||
                engine.Script.ScriptPos != ticket.Draft.Cursor || engine.CurMessageIdx != ticket.Draft.Message)
            { FinishUnavailable(ticket, "completed_scene_boundary_changed"); return; }
            lock (workerGate)
                if (workerStopped || workerJobs >= WorkerJobCap)
                { FinishUnavailable(ticket, "history_scene_capture_busy"); return; }
            image = CaptureViewport(engine);
            Rect2I crop = CaptureCrop(engine, image);
            if (!QueueCapture(ticket, image, crop))
            { FinishUnavailable(ticket, "history_scene_capture_busy"); return; }
            image = null; // The worker alone now owns and disposes this CPU Image.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        { if (ticket != null) failed.Add(ticket.Draft.RowFingerprint); FinishUnavailable(ticket, "mining_context_frame_unavailable"); Warn("mining_context_frame_unavailable"); }
        finally { image?.Dispose(); }
    }
    private static Image CaptureViewport(Wa2EngineMain owner)
    {
        // The scene SubViewport intentionally excludes dialogue/UI. The
        // engine's containing viewport is the complete rendered game+text.
        Viewport viewport = owner.GetViewport();
        // ViewportTexture dimensions can include Godot's logical stretch
        // multiplier; use physical owner size, then authenticate the readback.
        Vector2I extent = viewport is Window window ? window.Size :
            viewport is SubViewport sub ? sub.Size : Vector2I.Zero;
        if (extent.X <= 0 || extent.Y <= 0 || (long)extent.X * extent.Y > WorkerPixelCap)
            throw new InvalidDataException("mining_frame_worker_extent");
        Texture2D texture = viewport.GetTexture();
        Image whole = texture.GetImage();
        if (whole == null || whole.IsEmpty() || whole.GetWidth() > 8192 || whole.GetHeight() > 8192 ||
            (long)whole.GetWidth() * whole.GetHeight() > WorkerPixelCap || whole.HasMipmaps() ||
            whole.GetFormat() is not (Image.Format.Rgb8 or Image.Format.Rgba8))
        { whole?.Dispose(); throw new InvalidDataException("mining_frame_extent"); }
        return whole;
    }
    private static Rect2I CaptureCrop(Wa2EngineMain owner, Image whole)
    {
        Viewport viewport = owner.GetViewport();
        Rect2 canvas = viewport.GetVisibleRect();
        Rect2 bounds = owner.GetGlobalRect();
        if (canvas.Size.X <= 0 || canvas.Size.Y <= 0) throw new InvalidDataException("mining_game_viewport_geometry");
        float sx = whole.GetWidth() / canvas.Size.X, sy = whole.GetHeight() / canvas.Size.Y;
        int x = (int)MathF.Round((bounds.Position.X - canvas.Position.X) * sx);
        int y = (int)MathF.Round((bounds.Position.Y - canvas.Position.Y) * sy);
        int width = (int)MathF.Round(bounds.Size.X * sx), height = (int)MathF.Round(bounds.Size.Y * sy);
        if (width <= 0 || height <= 0 || x < 0 || y < 0 || x + width > whole.GetWidth() || y + height > whole.GetHeight() ||
            Math.Abs(width / (double)height - 16.0 / 9.0) > 0.02)
            throw new InvalidDataException("mining_game_viewport_geometry");
        if ((long)width * height > WorkerPixelCap) throw new InvalidDataException("mining_crop_worker_extent");
        return new Rect2I(x, y, width, height);
    }
    private bool QueueCapture(CaptureTicket ticket, Image image, Rect2I crop)
    {
        long bytes = image.GetDataSize();
        lock (workerGate)
        {
            if (workerStopped || closing || bytes <= 0 || bytes > WorkerRawByteCap ||
                workerJobs >= WorkerJobCap || workerRawBytes > WorkerRawByteCap - bytes) return false;
            jobs.Enqueue(new CaptureJob(ticket, image, crop, bytes, CacheByteLimit()));
            workerJobs++; workerRawBytes += bytes;
            StartWorkerLocked();
            return true;
        }
    }
    private static long CacheByteLimit() => Math.Clamp(EnhancedLookupSettings.SceneCacheMiB, 32, 2048) * (1024L * 1024);
    private void StartWorkerLocked()
    {
        if (workerRunning) return;
        workerRunning = true; workerTask = Task.Run(WorkLoop);
    }
    private bool QueueStorage(Func<object> work, Action<object, string> publish, bool durable, bool retiring = false, RestoreRequest restore = null)
    {
        long limit = CacheByteLimit(); // Capture settings only on the main thread.
        lock (workerGate)
        {
            // Reserve half the slots for the eight accepted save maps. Pins
            // and restores cannot starve a durable save or grow without bound.
            if (workerStopped && !retiring || closing && !retiring ||
                storageRequests >= StorageRequestCap || !durable && storageReads >= StorageRequestCap - SaveRequestCap)
                return false;
            storageJobs.Enqueue(new StorageJob(work, publish, durable, limit, restore));
            storageRequests++; if (!durable) storageReads++;
            StartWorkerLocked(); return true;
        }
    }
    private void WorkLoop()
    {
        while (true)
        {
            CaptureJob job = null; StorageJob storage = null;
            lock (workerGate)
            {
                if (jobs.Count > 0) job = jobs.Dequeue();
                else if (storageJobs.Count > 0) storage = storageJobs.Dequeue();
                else { workerRunning = false; return; }
            }
            if (storage != null)
            {
                object value = null; string error = null;
                try
                {
                    if (!storage.Durable && storage.Restore?.PreserveForSave != true)
                        storageReadCancel.Token.ThrowIfCancellationRequested();
                    workerCacheByteLimit = storage.CacheByteLimit;
                    value = storage.Work();
                }
                catch (OperationCanceledException) { error = "entry_no_longer_in_session"; }
                catch (Exception) { error = "mining_context_cache_unavailable"; }
                storageResults.Enqueue(new StorageResult(storage, value, error));
                continue;
            }
            byte[] png = null; string failure = null;
            Manifest manifest = null; bool stored = false, cacheFailed = false;
            try
            {
                png = ProcessCapturedImage(job.Image, job.Crop, workerCancel.Token);
                manifest = job.Ticket.Draft with { ScreenshotSha256 = Hash(png), ScreenshotBytes = png.Length };
                workerCacheByteLimit = job.CacheByteLimit;
                recentFrames.Enqueue(manifest.Id);
                while (recentFrames.Count > 16) recentFrames.Dequeue();
                try { stored = Persist(manifest, png); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
                { cacheFailed = true; }
            }
            catch (OperationCanceledException) { failure = "history_scene_capture_cancelled"; }
            catch (Exception) { failure = "mining_context_frame_unavailable"; }
            results.Enqueue(new CaptureResult(job.Ticket, png, failure, manifest, stored, cacheFailed));
            // Keep the job reservation until publication: at most two encoded
            // results can be retained even if the main thread is temporarily busy.
            lock (workerGate) workerRawBytes -= job.RawBytes;
        }
    }
    private static byte[] ProcessCapturedImage(Image owned, Rect2I crop, CancellationToken cancellation)
    {
        // Only detached CPU Images are admitted. No scene, texture, viewport,
        // engine, settings or filesystem object is accessed on this worker.
        Image image = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (owned == null || owned.IsEmpty() || owned.HasMipmaps() ||
                owned.GetFormat() is not (Image.Format.Rgb8 or Image.Format.Rgba8) ||
                (long)owned.GetWidth() * owned.GetHeight() > WorkerPixelCap ||
                crop.Position.X < 0 || crop.Position.Y < 0 || crop.Size.X <= 0 || crop.Size.Y <= 0 ||
                (long)crop.Size.X * crop.Size.Y > WorkerPixelCap ||
                crop.Position.X > owned.GetWidth() || crop.Position.Y > owned.GetHeight() ||
                crop.Size.X > owned.GetWidth() - crop.Position.X || crop.Size.Y > owned.GetHeight() - crop.Position.Y ||
                Math.Abs(crop.Size.X / (double)crop.Size.Y - 16.0 / 9.0) > 0.02)
                throw new InvalidDataException("mining_worker_image_extent");
            if (crop.Position == Vector2I.Zero && crop.Size == owned.GetSize()) image = owned;
            else image = owned.GetRegion(crop);
            if (!ReferenceEquals(image, owned)) owned.Dispose();
            owned = null;
            cancellation.ThrowIfCancellationRequested();
            if (image.GetWidth() != 1280 || image.GetHeight() != 720)
                image.Resize(1280, 720, Image.Interpolation.Lanczos);
            cancellation.ThrowIfCancellationRequested();
            byte[] png = EnhancedMiningPng.Encode(image);
            cancellation.ThrowIfCancellationRequested();
            if (png == null || png.Length <= 0 || png.Length > ScreenshotByteCap || !ValidPng(png))
                throw new InvalidDataException("mining_png_worker_output");
            return png;
        }
        finally { image?.Dispose(); owned?.Dispose(); }
    }
    private void DrainResults()
    {
        // At most one immutable binding publication per frame. All cache I/O
        // and PNG hashing have already completed on the serial worker.
        if (results.TryDequeue(out var result))
        {
            lock (workerGate) workerJobs--;
            var ticket = result.Ticket;
            if (ticket.Settled) return;
            if (closing || !Owns() || result.Png == null || result.Manifest == null || result.Failure != null)
            {
                if (result.Failure == "mining_context_frame_unavailable") failed.Add(ticket.Draft.RowFingerprint);
                FinishUnavailable(ticket, result.Failure ?? "entry_no_longer_in_session");
                return;
            }
            try { PublishCapture(result); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or ArgumentException)
            { FinishUnavailable(ticket, "mining_context_frame_unavailable"); Warn("mining_context_frame_unavailable"); }
        }
        else if (storageResults.TryDequeue(out var storage)) PublishStorageResult(storage);
    }
    private void PublishStorageResult(StorageResult result)
    {
        lock (workerGate) { storageRequests--; if (!result.Job.Durable) storageReads--; }
        result.Job.Publish(result.Value, result.Failure);
    }
    private void PublishCapture(CaptureResult result)
    {
        var ticket = result.Ticket; var manifest = result.Manifest;
        byte[] png = result.Png; bool stored = result.Stored;
        if (result.CacheFailed) Warn("mining_context_cache_unavailable");
        Snapshot snapshot = MakeSnapshot(manifest, stored ? null : png,
            stored ? Path.Combine(folder, manifest.Id + ".png") : null);
        bool live = false;
        if (ticket.Epoch == historyEpoch && engine.Backlogs.Contains(ticket.Row))
            try { live = RowFingerprint(ticket.Row) == ticket.Draft.RowFingerprint; }
            catch (InvalidDataException) { }
        if (live)
        {
            entries.Remove(ticket.Row); entries.Add(ticket.Row, new Bound(ticket.Draft.RowFingerprint, snapshot));
            if (!stored)
            {
                memoryOnly.Enqueue((ticket.Row, manifest.Id, png.Length)); memoryBytes += png.Length;
                while (memoryBytes > MemoryByteCap && memoryOnly.Count > 0)
                {
                    var old = memoryOnly.Dequeue(); memoryBytes -= old.Bytes;
                    if (entries.TryGetValue(old.Row, out var prior) && prior.Value.Id == old.Id) entries.Remove(old.Row);
                }
            }
        }
        // Even if a subsequent Load replaced the live history, a frozen prior
        // save map may still depend on this exact completed frame's stored ID.
        ticket.Stored = stored; ticket.Settled = true;
        RetireTicket(ticket); ticket.Completion.TrySetResult(snapshot);
    }
    private void RetireTicket(CaptureTicket ticket)
    {
        tickets.Remove(ticket);
        if (inFlight.TryGetValue(ticket.Row, out var active) && ReferenceEquals(active, ticket))
            inFlight.Remove(ticket.Row);
    }
    private void FinishUnavailable(CaptureTicket ticket, string reason)
    {
        if (ticket == null || ticket.Settled) return;
        ticket.Settled = true; ticket.UnavailableReason = reason;
        RetireTicket(ticket); ticket.Completion.TrySetResult(null);
    }
    private void StopWorker()
    {
        if (workerStopped) return;
        closing = true;
        storageReadCancel.Cancel();
        // Freeze the accepted save dependencies before retiring this session.
        // No slot pathname or later mutable history is read while flushing.
        var saved = new HashSet<CaptureTicket>(saveRequests.Values
            .SelectMany(request => request.Dependencies).Where(ticket => ticket != null));
        Task active;
        lock (workerGate)
        {
            workerStopped = true; active = workerTask;
            // An admitted saved frame is already detached from the scene.
            // Finish the bounded CPU queue when a save needs it; otherwise
            // cancel optional work. Neither path waits for another live draw.
            if (!saved.Any(ticket => !ticket.Settled)) workerCancel.Cancel();
        }
        pendingRestore?.Completion.TrySetResult(false); pendingRestore = null;
        // Only teardown joins. A saved Load -> Save chain can depend on an
        // earlier map's restore; complete its bounded frozen dependency graph
        // without a live draw, mutable row lookup, or native slot reread.
        for (int round = 0; round < StorageRequestCap + SaveRequestCap + WorkerJobCap + 1; round++)
        {
            active?.GetAwaiter().GetResult();
            while (results.TryDequeue(out var result))
            {
                lock (workerGate) workerJobs--;
                var ticket = result.Ticket;
                if (ticket.Settled) continue;
                if (saved.Contains(ticket) && result.Failure == null) ticket.Stored = result.Stored;
                FinishUnavailable(ticket, "entry_no_longer_in_session");
            }
            while (storageResults.TryDequeue(out var result)) PublishStorageResult(result);
            // A scheduled ticket with no completed natural draw cannot become
            // a screenshot at quit. Its map retains an explicit null entry.
            foreach (var ticket in tickets.ToArray()) FinishUnavailable(ticket, "entry_no_longer_in_session");
            for (int i = 0; i < SaveRequestCap; i++) PublishClosingSaveRequest();
            for (int i = 0; i < SaveRequestCap; i++) StartRestoreRequests();
            lock (workerGate)
            {
                active = workerTask;
                if (!workerRunning && storageRequests == 0 && saveRequests.Count == 0) break;
            }
        }
        lock (workerGate) active = workerTask;
        active?.GetAwaiter().GetResult();
        while (storageResults.TryDequeue(out var result)) PublishStorageResult(result);
        foreach (var restore in restoreRequests.ToArray()) CompleteRestore(restore, false);
        if (saveRequests.Count > 0) Warn("mining_save_map_not_recorded");
        pending = false; pendingTicket = null; saveRequests.Clear();
        workerCancel.Cancel(); workerCancel.Dispose(); storageReadCancel.Dispose();
    }
    private static EntryState Copy(BacklogEntry row)
    {
        if (row == null || row.Text == null || row.Text.Length > 65536 || (row.Name?.Length ?? 0) > 4096 ||
            row.Segment < 0 || row.Segment > 65536 || (row.VoiceInfos?.Count ?? 0) > 64)
            throw new InvalidDataException("mining_row_shape");
        return new(row.Name ?? "", row.Text, row.Segment, row.NameSource?.CopyBytes(), row.TextSource?.CopyBytes(),
            (row.VoiceInfos ?? new()).Where(v => v != null).Select(v => new VoiceClip(v.Label, v.Id, v.Chr, v.Volume)).ToArray());
    }
    private static string Fingerprint(EntryState row)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(row, Json);
        return Hash(bytes);
    }
    public static string RowFingerprint(BacklogEntry row) => Fingerprint(Copy(row));
    private static Snapshot MakeSnapshot(Manifest m, byte[] png, string storedPath = null) => new(png, m.Entry.Voices, storedPath, m.ScreenshotSha256)
    { Id = m.Id, Name = m.Entry.Name, Text = m.Entry.Text, Segment = m.Entry.Segment, Script = m.Script,
        Cursor = m.Cursor, RowFingerprint = m.RowFingerprint };
    private static Snapshot Pin(Snapshot source)
    {
        if (source == null || !source.ScreenshotAvailable) return null;
        // A popup owns authenticated bytes, not a lazy file pathname that the
        // disposable rolling cache may evict after the game advances.
        return new Snapshot(source.ScreenshotPng, source.Voices.ToArray())
        { Id = source.Id, Name = source.Name, Text = source.Text, Segment = source.Segment,
            Script = source.Script, Cursor = source.Cursor, RowFingerprint = source.RowFingerprint };
    }
    private Task<Snapshot> PinForUse(Snapshot source)
    {
        var completion = new TaskCompletionSource<Snapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!QueueStorage(() =>
        {
            Snapshot pinned = Pin(source);
            // Access recency is product-cache metadata only. Media bytes and
            // their manifest hash stay unchanged; failure to promote is safe.
            if (source?.Id != null && IsId(source.Id)) try
            {
                string path = Path.Combine(folder, source.Id + ".png");
                var file = new FileInfo(path);
                if (file.Exists && file.LinkTarget == null) File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
            return pinned;
        }, (value, failure) => completion.TrySetResult(!closing && failure == null ? value as Snapshot : null), false))
            completion.TrySetResult(null);
        return completion.Task;
    }
    private async Task<Snapshot> PinCurrent(Wa2EngineMain owner, BacklogEntry row, string fingerprint, int epoch, Snapshot source)
    {
        Snapshot pinned = await PinForUse(source);
        if (GodotObject.IsInstanceValid(this) && Owns() && epoch == historyEpoch &&
            owner.Backlogs.Contains(row) && RowFingerprint(row) == fingerprint && pinned?.ScreenshotAvailable == true)
            return pinned;
        return Unavailable(row, "no_retained_completed_scene_for_entry");
    }
    private static Snapshot Unavailable(BacklogEntry row, string reason)
    {
        var state = Copy(row);
        return new(null, state.Voices) { Name = state.Name, Text = state.Text, Segment = state.Segment,
            RowFingerprint = Fingerprint(state), ScreenshotUnavailableReason = reason };
    }
    /// <summary>Immutable lookup context. Hold this result for the lifetime of
    /// the popup: an inline append can mutate the original backlog row later.</summary>
    public static async Task<Snapshot> CaptureForEntryAsync(Wa2EngineMain owner, BacklogEntry row)
    {
        if (!CaptureEnabled)
            return row == null ? null : Unavailable(row, "history_scene_capture_disabled");
        Observe(owner);
        if (!GodotObject.IsInstanceValid(current) || !ReferenceEquals(current.engine, owner) ||
            row == null || !owner.Backlogs.Contains(row))
            return row == null ? null : Unavailable(row, "entry_no_longer_in_session");
        string fingerprint = RowFingerprint(row);
        if (current.entries.TryGetValue(row, out var bound) && bound.Fingerprint == fingerprint && bound.Value.ScreenshotAvailable)
            return await current.PinCurrent(owner, row, fingerprint, current.historyEpoch, bound.Value);
        var host = current;
        var restore = host.pendingRestore;
        int restoreIndex = restore == null ? -1 : Array.IndexOf(restore.Entries, row);
        if (restoreIndex >= 0 && restore.Epoch == host.historyEpoch && restore.Rows[restoreIndex] == fingerprint)
        {
            await restore.Completion.Task;
            if (GodotObject.IsInstanceValid(host) && host.Owns() && restore.Epoch == host.historyEpoch &&
                owner.Backlogs.Contains(row) && RowFingerprint(row) == fingerprint &&
                host.entries.TryGetValue(row, out bound) && bound.Fingerprint == fingerprint && bound.Value.ScreenshotAvailable)
                return await host.PinCurrent(owner, row, fingerprint, restore.Epoch, bound.Value);
            return Unavailable(row, "no_retained_completed_scene_for_entry");
        }
        if (!host.inFlight.TryGetValue(row, out var ticket) || ticket.Draft.RowFingerprint != fingerprint)
        {
            if (host.Eligible() && ReferenceEquals(owner.Backlogs[^1], row)) host.PreparePending();
            if (!host.inFlight.TryGetValue(row, out ticket) || ticket.Draft.RowFingerprint != fingerprint)
                return Unavailable(row, "no_retained_completed_scene_for_entry");
        }
        // Await this immutable frame ticket, not an arbitrary next draw. The
        // shared history capture is independent of any single popup's lifetime.
        Snapshot snapshot = await ticket.Completion.Task;
        if (GodotObject.IsInstanceValid(host) && host.Owns() && ticket.Epoch == host.historyEpoch &&
            owner.Backlogs.Contains(row) && RowFingerprint(row) == fingerprint && snapshot != null)
            return await host.PinCurrent(owner, row, fingerprint, ticket.Epoch, snapshot);
        if (snapshot == null && ticket.UnavailableReason != null) return Unavailable(row, ticket.UnavailableReason);
        return Unavailable(row, "no_retained_completed_scene_for_entry");
    }
    private static bool IsId(string value) => value != null && value.Length == 32 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static void Warn(string code) { if (EnhancedRuntime.QaDiagnostics) GD.Print(code); }
    private void EnsureFolder()
    {
        if (!Path.IsPathFullyQualified(folder)) throw new IOException("mining_cache_path");
        string currentPath = Path.GetPathRoot(folder);
        foreach (string piece in folder[currentPath.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            currentPath = Path.Combine(currentPath, piece);
            if (new DirectoryInfo(currentPath).LinkTarget != null) throw new IOException("mining_cache_link");
        }
        Directory.CreateDirectory(folder);
    }
    private bool Persist(Manifest manifest, byte[] png)
    {
        EnsureFolder();
        byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(manifest, Json);
        if (metadata.Length > MapByteCap) return false;
        if (!MakeRoom(png.Length + metadata.Length, 1)) return false;
        string imagePath = Path.Combine(folder, manifest.Id + ".png");
        WriteNew(imagePath, png);
        try { WriteNew(Path.Combine(folder, manifest.Id + ".json"), metadata); }
        catch
        {
            // Roll back only this admission's newly-created, still-identical
            // PNG. Never promote an old unknown file to a deletion candidate.
            try
            {
                if (Hash(ReadSmall(imagePath, ScreenshotByteCap)) == manifest.ScreenshotSha256) File.Delete(imagePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        return true;
    }
    internal sealed record CacheItem(string Key, long Bytes, long AccessTicks, bool Frame, bool Protected);
    internal static string[] PlanEvictions(CacheItem[] items, long bytes, int frames,
        long incomingBytes, int incomingFrames, long byteLimit, int frameLimit)
    {
        if (items == null || bytes < 0 || frames < 0 || incomingBytes < 0 || incomingFrames < 0 ||
            byteLimit <= 0 || frameLimit <= 0 || items.Any(i => i == null || i.Bytes < 0 || i.Key == null) ||
            items.Select(i => i.Key).Distinct(StringComparer.Ordinal).Count() != items.Length ||
            incomingBytes > long.MaxValue - bytes || incomingFrames > int.MaxValue - frames)
            throw new InvalidDataException("mining_cache_policy_shape");
        var available = items.Where(i => !i.Protected).OrderBy(i => i.AccessTicks)
            .ThenBy(i => i.Key, StringComparer.Ordinal).ToList();
        var selected = new List<string>();
        while (bytes + incomingBytes > byteLimit || frames + incomingFrames > frameLimit)
        {
            bool frameRequired = frames + incomingFrames > frameLimit;
            int index = available.FindIndex(i => !frameRequired || i.Frame);
            if (index < 0) return null;
            CacheItem next = available[index]; available.RemoveAt(index); selected.Add(next.Key);
            bytes = Math.Max(0, bytes - next.Bytes); if (next.Frame) frames--;
        }
        return selected.ToArray();
    }
    private sealed record CachedFrame(Manifest Manifest, string MetadataSha256, long Bytes, long AccessTicks);
    private sealed record CachedMap(SlotMap Map, string Filename, string MetadataSha256, long Bytes, long AccessTicks);
    private static bool IsHash(string value) => value != null && value.Length == 64 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private bool OwnedFrame(FileInfo file, out CachedFrame frame)
    {
        frame = null; string id = Path.GetFileNameWithoutExtension(file.Name);
        if (file.Extension != ".json" || !IsId(id)) return false;
        try
        {
            byte[] bytes = ReadSmall(file.FullName, MapByteCap);
            var m = JsonSerializer.Deserialize<Manifest>(bytes, Json);
            var png = new FileInfo(Path.Combine(folder, id + ".png"));
            if (m == null || m.Version != 1 || m.Id != id || m.Component != component ||
                !IsHash(m.ScreenshotSha256) || !IsHash(m.RowFingerprint) || m.Entry == null ||
                m.Entry.Voices == null || m.Entry.Voices.Length > 64 || m.Entry.Name == null ||
                m.Entry.Name.Length > 4096 || m.Entry.Text == null || m.Entry.Text.Length > 65536 ||
                m.Entry.Segment < 0 || m.Entry.Segment > 65536 || Fingerprint(m.Entry) != m.RowFingerprint ||
                !png.Exists || png.LinkTarget != null || png.Length <= 0 || png.Length > ScreenshotByteCap ||
                png.Length != m.ScreenshotBytes) return false;
            frame = new(m, Hash(bytes), bytes.Length + png.Length, png.LastWriteTimeUtc.Ticks);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
        { return false; } // Unknown/corrupt files are never cleanup candidates.
    }
    private bool OwnedMap(FileInfo file, out CachedMap map)
    {
        map = null;
        if (file.Name.Length != 73 || !file.Name.StartsWith("save-", StringComparison.Ordinal) ||
            !file.Name.EndsWith(".map", StringComparison.Ordinal) || !IsHash(file.Name.Substring(5, 64))) return false;
        try
        {
            byte[] bytes = ReadSmall(file.FullName, MapByteCap);
            var value = JsonSerializer.Deserialize<SlotMap>(bytes, Json);
            if (value == null || value.Version != 1 || value.Component != component ||
                value.SaveSha256 != file.Name.Substring(5, 64) || value.Rows == null || value.Rows.Length > 256 ||
                value.ContextIds == null || value.ContextIds.Length != value.Rows.Length ||
                value.Rows.Any(row => !IsHash(row)) || value.ContextIds.Any(id => id != null && !IsId(id))) return false;
            map = new(value, file.Name, Hash(bytes), bytes.Length, file.LastWriteTimeUtc.Ticks); return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
        { return false; }
    }
    private bool MakeRoom(long incomingBytes, int incomingFrames)
    {
        // This directory is explicitly disposable PRODUCT working data, not
        // research evidence or a native save. Never recurse or delete unknown
        // files; every deletion requires our exact bounded manifest and pair.
        var files = new DirectoryInfo(folder).EnumerateFiles().Take(CacheFileCap + 1).ToArray();
        if (files.Length > CacheFileCap || files.Any(file => file.LinkTarget != null))
            throw new IOException("mining_cache_extent_or_link");
        long bytes = files.Sum(file => file.Length);
        var frames = new Dictionary<string, CachedFrame>(StringComparer.Ordinal);
        var maps = new Dictionary<string, CachedMap>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (OwnedFrame(file, out var frame)) frames.Add(frame.Manifest.Id, frame);
            else if (OwnedMap(file, out var map)) maps.Add(map.Filename, map);
        }
        int cleaned = 0;
        foreach (var map in maps.Values.ToArray())
        {
            if (cleaned >= 64) break;
            if (map.Map.ContextIds.Any(id => id != null && File.Exists(Path.Combine(folder, id + ".json")) &&
                File.Exists(Path.Combine(folder, id + ".png")))) continue;
            DeleteMap(map); bytes -= map.Bytes; maps.Remove(map.Filename); cleaned++;
        }
        var protectedIds = new HashSet<string>(recentFrames, StringComparer.Ordinal);
        var protectedMaps = new HashSet<string>(maps.Values.OrderByDescending(m => m.AccessTicks)
            .ThenBy(m => m.Filename, StringComparer.Ordinal).Take(16).Select(m => m.Filename), StringComparer.Ordinal);
        var items = frames.Values.Select(f => new CacheItem("frame:" + f.Manifest.Id, f.Bytes, f.AccessTicks,
                true, protectedIds.Contains(f.Manifest.Id)))
            .Concat(maps.Values.Select(m => new CacheItem("map:" + m.Filename, m.Bytes, m.AccessTicks,
                false, protectedMaps.Contains(m.Filename)))).ToArray();
        long limit = workerCacheByteLimit;
        if (limit < 32L << 20 || limit > 2048L << 20) throw new IOException("mining_cache_policy_extent");
        string[] plan = PlanEvictions(items, bytes, frames.Count, incomingBytes, incomingFrames, limit, EntryCap);
        if (plan == null) return false; // Recent protected frames use bounded memory fallback.
        int count = frames.Count;
        foreach (string key in plan.Take(64 - cleaned)) // Include expired maps in the single-admission cleanup budget.
        {
            if (key.StartsWith("frame:", StringComparison.Ordinal))
            { var frame = frames[key[6..]]; DeleteFrame(frame); bytes -= frame.Bytes; count--; }
            else { var map = maps[key[4..]]; DeleteMap(map); bytes -= map.Bytes; }
        }
        return bytes + incomingBytes <= limit && count + incomingFrames <= EntryCap;
    }
    private void DeleteFrame(CachedFrame frame)
    {
        string metadata = Path.Combine(folder, frame.Manifest.Id + ".json");
        string image = Path.Combine(folder, frame.Manifest.Id + ".png");
        byte[] png = ReadSmall(image, ScreenshotByteCap);
        if (Hash(ReadSmall(metadata, MapByteCap)) != frame.MetadataSha256 ||
            Hash(png) != frame.Manifest.ScreenshotSha256 || !ValidPng(png))
            throw new IOException("mining_cache_pair_changed");
        File.Delete(image); File.Delete(metadata);
    }
    private void DeleteMap(CachedMap map)
    {
        string path = Path.Combine(folder, map.Filename);
        if (Hash(ReadSmall(path, MapByteCap)) != map.MetadataSha256) throw new IOException("mining_cache_map_changed");
        File.Delete(path);
    }
    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None);
        // Disposable Enhanced cache: Dispose flushes the managed buffer.
        // Native save durability is independent; every cache reuse authenticates bytes.
        output.Write(bytes);
    }
    private static string SaveHash(string savePath)
    {
        var file = new FileInfo(ProjectSettings.GlobalizePath(savePath));
        if (!file.Exists || file.LinkTarget != null || file.Length <= 0 || file.Length > 8 << 20)
            throw new IOException("mining_save_map_source");
        using var stream = new FileStream(file.FullName, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
    /// <summary>Optional post-save hook. Writes a separate Enhanced-only map;
    /// never edits the numbered/quick slot bytes or original profile formats.</summary>
    public static void RecordSave(Wa2EngineMain owner, string savePath)
    {
        if (!CaptureEnabled || !GodotObject.IsInstanceValid(current) ||
            !current.Owns() || !ReferenceEquals(current.engine, owner)) return;
        try
        {
            var host = current; string save = SaveHash(savePath);
            if (owner.Backlogs.Count > 256 || host.saveRequests.Count >= SaveRequestCap)
                throw new IOException("mining_save_map_pending_extent");
            var exactEntries = owner.Backlogs.ToArray();
            var states = exactEntries.Select(Copy).ToArray();
            string[] rows = states.Select(Fingerprint).ToArray();
            if (host.saveRequests.TryGetValue(save, out var prior))
            {
                if (!prior.Rows.SequenceEqual(rows)) throw new IOException("mining_save_map_pending_binding");
                return;
            }
            var ids = new string[rows.Length];
            var dependencies = new CaptureTicket[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                var row = exactEntries[i];
                if (host.entries.TryGetValue(row, out var value) && value.Fingerprint == rows[i] &&
                    value.Value.Id != null && value.Value.Retained)
                    ids[i] = value.Value.Id;
                else if (host.inFlight.TryGetValue(row, out var ticket) && ticket.Draft.RowFingerprint == rows[i])
                    dependencies[i] = ticket;
            }
            // These values belong to the bytes that were just committed. Never
            // inspect a later slot pathname or later history to complete a map.
            var restore = host.pendingRestore;
            if (restore != null && restore.Epoch == host.historyEpoch && !restore.ReadSettled)
                restore.PreserveForSave = true;
            else restore = null;
            host.saveRequests.Add(save, new SaveRequest(save, rows, ids, dependencies, exactEntries, restore));
            host.PublishSaveRequests();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { Warn("mining_save_map_not_recorded"); }
    }
    private void PublishSaveRequests()
    {
        if (!Owns()) return;
        PublishSaveRequest(false);
    }
    private void PublishClosingSaveRequest() => PublishSaveRequest(true);
    private void PublishSaveRequest(bool retiring)
    {
        foreach (var request in saveRequests.Values.ToArray())
        {
            if (request.Queued || request.Restore is { ReadSettled: false } ||
                request.Dependencies.Any(ticket => ticket != null && !ticket.Settled)) continue;
            string[] ids = (string[])request.CompletedIds.Clone();
            for (int i = 0; i < ids.Length; i++)
            {
                if (request.Dependencies[i] is { Stored: true } ticket) ids[i] = ticket.Draft.Id;
                if (ids[i] != null || request.Restore?.Verified == null) continue;
                int index = Array.IndexOf(request.Restore.Entries, request.Entries[i]);
                if (index >= 0 && request.Restore.Rows[index] == request.Rows[i] &&
                    request.Restore.Verified[index] is { } restored) ids[i] = restored.Value.Id;
            }
            var map = new SlotMap(1, component, request.Save, request.Rows, ids);
            if (!QueueStorage(() => WriteSaveMap(map), (value, failure) =>
            {
                bool written = failure == null && value is true;
                if (!written) Warn("mining_save_map_not_recorded");
                saveRequests.Remove(request.Save);
                if (!written) foreach (var restore in restoreRequests.Where(x => x.Save == request.Save && !x.Queued).ToArray())
                    CompleteRestore(restore, false);
            }, true, retiring)) return; // Preserve the frozen request for a later admission.
            request.Queued = true;
            break;
        }
    }
    private bool WriteSaveMap(SlotMap map)
    {
        EnsureFolder();
        string path = Path.Combine(folder, "save-" + map.SaveSha256 + ".map");
        if (File.Exists(path)) return true;
        // Main froze IDs from retained snapshots, without a per-row stat walk.
        // Eviction before this serialized write remains an explicit null row.
        var surviving = (string[])map.ContextIds.Clone();
        for (int i = 0; i < surviving.Length; i++)
            if (surviving[i] != null && (!File.Exists(Path.Combine(folder, surviving[i] + ".json")) ||
                !File.Exists(Path.Combine(folder, surviving[i] + ".png")))) surviving[i] = null;
        map = map with { ContextIds = surviving };
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(map, Json);
        if (data.Length > MapByteCap) throw new IOException("mining_save_map_extent");
        if (!MakeRoom(data.Length, 0)) return false;
        WriteNew(path, data); return true;
    }
    /// <summary>Optional post-load hook. Restores only a SHA-bound map for the
    /// exact slot and every exact ordered row, then authenticates PNG bytes.</summary>
    public static void RestoreSavedHistory(Wa2EngineMain owner, string savePath, string expectedSaveSha256)
    {
        if (!CaptureEnabled || expectedSaveSha256 == null || expectedSaveSha256.Length != 64 ||
            !expectedSaveSha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')) return;
        Observe(owner);
        if (!GodotObject.IsInstanceValid(current) || !current.Owns() || !ReferenceEquals(current.engine, owner)) return;
        var host = current;
        host.historyEpoch++;
        host.pendingRestore?.Completion.TrySetResult(false);
        host.pendingRestore = null;
        try
        {
            string save = SaveHash(savePath);
            // This is the hash of the bytes actually preflighted for the
            // prepared load, not a later hash of a replaceable slot pathname.
            if (save != expectedSaveSha256) return;
            BacklogEntry[] exactEntries = owner.Backlogs.ToArray();
            string[] rows = exactEntries.Select(RowFingerprint).ToArray();
            if (host.restoreRequests.Count >= SaveRequestCap) throw new IOException("mining_restore_pending_extent");
            var restore = new RestoreRequest(host.historyEpoch, save, exactEntries, rows);
            host.pendingRestore = restore; host.restoreRequests.Add(restore);
            if (host.saveRequests.ContainsKey(save)) return;
            host.RestoreMap(restore);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
        { Warn("mining_saved_context_unavailable"); }
    }
    private bool RestoreMap(RestoreRequest request)
    {
        if (request.Queued || request.ReadSettled) return false;
        if (!request.PreserveForSave && !RestoreStillCurrent(request)) { CompleteRestore(request, false); return false; }
        if (QueueStorage(() => ReadRestoreMap(request), (value, failure) =>
        {
            if (failure != null) Warn("mining_saved_context_unavailable");
            var verified = failure == null ? value as Bound[] : null;
            request.Verified = verified;
            if (verified == null || !RestoreStillCurrent(request))
            { CompleteRestore(request, false); return; }
            for (int i = 0; i < verified.Length; i++)
            {
                if (verified[i] == null) continue;
                entries.Remove(request.Entries[i]); entries.Add(request.Entries[i], verified[i]);
            }
            CompleteRestore(request, true);
        }, false, closing && request.PreserveForSave, request))
        { request.Queued = true; return true; }
        return false; // Retry admitted frozen restores when queue capacity returns.
    }
    private void StartRestoreRequests()
    {
        foreach (var request in restoreRequests.ToArray())
        {
            if (request.Queued || request.ReadSettled) continue;
            // Re-saving identical native bytes can share the loaded hash. If
            // that new map itself awaits this restore, read the existing disk
            // map first; waiting on the new write would create a self-cycle.
            if (saveRequests.TryGetValue(request.Save, out var save) && !ReferenceEquals(save.Restore, request)) continue;
            if (RestoreMap(request)) break;
        }
    }
    private bool RestoreStillCurrent(RestoreRequest request)
    {
        try
        {
            if (!Owns() || request.Epoch != historyEpoch || engine.Backlogs.Count != request.Entries.Length ||
                request.Entries.Length > 256) return false;
            for (int i = 0; i < request.Entries.Length; i++)
                if (!ReferenceEquals(engine.Backlogs[i], request.Entries[i]) ||
                    RowFingerprint(engine.Backlogs[i]) != request.Rows[i]) return false;
            return true;
        }
        catch (InvalidDataException) { return false; }
    }
    private void CompleteRestore(RestoreRequest request, bool restored)
    {
        request.ReadSettled = true; restoreRequests.Remove(request);
        if (ReferenceEquals(pendingRestore, request)) pendingRestore = null;
        request.Completion.TrySetResult(restored);
    }
    private Bound[] ReadRestoreMap(RestoreRequest request)
    {
        string save = request.Save; string[] rows = request.Rows;
        try
        {
            if (!Directory.Exists(folder)) return null;
            EnsureFolder();
            string path = Path.Combine(folder, "save-" + save + ".map");
            byte[] data = ReadSmall(path, MapByteCap);
            var map = JsonSerializer.Deserialize<SlotMap>(data, Json);
            if (map == null || map.Version != 1 || map.Component != component || map.SaveSha256 != save ||
                map.Rows == null || map.ContextIds == null || map.Rows.Length != rows.Length ||
                map.ContextIds.Length != rows.Length || !map.Rows.SequenceEqual(rows)) throw new IOException("mining_save_map_binding");
            var verified = new Bound[rows.Length];
            for (int i = 0; i < rows.Length; i++)
            {
                if (!request.PreserveForSave) storageReadCancel.Token.ThrowIfCancellationRequested();
                string id = map.ContextIds[i]; if (id == null) continue;
                if (!IsId(id)) throw new IOException("mining_context_id");
                // Product cache eviction is expected, unlike a corrupt
                // authenticated pair. Restore every surviving row separately.
                if (!File.Exists(Path.Combine(folder, id + ".json")) ||
                    !File.Exists(Path.Combine(folder, id + ".png"))) continue;
                var m = JsonSerializer.Deserialize<Manifest>(ReadSmall(Path.Combine(folder, id + ".json"), MapByteCap), Json);
                byte[] png = ReadSmall(Path.Combine(folder, id + ".png"), ScreenshotByteCap);
                if (m == null || m.Version != 1 || m.Component != component || m.Id != id ||
                    m.Entry == null || m.Entry.Voices == null || m.RowFingerprint != rows[i] || Fingerprint(m.Entry) != rows[i] ||
                    m.ScreenshotBytes != png.Length || m.ScreenshotSha256 != Hash(png) ||
                    !ValidPng(png)) throw new IOException("mining_context_manifest_binding");
                verified[i] = new Bound(rows[i], MakeSnapshot(m, null, Path.Combine(folder, id + ".png")));
            }
            return verified;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or JsonException)
        { throw new IOException("mining_saved_context_unavailable", ex); }
    }
    private static byte[] ReadSmall(string path, int cap)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.LinkTarget != null || file.Length <= 0 || file.Length > cap) throw new IOException("mining_cache_file");
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length <= 0 || bytes.Length > cap) throw new IOException("mining_cache_file_extent");
        return bytes;
    }
    private static bool ValidPng(byte[] png) => png.Length > 24 &&
        png.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)) == 1280 &&
        System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)) == 720;
}
