// SPDX-License-Identifier: MIT
// One independent CPU Image belongs to one bounded decode job. Scene objects,
// cached GPU textures and CreateFromImage publication remain on the main thread.
using Godot;
using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public partial class EnhancedArtwork
{
    private sealed record ArtworkDecodeJob(long Epoch, int Generation, SavedReply Saved, Result Neural,
        string Key, int Width, int Height, int Scale, string Format, byte[] Encoded);
    private sealed record ArtworkDecoded(ArtworkDecodeJob Job, Image Image, string Error, double Milliseconds, int Thread);
    private Task<ArtworkDecoded> artworkDecodeTask;
    private ArtworkDecodeJob artworkDecodeJob;
    private long artworkDecodeEpoch;
    private double coverMaximumMilliseconds, decodeMaximumMilliseconds, uploadMaximumMilliseconds;
    private long coverCount, decodedOffMain, decodedOnMain, audioExemptions;

    private void BeginArtworkDecode(ArtworkDecodeJob job)
    {
        if (artworkDecodeTask != null) throw new InvalidOperationException("Artwork decode already owned");
        artworkDecodeJob = job;
        artworkDecodeTask = Task.Run(() => {
            Image image = null;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            int thread = System.Environment.CurrentManagedThreadId;
            try
            {
                if (Volatile.Read(ref artworkDecodeEpoch) != job.Epoch) return new ArtworkDecoded(job, null, "cancelled", 0, thread);
                image = new Image();
                Error error = job.Format == "webp" ? image.LoadWebpFromBuffer(job.Encoded) : image.LoadPngFromBuffer(job.Encoded);
                if (error != Error.Ok || image.GetWidth() != job.Width * job.Scale || image.GetHeight() != job.Height * job.Scale)
                    throw new InvalidOperationException("Decoded artwork extent");
                image.Convert(Image.Format.Rgba8);
                if (Volatile.Read(ref artworkDecodeEpoch) != job.Epoch)
                { image.Dispose(); image = null; return new ArtworkDecoded(job, null, "cancelled", 0, thread); }
                Image transferred = image; image = null;
                return new ArtworkDecoded(job, transferred, null, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, thread);
            }
            catch (Exception failure)
            { return new ArtworkDecoded(job, null, failure.GetType().Name, System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, thread); }
            finally { image?.Dispose(); }
        });
    }

    private void ResetArtworkDecode(bool join = false)
    {
        Interlocked.Increment(ref artworkDecodeEpoch);
        // A settings change retires ownership but does not start a second CPU
        // decode while an uninterruptible codec call still runs. Only orderly
        // host exit joins: no native Image may outlive Godot engine teardown.
        // The unique CPU worker has no main-thread/render/scene dependency.
        if (!join || artworkDecodeTask == null) return;
        Task<ArtworkDecoded> abandoned = artworkDecodeTask; artworkDecodeTask = null; artworkDecodeJob = null;
        bool pending = !abandoned.IsCompleted;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            abandoned.GetAwaiter().GetResult().Image?.Dispose();
            if (OS.IsDebugBuild()) GD.Print(JsonSerializer.Serialize(new {
                kind = "enhanced_art_decode_exit_join", joined_pending = pending,
                elapsed_ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, completed = true
            }));
        }
        catch (Exception failure) { GD.PushWarning("Artwork decode shutdown: " + failure.GetType().Name); }
    }

    private bool ArtworkDecodeContains(string key) => key != null && artworkDecodeJob?.Key == key &&
        artworkDecodeJob.Epoch == Volatile.Read(ref artworkDecodeEpoch) && artworkDecodeJob.Generation == generation;

    private void RetireInactiveArtworkDecode()
    {
        if (artworkDecodeTask == null) return;
        if (artworkDecodeJob?.Saved is SavedReply saved && savedLookups.TryGetValue(saved.Query.Key, out var lookup) &&
            ReferenceEquals(lookup.Request, saved.Query) && lookup.Status == "decoding")
        { lookup.Status = "retry"; lookup.RetryFrame = 0; }
        if (artworkDecodeJob?.Epoch == Volatile.Read(ref artworkDecodeEpoch)) Interlocked.Increment(ref artworkDecodeEpoch);
        if (!artworkDecodeTask.IsCompleted) return;
        var retired = artworkDecodeTask; artworkDecodeTask = null; artworkDecodeJob = null;
        if (retired.IsCompletedSuccessfully) retired.Result.Image?.Dispose();
        else _ = retired.Exception;
    }

    private void RevalidateSavedProducerResult(string key)
    {
        // A genuine miss may complete as a disk-only neural forecast. Retire
        // that classification before its first visible admission, even if idle
        // look-ahead has continuously refreshed the metadata's SeenFrame.
        if (!savedLookups.TryGetValue(key, out var lookup)) return;
        lookup.ProducerRevision++;
        if (lookup.Status == "MISS") { lookup.Status = "retry"; lookup.RetryFrame = 0; }
    }

    internal static bool SavedMissRequiresRevalidation(long requestedRevision, long producerRevision) =>
        requestedRevision != producerRevision;

    private bool PublicationNeedsUiStage(ArtworkDecodeJob job)
    {
        string weights = ArtworkWeight;
        if (weights == null) return false;
        bool Matches(Source source) => source?.Hash != null &&
            Key(source, model, weights, job.Scale, job.Format) == job.Key;
        foreach (var request in activeUi)
            if (uiSources.TryGetValue(request.TextureIdentity, out var ui) &&
                ui.Crops.TryGetValue(request.Region, out var crop) && Matches(crop)) return true;
        foreach (var material in shaderUi)
            if (GodotObject.IsInstanceValid(material))
                foreach (string slot in new[] { "cur_texture", "next_texture" })
                {
                    if (slot == "cur_texture" && IsBackgroundMaskShader(material.Shader)) continue;
                    var original = material.GetShaderParameter(slot).AsGodotObject() as ImageTexture;
                    if (!GodotObject.IsInstanceValid(original)) continue;
                    if (sources.TryGetValue(original.GetInstanceId(), out var source) && Matches(source)) return true;
                    if (uiSources.TryGetValue(original.GetInstanceId(), out var ui) &&
                        ui.Crops.TryGetValue(new(0, 0, original.GetWidth(), original.GetHeight()), out var crop) && Matches(crop)) return true;
                }
        return false;
    }

    private bool AdmitArtworkTexture(long bytes, bool visible, bool upcoming)
    {
        long budget = ArtworkResidentBudget;
        if (visible)
        {
            long protectedBytes = 0;
            foreach (var entry in textures)
                if (currentDemand.Contains(entry.Key) || savedVisibleKeys.Contains(entry.Key)) protectedBytes += entry.Value.Bytes;
            // The incoming visible output itself is part of the working set,
            // including a genuine MISS which has just completed ordinary JIT.
            budget = Math.Min(1024L << 20, Math.Max(budget, protectedBytes + bytes + (32L << 20)));
        }
        else if (upcoming) budget = Math.Min(1024L << 20, budget + SavedUpcomingBudget);
        while (textures.Count >= ArtworkResidentCount || textureBytes + bytes > budget)
            if (!EvictOldest()) return false;
        return true;
    }

    private void RetireHiddenWarmUpload(string key)
    {
        foreach (var request in uiWarmRequests)
            if (uiSources.TryGetValue(request.Identity, out var ui) && ui.Crops.TryGetValue(request.Region, out var source) &&
                source.Keys.ContainsValue(key)) uiWarmAttempted.Add(request);
    }

    private void PublishDecodedArtwork()
    {
        var task = artworkDecodeTask;
        if (task == null || !task.IsCompleted) return;
        // Foreground glyph pixels have priority. Optional glyph forecast work
        // and draw acknowledgments cannot starve an already decoded image.
        if (EnhancedVectorText.VisiblePreparationCount != 0 && !stopped && !ClearingCache) return;
        artworkDecodeTask = null; artworkDecodeJob = null;
        ArtworkDecoded decoded;
        try { decoded = task.GetAwaiter().GetResult(); }
        catch (Exception failure) { GD.PushWarning("Artwork decode worker: " + failure.GetType().Name); return; }
        using Image image = decoded.Image;
        ArtworkDecodeJob job = decoded.Job;
        if (job.Epoch != Volatile.Read(ref artworkDecodeEpoch) || job.Generation != generation || stopped || ClearingCache) return;
        decodeMaximumMilliseconds = Math.Max(decodeMaximumMilliseconds, decoded.Milliseconds);
        if (decoded.Thread == mainThreadId) decodedOnMain++; else decodedOffMain++;
        SavedLookup lookup = null;
        if (job.Saved != null)
        {
            if (!savedLookups.TryGetValue(job.Saved.Query.Key, out lookup) || !ReferenceEquals(lookup.Request, job.Saved.Query)) return;
            lookup.Status = "PASS"; lookup.ActualKey = job.Key;
        }
        bool visible = currentDemand.Contains(job.Key) || savedVisibleKeys.Contains(job.Key) ||
            job.Saved != null && (currentDemand.Contains(job.Saved.Query.Key) || savedVisibleKeys.Contains(job.Saved.Query.Key));
        bool upcoming = UpcomingArtwork(job.Key, job.Saved) && (job.Saved != null || job.Neural?.CacheHit == true);
        bool relevant = visible || job.Neural != null && WarmResultIsRelevant(job.Neural) || upcoming && savedPending == 0;
        if (!relevant || textures.ContainsKey(job.Key)) return;
        if (decoded.Error != null || image == null)
        {
            if (lookup != null) { lookup.Status = "FAILED"; savedFailures++; }
            else failed.Add(job.Key);
            return;
        }
        long bytes = (long)job.Width * job.Height * job.Scale * job.Scale * 4;
        if (bytes > TextureBudget || !AdmitArtworkTexture(bytes, visible, upcoming))
        {
            // Never dispose an actively sampled image to make a speculative
            // upload fit. Its authenticated disk object remains reusable.
            if (!visible) RetireHiddenWarmUpload(job.Key);
            else if (lookup != null) { lookup.Status = "FAILED"; savedFailures++; }
            else failed.Add(job.Key);
            return;
        }
        savedDecodedFrame = frame;
        long uploadAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ImageTexture texture = null;
        try { texture = ImageTexture.CreateFromImage(image); }
        catch (Exception failure) { GD.PushWarning("Artwork GPU publication: " + failure.GetType().Name); }
        finally { uploadMaximumMilliseconds = Math.Max(uploadMaximumMilliseconds, System.Diagnostics.Stopwatch.GetElapsedTime(uploadAt).TotalMilliseconds); }
        if (!GodotObject.IsInstanceValid(texture))
        {
            if (lookup != null) { lookup.Status = "FAILED"; savedFailures++; }
            else failed.Add(job.Key);
            return;
        }
        textures.Add(job.Key, new Cached { Texture = texture, Bytes = bytes, Used = frame, OutputScale = job.Scale, OutputFormat = job.Format });
        textureBytes += bytes;
        if (upcoming && !visible) savedUpcomingHits++;
        if (job.Saved != null) savedHits++;
        if (job.Neural is Result result)
        {
            if (result.CacheOnly && result.CacheHit) uiWarmHits++;
            if (result.CacheHit && currentDemand.Contains(result.Key)) demandCacheHits++;
            if (result.CacheHit && currentDemand.Contains(result.Key) && prefetchDisk.Contains(result.Key)) prefetchDemandHits++;
            PrefetchCounts();
        }
        // Scene shader bindings are reconciled later in this SAME host frame.
        // Finishing JIT after an original fallback needs no global screenshot
        // hold. Native UI aliases/static canvas commands still stage a redraw.
        bool uiPublication = PublicationNeedsUiStage(job);
        if (uiPublication) savedPublicationFrame = frame;
        if (uiPublication || job.Neural?.CacheOnly == true) EnhancedUiArtwork.Invalidate();
    }
}
