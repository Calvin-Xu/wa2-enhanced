// SPDX-License-Identifier: MIT
// Read-only saved-artwork admission is independent of serial neural inference.
using Godot;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;

public partial class EnhancedArtwork
{
    private sealed record SavedQuery(string Key, string Hash, int Width, int Height, int Scale, string Format);
    private sealed record SavedReply(SavedQuery Query, string Status, string Key = null,
        int Scale = 0, string Format = null, byte[] Encoded = null, string Error = null);
    private sealed class SavedLookup
    {
        public string Status = "pending", ActualKey;
        public SavedQuery Request;
        public long RetryFrame;
        public int Retries;
        public long Bytes, SeenFrame, VisibleSeenFrame = -1;
        public long ProducerRevision, RequestedRevision;
        public bool VisibleMissCounted;
    }
    private readonly Dictionary<string, SavedLookup> savedLookups = new();
    private readonly HashSet<string> savedVisibleKeys = new();
    private readonly HashSet<UiRequest> savedObservedUi = new();
    private SavedReader savedReader;
    private Task stoppingSavedReader = Task.CompletedTask;
    private CanvasLayer savedCoverLayer;
    private Control savedCover;
    private ImageTexture savedCoverTexture;
    private Wa2EngineMain savedPausedEngine;
    private ProcessModeEnum savedProcessMode;
    private Wa2SoundMgr savedAudioManager;
    private ProcessModeEnum savedAudioProcessMode;
    private bool savedHeld;
    private long savedHits, savedMisses, savedFailures, savedReveals, savedDecodedFrame = -1;
    private long savedPublicationFrame = -100;
    private int savedTitlePublished;
    private int savedPending;
    private bool SavedPresentation => EnhancedRuntime.Enabled && EnhancedRuntime.NeuralArtwork;
    private string ArtworkWeight => savedReader?.WeightSha ?? worker?.WeightSha;
    // The default remains 256 MiB. A simultaneously visible saved working set
    // may borrow bounded headroom instead of evicting itself during admission.
    private long ArtworkResidentBudget
    {
        get
        {
            long needed = 0;
            foreach (string key in savedVisibleKeys)
                if (textures.TryGetValue(key, out var texture)) needed += texture.Bytes;
                else if (savedLookups.TryGetValue(key, out var lookup) && lookup.Status is not ("MISS" or "FAILED")) needed += lookup.Bytes;
            return Math.Min(1024L << 20, Math.Max(TextureBudget, needed + (32L << 20)));
        }
    }
    private int ArtworkResidentCount => Math.Max(ResidentTextureLimit, Math.Min(1024, savedVisibleKeys.Count + 32));
    public static bool HeldSavedArtwork => GodotObject.IsInstanceValid(currentHost) && currentHost.savedHeld;
    public static object ObserveSavedArtwork()
    {
        var h = currentHost;
        return new { held = h?.savedHeld ?? false, pending = h?.savedPending ?? 0,
            cache_hits = h?.savedHits ?? 0, cache_misses = h?.savedMisses ?? 0,
            failures = h?.savedFailures ?? 0, reveals = h?.savedReveals ?? 0,
            reader_error = h?.savedReader?.Error, known = h?.savedLookups.Count ?? 0,
            resident_bytes = h?.textureBytes ?? 0,
            resident_budget = Math.Min(1024L << 20, (h?.ArtworkResidentBudget ?? TextureBudget) + (h?.savedUpcomingBytes ?? 0)),
            visible_keys = h?.savedVisibleKeys.Count ?? 0,
            cover_max_ms = h?.coverMaximumMilliseconds ?? 0, cover_count = h?.coverCount ?? 0,
            decoded_max_ms = h?.decodeMaximumMilliseconds ?? 0, uploaded_max_ms = h?.uploadMaximumMilliseconds ?? 0,
            decoded_off_main = h?.decodedOffMain ?? 0, decoded_on_main = h?.decodedOnMain ?? 0,
            decode_pending = h?.artworkDecodeTask != null, audio_exemptions = h?.audioExemptions ?? 0,
            upcoming_keys = h?.savedUpcomingKeys.Count ?? 0, upcoming_reserved_bytes = h?.savedUpcomingBytes ?? 0,
            upcoming_gpu_hits = h?.savedUpcomingHits ?? 0,
            upcoming_cache_misses = h?.savedUpcomingMisses ?? 0,
            independent_of_inference = true };
    }
    private void StartSavedArtwork()
    {
        StopSavedArtwork();
        if (!SavedPresentation || !Path.IsPathFullyQualified(workspace)) return;
        savedReader = new SavedReader(workspace, cache, uv, model, stoppingSavedReader);
    }
    private void StopSavedArtwork()
    {
        ResetArtworkDecode();
        if (savedReader != null)
        {
            stoppingSavedReader = savedReader.Stopped;
            savedReader.Stop(); savedReader = null;
        }
        savedLookups.Clear(); savedVisibleKeys.Clear(); savedObservedUi.Clear();
        ResetSavedUpcoming();
        ReleaseSavedCover();
    }
    private void EnsureSavedCover()
    {
        if (!savedHeld)
        {
            if (!GodotObject.IsInstanceValid(savedCoverLayer))
            {
                savedCoverLayer = new CanvasLayer { Name = "SavedArtworkPresentation", Layer = 128,
                    ProcessMode = ProcessModeEnum.Always };
                savedCover = new Control { Name = "PreviousFrame", MouseFilter = Control.MouseFilterEnum.Stop };
                savedCoverLayer.AddChild(savedCover); GetTree().Root.AddChild(savedCoverLayer);
                savedCover.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            }
            // Retain the previously presented WINDOW frame only on hold entry.
            long captureAt = System.Diagnostics.Stopwatch.GetTimestamp();
            using Image image = GetTree().Root.GetTexture().GetImage();
            if (image != null && !image.IsEmpty())
            {
                savedCoverTexture?.Dispose();
                savedCoverTexture = ImageTexture.CreateFromImage(image);
            }
            coverMaximumMilliseconds = Math.Max(coverMaximumMilliseconds, System.Diagnostics.Stopwatch.GetElapsedTime(captureAt).TotalMilliseconds);
            coverCount++;
            savedCover.Modulate = Colors.White; savedCover.Show(); savedHeld = true;
            if (GodotObject.IsInstanceValid(engine))
            {
                savedPausedEngine = engine; savedProcessMode = engine.ProcessMode;
                // Keep ordinary sound processing while logical scene time waits.
                if (GodotObject.IsInstanceValid(engine.SoundMgr) && engine.SoundMgr.CanProcess())
                {
                    savedAudioManager = engine.SoundMgr; savedAudioProcessMode = savedAudioManager.ProcessMode;
                    savedAudioManager.ProcessMode = ProcessModeEnum.Always; audioExemptions++;
                }
                engine.ProcessMode = ProcessModeEnum.Disabled;
            }
        }
        // FramePreDraw runs AFTER CanvasItem's deferred redraw callbacks. A
        // TextureRect.Texture assignment here cannot cover this render: its
        // first draw list arrives next frame, after an unprotected frame leaks.
        // Submit directly on every held pre-draw, including after any deferred
        // clear or window resize. Control retains layout and input blocking.
        Rid canvas = savedCover.GetCanvasItem();
        Rect2 bounds = new(Vector2.Zero, savedCover.Size);
        RenderingServer.CanvasItemClear(canvas);
        RenderingServer.CanvasItemAddRect(canvas, bounds, Colors.Black);
        if (GodotObject.IsInstanceValid(savedCoverTexture))
            RenderingServer.CanvasItemAddTextureRect(canvas, bounds, savedCoverTexture.GetRid());
    }
    private void ReleaseSavedCover()
    {
        if (savedHeld) savedReveals++;
        savedHeld = false;
        if (GodotObject.IsInstanceValid(savedCover))
        {
            savedCover.Hide();
            RenderingServer.CanvasItemClear(savedCover.GetCanvasItem());
        }
        savedCoverTexture?.Dispose(); savedCoverTexture = null;
        if (GodotObject.IsInstanceValid(savedPausedEngine))
        {
            savedPausedEngine.ProcessMode = savedProcessMode;
            // Do not catch up logical story ticks for time spent loading art.
            savedPausedEngine.RestoreCoreClock(savedPausedEngine.CoreLogicalNow);
        }
        if (GodotObject.IsInstanceValid(savedAudioManager)) savedAudioManager.ProcessMode = savedAudioProcessMode;
        savedAudioManager = null;
        savedPausedEngine = null;
    }
    private bool SavedAllowsInference(Source source)
    {
        if (savedReader == null || savedReader.Error != null || source?.Hash == null) return savedReader == null || savedReader.Error != null;
        string weights = ArtworkWeight;
        if (weights == null) return false;
        int scale = AssetOutputScale(new(source.Width, source.Height), outputScale);
        if (scale == 0) return false;
        string key = Key(source, model, weights, scale, outputFormat);
        if (!savedLookups.TryGetValue(key, out var state)) { RequestSaved(source); return false; }
        return state.Status is "MISS" or "FAILED" || state.Status == "PASS" && state.ActualKey != key;
    }
    private bool RequestSaved(Source source, bool upcoming = false)
    {
        if (source?.Hash == null) return true;
        if (savedReader == null || savedReader.Error != null) return false;
        string weights = ArtworkWeight;
        if (weights == null) return true;
        int scale = AssetOutputScale(new(source.Width, source.Height), outputScale);
        if (scale == 0) return false;
        string key = Key(source, model, weights, scale, outputFormat);
        if (!upcoming) savedVisibleKeys.Add(key);
        if (FindResident(source, scale, weights, out _, out string residentKey) != null)
        { if (!upcoming) savedVisibleKeys.Add(residentKey); return false; }
        if (savedLookups.TryGetValue(key, out var known))
        {
            long seen = known.SeenFrame; known.SeenFrame = frame;
            bool firstVisibleAfterAbsence = !upcoming && known.VisibleSeenFrame < frame - 2;
            if (!upcoming) known.VisibleSeenFrame = frame;
            if (known.Status == "MISS" && (seen < frame - 2 || firstVisibleAfterAbsence)) known.Status = "retry";
            if (known.Status is "MISS" or "FAILED")
            {
                if (!upcoming && known.Status == "MISS" && !known.VisibleMissCounted)
                { known.VisibleMissCounted = true; savedMisses++; }
                return false;
            }
            if (known.Status is "pending" or "decoding" || frame < known.RetryFrame) return true;
            // A known saved object may have been evicted. Read it again through
            // the authenticated reader, without retaining encoded files in RAM.
            var request = new SavedQuery(key, source.Hash, source.Width, source.Height, scale, outputFormat);
            if (!savedReader.TryRequest(request)) return true;
            known.Request = request;
            known.RequestedRevision = known.ProducerRevision;
            known.Status = "pending"; return true;
        }
        if (savedLookups.Count >= 2048)
        {
            var retired = new List<string>();
            foreach (var item in savedLookups)
                if (item.Value.Status != "pending" && !savedVisibleKeys.Contains(item.Key)) retired.Add(item.Key);
            foreach (string item in retired) savedLookups.Remove(item);
            if (savedLookups.Count >= 2048) return false;
        }
        var query = new SavedQuery(key, source.Hash, source.Width, source.Height, scale, outputFormat);
        if (savedReader.TryRequest(query))
            savedLookups[key] = new SavedLookup { Request = query, Bytes = (long)source.Width * source.Height * scale * scale * 4,
                SeenFrame = frame, VisibleSeenFrame = upcoming ? -1 : frame };
        return true;
    }
    private void ObserveSavedUi(Texture2D original, Rect2I requested)
    {
        if (!SavedPresentation || !TryUiRegion(original, requested, out _, out var canonical)) return;
        savedObservedUi.Add(new(original.GetInstanceId(), canonical));
    }
    private bool ConsiderSavedUi(UiRequest request)
    {
        if (!uiSources.TryGetValue(request.Identity, out var ui) || !NeuralUiEligible(ui) || ui.Refused.Contains(request.Region)) return false;
        if (GodotObject.InstanceFromId(request.Identity) is not ImageTexture original) return false;
        if (!ui.Crops.TryGetValue(request.Region, out var source))
        {
            // This happens after draw-list discovery, outside the draw callback.
            // Reuse the existing bounded first-use crop path on the next frame.
            if (uiRequests.Count < 128 && uiRequested.Add(request)) uiRequests.Enqueue(request);
            return true;
        }
        return RequestSaved(source);
    }
    private bool EnsureUiCropSlot(UiRequest incoming)
    {
        int count = 0;
        foreach (var source in uiSources.Values) count += source.Crops.Count;
        if (count < 8192) return true;
        foreach (var owner in uiSources)
            foreach (var crop in owner.Value.Crops.Keys)
            {
                var request = new UiRequest(owner.Key, crop);
                if (activeUi.Contains(new(owner.Key, crop)) || uiWarmRegistered.Contains(request) || savedObservedUi.Contains(request)) continue;
                owner.Value.Crops.Remove(crop); return true;
            }
        savedFailures++;
        GD.PushWarning("Visible UI artwork exceeds the bounded 8192 crop identities");
        return false;
    }
    private bool ConsiderSavedTexture(Texture2D texture)
    {
        texture = EnhancedUiArtwork.Original(texture);
        if (texture is not ImageTexture image) return false;
        if (sources.TryGetValue(image.GetInstanceId(), out var source)) return RequestSaved(source);
        if (TryUiRegion(image, new(0, 0, image.GetWidth(), image.GetHeight()), out _, out var region))
            return ConsiderSavedUi(new(image.GetInstanceId(), region));
        return false;
    }
    private void SavedArtworkPreDraw()
    {
        savedPending = 0; savedVisibleKeys.Clear();
        if (ClearingCache || !EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree())
        { ReleaseSavedCover(); savedObservedUi.Clear(); return; }
        EnhancedVectorText.PrepareVisible();
        EnhancedTitleVectorLabel.PrepareVisible();
        if (savedTitlePublished != EnhancedTitleVectorLabel.BuiltLabels)
        { savedTitlePublished = EnhancedTitleVectorLabel.BuiltLabels; savedPublicationFrame = frame; }
        savedPending += EnhancedVectorText.VisiblePreparationCount + EnhancedVectorText.VisibleRedrawCount +
            EnhancedTitleVectorLabel.VisiblePreparationCount;
        if (SavedPresentation && savedReader != null && savedReader.Error == null)
        {
        if (engine.Viewport is SubViewport viewport)
            foreach (Node node in SceneNodes(viewport))
                if (node is Wa2Image image && image.IsVisibleInTree())
                {
                    if ((image.Material is not ShaderMaterial material || !IsBackgroundMaskShader(material.Shader)) &&
                        ConsiderSavedTexture(image.GetCurTexture())) savedPending++;
                    if (ConsiderSavedTexture(image.GetNextTexture())) savedPending++;
                }
        foreach (var material in shaderUi)
            if (GodotObject.IsInstanceValid(material))
            {
                if (!IsBackgroundMaskShader(material.Shader) &&
                    ConsiderSavedTexture(material.GetShaderParameter("cur_texture").AsGodotObject() as Texture2D)) savedPending++;
                if (ConsiderSavedTexture(material.GetShaderParameter("next_texture").AsGodotObject() as Texture2D)) savedPending++;
            }
        uiInterest.CollectActive(activeUi);
        foreach (var request in activeUi)
            if (ConsiderSavedUi(new(request.TextureIdentity, request.Region))) savedPending++;
        foreach (var request in savedObservedUi)
            if (ConsiderSavedUi(request)) savedPending++;
        }
        savedObservedUi.Clear();
        // A cached texture and its native widget aliases/static canvas draw
        // lists are published in different phases. Stage a complete redraw
        // under the cover before exposing the new bindings.
        if (frame <= savedPublicationFrame + 1) savedPending++;
        if (savedPending != 0) EnsureSavedCover(); else ReleaseSavedCover();
    }
    private void DrainSavedArtwork()
    {
        if (savedReader == null || EnhancedVectorText.VisiblePreparationCount != 0) return;
        while (savedReader.Results.TryPeek(out var next))
        {
            bool needsDecode = next.Status == "PASS" && savedLookups.TryGetValue(next.Query.Key, out var owner) &&
                ReferenceEquals(owner.Request, next.Query) &&
                (savedVisibleKeys.Contains(next.Query.Key) || currentDemand.Contains(next.Query.Key) || UpcomingArtwork(next.Key, next)) && !textures.ContainsKey(next.Key);
            if (needsDecode && artworkDecodeTask != null) break;
            if (!savedReader.Results.TryDequeue(out var result)) continue;
            // Scale/codec A→B→A can recreate the same key while an old reply
            // is still queued. Only this lookup's exact request may advance it.
            if (!savedLookups.TryGetValue(result.Query.Key, out var lookup) || !ReferenceEquals(lookup.Request, result.Query)) continue;
            // A producer can publish while an earlier read-only lookup is in
            // flight. Its late MISS cannot replace the newer saved identity.
            if (result.Status == "MISS" && SavedMissRequiresRevalidation(lookup.RequestedRevision, lookup.ProducerRevision))
            { lookup.Status = "retry"; lookup.RetryFrame = 0; continue; }
            lookup.Status = result.Status; lookup.ActualKey = result.Key;
            if (result.Status == "MISS")
            {
                if (savedVisibleKeys.Contains(result.Query.Key) || currentDemand.Contains(result.Query.Key))
                { if (!lookup.VisibleMissCounted) { lookup.VisibleMissCounted = true; savedMisses++; } }
                else savedUpcomingMisses++;
                continue;
            }
            if (result.Status == "RETRY")
            {
                // Atomic publication can be observed between image and JSON.
                // Refuse to display the partial object and retry a bounded time.
                lookup.RetryFrame = frame + 6;
                if (++lookup.Retries > 20) { lookup.Status = "FAILED"; savedFailures++; }
                continue;
            }
            if (result.Status != "PASS")
            {
                savedFailures++;
                if (result.Error != null) GD.PushWarning("Saved artwork refused: " + result.Error);
                continue;
            }
            if (!savedVisibleKeys.Contains(result.Query.Key) && !currentDemand.Contains(result.Query.Key) && !UpcomingArtwork(result.Key, result)) continue;
            if (textures.ContainsKey(result.Key)) continue;
            lookup.Status = "decoding";
            BeginArtworkDecode(new ArtworkDecodeJob(Volatile.Read(ref artworkDecodeEpoch), generation, result, null,
                result.Key, result.Query.Width, result.Query.Height, result.Scale, result.Format, result.Encoded));
            break;
        }
    }
    private sealed class SavedReader
    {
        private readonly BlockingCollection<SavedQuery> requests = new(64);
        public readonly ConcurrentQueue<SavedReply> Results = new();
        private readonly CancellationTokenSource cancellation = new();
        private readonly object processGate = new();
        private Process process;
        private string weight, error;
        public readonly Task Stopped;
        public string WeightSha => Volatile.Read(ref weight);
        public string Error => Volatile.Read(ref error);
        public bool TryRequest(SavedQuery query) => !cancellation.IsCancellationRequested && !Stopped.IsCompleted && requests.TryAdd(query);
        public SavedReader(string workspace, string cache, string uv, string model, Task previous)
        { Stopped = Task.Run(() => Run(workspace, cache, uv, model, previous)); }
        private async Task Run(string workspace, string cache, string uv, string model, Task previous)
        {
            var token = cancellation.Token;
            Task stderr = Task.CompletedTask;
            // Even an already-cancelled intermediate generation retains
            // the predecessor fence. Rapid changes cannot overlap helpers.
            try { await previous.ConfigureAwait(false); }
            catch (Exception failure) { Volatile.Write(ref error, failure.Message); throw; }
            try
            {
                token.ThrowIfCancellationRequested();
                var start = new ProcessStartInfo(uv) { UseShellExecute = false, RedirectStandardInput = true,
                    RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true, WorkingDirectory = workspace };
                foreach (string arg in new[] { "run", "--offline", "--python", "3.12.8", Path.Combine(workspace, "tools", "enhanced_art_cache_reader.py"),
                    "--registry", Path.Combine(workspace, "research", "enhanced", "upscaler-candidates-v1.json"),
                    "--weights", Path.Combine(workspace, "local", "enhanced", "models"), "--model", model, "--cache", cache }) start.ArgumentList.Add(arg);
                start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
                lock (processGate)
                {
                    token.ThrowIfCancellationRequested();
                    process = Process.Start(start) ?? throw new IOException("Saved-art reader did not start");
                }
                stderr = DrainErrors(process.StandardError);
                using var startupDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                startupDeadline.CancelAfter(TimeSpan.FromSeconds(20));
                using (var ready = JsonDocument.Parse(await ReadLine(process.StandardOutput, startupDeadline.Token)))
                {
                    var root = ready.RootElement;
                    string hash = root.GetProperty("models").GetProperty(model).GetString();
                    if (root.GetProperty("op").GetString() != "ready" || root.GetProperty("status").GetString() != "PASS" ||
                        !root.GetProperty("read_only").GetBoolean() || !IsHash(hash) ||
                        root.GetProperty("algorithm").GetString() != "v4-alpha-zero-extend-tile-batch") throw new IOException("Saved-art reader handshake");
                    Volatile.Write(ref weight, hash);
                }
                foreach (var query in requests.GetConsumingEnumerable(token))
                {
                    using var replyDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                    replyDeadline.CancelAfter(TimeSpan.FromSeconds(30));
                    string request = JsonSerializer.Serialize(new { op = "lookup", model, key = query.Key,
                        rgba_sha256 = query.Hash, width = query.Width, height = query.Height,
                        output_scale = query.Scale, output_format = query.Format });
                    await process.StandardInput.WriteLineAsync(request.AsMemory(), replyDeadline.Token).ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(replyDeadline.Token).ConfigureAwait(false);
                    using var document = JsonDocument.Parse(await ReadLine(process.StandardOutput, replyDeadline.Token));
                    var row = document.RootElement;
                    if (row.GetProperty("op").GetString() != "result" || row.GetProperty("request_key").GetString() != query.Key)
                        throw new IOException("Saved-art reader response identity");
                    string status = row.GetProperty("status").GetString();
                    SavedReply reply;
                    if (status == "PASS")
                    {
                        int scale = row.GetProperty("output_scale").GetInt32();
                        string format = row.GetProperty("output_format").GetString(), key = row.GetProperty("key").GetString();
                        if (!EnhancedArtworkScale.IsSetting(scale) || scale > query.Scale || !EnhancedArtworkFormat.IsSetting(format) ||
                            row.GetProperty("source_width").GetInt32() != query.Width || row.GetProperty("source_height").GetInt32() != query.Height ||
                            row.GetProperty("width").GetInt32() != query.Width * scale || row.GetProperty("height").GetInt32() != query.Height * scale ||
                            Key(new Source { Hash = query.Hash, Width = query.Width, Height = query.Height }, model, WeightSha, scale, format) != key)
                            throw new IOException("Saved-art output identity");
                        string output = Path.GetFullPath(row.GetProperty("output_path").GetString());
                        string expected = Path.Combine(cache, "images", key + "." + format);
                        if (output != Path.GetFullPath(expected)) throw new IOException("Saved-art output path");
                        string digest = row.GetProperty("output_sha256").GetString();
                        if (!IsHash(digest)) throw new IOException("Saved-art output digest");
                        reply = await ReadOutput(query, output, key, scale, format, digest, replyDeadline.Token).ConfigureAwait(false);
                    }
                    else if (status is "MISS" or "RETRY" or "FAILED") reply = new(query, status,
                        Error: row.TryGetProperty("error", out var reason) ? reason.GetString() : null);
                    else throw new IOException("Unknown saved-art response");
                    while (Results.Count >= 2) await Task.Delay(10, token);
                    Results.Enqueue(reply);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception failure) { Volatile.Write(ref error, failure.Message); }
            finally
            {
                if (process != null)
                {
                    try
                    {
                        lock (processGate) Kill();
                        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                    }
                    catch (Exception failure) { Volatile.Write(ref error, failure.Message); throw; }
                    finally
                    {
                        lock (processGate)
                        {
                            process.StandardError.Close();
                            process.Dispose(); process = null;
                        }
                        // A wrapper descendant retaining stderr must not keep
                        // the replacement/clear task waiting indefinitely.
                        try { await stderr.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                        catch (TimeoutException failure)
                        {
                            Volatile.Write(ref error, failure.Message);
                            _ = stderr.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                            throw;
                        }
                    }
                }
            }
        }
        private static async Task<SavedReply> ReadOutput(SavedQuery query, string output, string key,
            int scale, string format, string digest, CancellationToken token)
        {
            try
            {
                if (new FileInfo(output).LinkTarget != null) throw new IOException("Linked saved-art output");
                using var stream = new FileStream(output, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read,
                    bufferSize: 4096, useAsync: true);
                long length = stream.Length;
                if (length <= 0 || length > OutputLimit) throw new IOException("Saved-art output size");
                byte[] bytes = new byte[(int)length];
                await stream.ReadExactlyAsync(bytes.AsMemory(), token).ConfigureAwait(false);
                if (stream.ReadByte() != -1 || Hash(bytes) != digest) return new(query, "RETRY");
                return new(query, "PASS", key, scale, format, bytes);
            }
            // An unpinned object can disappear after the read-only helper has
            // authenticated it. Only that lookup should retry; unrelated saved
            // artwork must remain available when the writer evicts a pair.
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or EndOfStreamException)
            { return new(query, "RETRY"); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { return new(query, "FAILED", Error: error.GetType().Name); }
        }
        private static async Task DrainErrors(StreamReader reader)
        {
            char[] buffer = new char[1024];
            try { while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) != 0) { } }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
        }
        private static async Task<string> ReadLine(StreamReader stream, CancellationToken token)
        {
            var result = new System.Text.StringBuilder(); var one = new char[1];
            while (await stream.ReadAsync(one.AsMemory(), token) != 0)
            {
                if (one[0] == '\n') return result.ToString();
                if (result.Length >= 16384) throw new IOException("Saved-art response bound");
                result.Append(one[0]);
            }
            throw new EndOfStreamException("Saved-art reader closed");
        }
        public void Stop()
        {
            cancellation.Cancel();
            lock (processGate)
                try { Kill(); }
                catch (Exception failure) { Volatile.Write(ref error, failure.Message); }
        }
        private void Kill()
        {
            if (process == null) return;
            try { if (!process.HasExited) process.Kill(true); }
            catch (InvalidOperationException) { }
        }
    }
}
