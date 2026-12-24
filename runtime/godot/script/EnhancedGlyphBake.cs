// SPDX-License-Identifier: MIT
// Resumable glyph preparation, sharing the exact runtime mask builder and disk format.
using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

public static class EnhancedGlyphBake
{
    public sealed record Progress(int Completed, int Total, int Reused, int Generated,
        long BytesWritten, double ElapsedSeconds);
    public sealed record Result(int Completed, int Total, int Reused, int Generated,
        long BytesWritten, double ElapsedSeconds);
    private static int running;
    public static bool Running => Volatile.Read(ref running) != 0;
    private const long MinimumFreeBytes = 11L << 30;
    private const long MaximumNewBytes = 512L << 20;

    // Bake shipped scenario/ruby/speaker/UI characters, not the whole font map.
    // This is a preparation preference: other eligible runtime glyphs still JIT.
    public static int[] Repertoire() => EnhancedGlyphRepertoire.CopyCodepoints();

    public static int[] FullMappedRepertoire()
    {
        var codepoints = new SortedSet<int>();
        for (int raw = 0x8140; raw < 0xfa00; raw++)
        {
            if (JapaneseGlyphMap.Lookup(raw) == JapaneseGlyphMap.FallbackIndex || (raw & 255) == 0) continue;
            JapaneseTextSource source = JapaneseTextSource.FromBytes(new[] { (byte)(raw >> 8), (byte)raw });
            if (source.Count != 1) continue;
            JapaneseTextUnit unit = source[0];
            if (!unit.HalfWidth && unit.UnicodeCodepoint is int cp && EnhancedGlyphStore.Valid(new(cp, false, 3)))
                codepoints.Add(cp);
        }
        return new List<int>(codepoints).ToArray();
    }
    private static void CheckHost(Node host, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree()) throw new OperationCanceledException(cancellation);
    }
    private static async Task NextFrame(Node host, CancellationToken cancellation)
    {
        CheckHost(host, cancellation);
        await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
        CheckHost(host, cancellation);
    }
    private static void CheckSpace(string directory, long bytesWritten)
    {
        if (bytesWritten > MaximumNewBytes) throw new IOException("Glyph bake reached its bounded output budget");
        string existing = directory;
        while (!Directory.Exists(existing)) existing = Path.GetDirectoryName(existing) ?? throw new IOException("Glyph store has no existing parent");
        if (new DriveInfo(existing).AvailableFreeSpace < MinimumFreeBytes)
            throw new IOException("Glyph bake requires eleven GiB free");
    }

    // The optional repertoire enables finite verification without a full font bake.
    // Normal callers omit it and cover the verified used-character inventory.
    public static async Task<Result> RunAsync(Node host, int scale, CancellationToken cancellation,
        Action<Progress> report = null, IReadOnlyList<int> repertoire = null, bool titlesOnly = false)
    {
        if (scale is not (2 or 3 or 4)) throw new ArgumentOutOfRangeException(nameof(scale));
        if (EnhancedVectorText.ClearingCache) throw new InvalidOperationException("Glyph cache cleanup is active");
        if (Interlocked.CompareExchange(ref running, 1, 0) != 0) throw new InvalidOperationException("Glyph baking is already active");
        long started = Stopwatch.GetTimestamp();
        int completed = 0, reused = 0, generated = 0;
        long bytesWritten = 0;
        try
        {
            CheckHost(host, cancellation);
            if (titlesOnly && repertoire != null) throw new ArgumentException("Title-only bake cannot take a glyph repertoire");
            int[] requested = null;
            if (repertoire != null)
            {
                if (repertoire.Count is < 1 or > 8192) throw new ArgumentException("Glyph repertoire is outside its bound");
                requested = new int[repertoire.Count];
                for (int i = 0; i < requested.Length; i++) requested[i] = repertoire[i];
            }
            while (!EnhancedVectorText.PrepareBakeFonts()) await NextFrame(host, cancellation);
            EnhancedGlyphStore.Context context = EnhancedVectorText.BakeContext;
            int[] characters = await Task.Run(() =>
            {
                CheckSpace(context.Directory, 0);
                if (titlesOnly) return Array.Empty<int>();
                if (requested == null) return Repertoire();
                var unique = new SortedSet<int>();
                foreach (int cp in requested)
                {
                    if (!EnhancedGlyphStore.Valid(new(cp, false, scale))) throw new ArgumentException("Invalid glyph repertoire");
                    unique.Add(cp);
                }
                return new List<int>(unique).ToArray();
            }, cancellation);
            CheckHost(host, cancellation);
            var bodyDensities = new SortedSet<int> { scale };
            foreach (int density in new[] { 3, 4, 6, 8, 12, 16 })
                if (density <= scale * 2) bodyDensities.Add(density);
            var keys = new List<EnhancedGlyphStore.Key>(characters.Length * (bodyDensities.Count + 1));
            foreach (int cp in characters)
            {
                // Cover every runtime tier selected by original F8..F56 sizes,
                // including F36/F40's intermediate tier at a 3x viewport.
                foreach (int density in bodyDensities) keys.Add(new(cp, false, density));
                keys.Add(new(cp, true, scale));
            }
            int titleCount = 0;
            // Finished title-label pairs are independent of scenario glyph
            // masks. Include all configured title atlases in normal text jobs;
            // finite custom-repertoire diagnostics keep their original scope.
            if (repertoire == null)
            {
                var titles = await EnhancedTitleVectorLabel.BakeTitlesAsync(host, EnhancedTitleVectorLabel.PreparedDensity, cancellation,
                    value => report?.Invoke(new Progress(value.Completed, value.Total + keys.Count,
                        value.Reused, value.Generated, value.BytesWritten,
                        Stopwatch.GetElapsedTime(started).TotalSeconds)));
                titleCount = titles.Total; completed = titles.Completed; reused = titles.Reused;
                generated = titles.Generated; bytesWritten = titles.BytesWritten;
            }
            void Report() => report?.Invoke(new Progress(completed, keys.Count + titleCount, reused, generated,
                bytesWritten, Stopwatch.GetElapsedTime(started).TotalSeconds));
            Report();
            for (int offset = 0; offset < keys.Count; offset += 8)
            {
                CheckHost(host, cancellation);
                // Let visible/unrevealed runtime text drain before extracting the next offline batch.
                while (EnhancedVectorText.HasPendingWork)
                {
                    EnhancedVectorText.ProcessPending();
                    if (EnhancedVectorText.HasPendingWork) await NextFrame(host, cancellation);
                }
                int count = Math.Min(8, keys.Count - offset);
                var batch = keys.GetRange(offset, count).ToArray();
                var hits = await Task.Run(() =>
                {
                    CheckSpace(context.Directory, bytesWritten);
                    var result = new bool[batch.Length];
                    for (int i = 0; i < batch.Length; i++)
                    { cancellation.ThrowIfCancellationRequested(); result[i] = EnhancedGlyphStore.TryRead(context, batch[i], out _); }
                    return result;
                }, cancellation);
                CheckHost(host, cancellation);
                var missing = new List<(EnhancedGlyphStore.Key Key, float[] Alpha)>();
                long extractionStarted = Stopwatch.GetTimestamp();
                for (int i = 0; i < batch.Length; i++)
                {
                    if (hits[i]) { completed++; reused++; continue; }
                    missing.Add((batch[i], EnhancedVectorText.ExtractForBake(batch[i])));
                    if (Stopwatch.GetElapsedTime(extractionStarted).TotalMilliseconds >= 1)
                    { await NextFrame(host, cancellation); extractionStarted = Stopwatch.GetTimestamp(); }
                }
                if (missing.Count != 0)
                {
                    long committed = await Task.Run(() =>
                    {
                        long written = 0;
                        foreach (var item in missing)
                        {
                            cancellation.ThrowIfCancellationRequested();
                            var masks = EnhancedVectorText.BuildMasks(item.Key, item.Alpha);
                            CheckSpace(context.Directory, bytesWritten + written);
                            // The next object has a strict 2MiB file bound; reserve it before writing.
                            if (bytesWritten + written + (2 << 20) > MaximumNewBytes)
                                throw new IOException("Glyph bake reached its bounded output budget");
                            written += EnhancedGlyphStore.Write(context, item.Key, masks);
                        }
                        return written;
                    }, cancellation);
                    bytesWritten += committed; completed += missing.Count; generated += missing.Count;
                }
                CheckHost(host, cancellation); Report();
                await NextFrame(host, cancellation);
            }
            return new Result(completed, keys.Count + titleCount, reused, generated, bytesWritten, Stopwatch.GetElapsedTime(started).TotalSeconds);
        }
        finally { Volatile.Write(ref running, 0); }
    }
}
