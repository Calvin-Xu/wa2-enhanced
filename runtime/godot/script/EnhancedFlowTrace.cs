// SPDX-License-Identifier: MIT
// Explicit isolated Debug tracing only. Conditional calls vanish from Release.
using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

public static class EnhancedFlowTrace
{
#if DEBUG
    private readonly record struct Entry(string Label, long Timestamp, int Thread,
        long Allocated, long ThreadAllocated, int Gen0, int Gen1, int Gen2);
    private static readonly Entry[] entries = new Entry[4096];
    private static bool enabled;
    private static int count, dropped;
    private static long origin, originUtc, markTicks, maximumMarkTicks;
    private static string output, profile;
#endif

    [Conditional("DEBUG")]
    public static void Configure(string profileRoot, string outputDirectory)
    {
#if DEBUG
        if (enabled || count != 0) throw new InvalidOperationException("Trace already configured");
        if (!OS.IsDebugBuild() || !Path.IsPathFullyQualified(profileRoot) || !Path.IsPathFullyQualified(outputDirectory))
            throw new InvalidOperationException("Explicit isolated Debug trace required");
        profile = Path.GetFullPath(profileRoot); output = Path.GetFullPath(outputDirectory);
        string owner = Path.GetDirectoryName(output);
        if (!output.Contains("/local/enhanced/diagnostics/", StringComparison.Ordinal) ||
            output != Path.Combine(owner, "observation") || profile != Path.Combine(owner, "profile"))
            throw new InvalidOperationException("Owned sibling profile/observation paths required");
        string[] arguments = OS.GetCmdlineUserArgs();
        bool explicitProfile = false;
        for (int i = 0; i + 1 < arguments.Length; i++)
            if (arguments[i] == "--profile-root" && Path.GetFullPath(arguments[i + 1]) == profile) explicitProfile = true;
        if (!explicitProfile || !Directory.Exists(profile) || !Directory.Exists(output))
            throw new InvalidOperationException("Existing explicit fixture profile required");
        foreach (string path in new[] { profile, output })
            for (var directory = new DirectoryInfo(path); directory != null; directory = directory.Parent)
                if (directory.LinkTarget != null) throw new InvalidOperationException("Linked trace path refused");
        if (System.IO.File.Exists(Path.Combine(output, "stages.json")))
            throw new InvalidOperationException("Fresh stage trace required");
        origin = Stopwatch.GetTimestamp(); originUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        enabled = true; Mark("trace.configured");
#endif
    }

    [Conditional("DEBUG")]
    public static void Mark(string label)
    {
#if DEBUG
        if (!enabled) return;
        long began = Stopwatch.GetTimestamp();
        // Instrumented sites are main-thread setup/UI/scene operations. A lock
        // also keeps future background marks/export from racing this fixed buffer.
        lock (entries)
        {
            if (!enabled) return;
            if (count == entries.Length) { dropped++; return; }
            entries[count++] = new Entry(label, began, System.Environment.CurrentManagedThreadId,
                GC.GetTotalAllocatedBytes(false), GC.GetAllocatedBytesForCurrentThread(),
                GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
            long elapsed = Stopwatch.GetTimestamp() - began;
            markTicks += elapsed; maximumMarkTicks = Math.Max(maximumMarkTicks, elapsed);
        }
#endif
    }

    [Conditional("DEBUG")]
    public static void Flush()
    {
#if DEBUG
        lock (entries)
        {
            if (!enabled) return;
            Mark("trace.finish"); enabled = false;
            // Serialize only after the probe freezes measurements. No per-mark
            // file I/O, stack walking, scene traversal, or image readback occurs.
            var rows = new object[count];
            for (int i = 0; i < count; i++)
            {
                Entry entry = entries[i];
                rows[i] = new { label = entry.Label, seconds = (entry.Timestamp - origin) / (double)Stopwatch.Frequency,
                    timestamp = entry.Timestamp, thread = entry.Thread, allocated_total = entry.Allocated,
                    allocated_thread = entry.ThreadAllocated, gc0 = entry.Gen0, gc1 = entry.Gen1, gc2 = entry.Gen2 };
            }
            System.IO.File.WriteAllText(Path.Combine(output, "stages.json"), JsonSerializer.Serialize(new {
                schema = "wa2.launch-flow-stage-trace.v1", profile, origin_timestamp = origin,
                origin_utc_milliseconds = originUtc, stopwatch_frequency = Stopwatch.Frequency,
                count, dropped, total_mark_ms = markTicks * 1000.0 / Stopwatch.Frequency,
                maximum_mark_ms = maximumMarkTicks * 1000.0 / Stopwatch.Frequency, events = rows,
                scope = "Explicit isolated Debug stage boundaries; elapsed spans include synchronous work and any named awaits. Release call sites are omitted."
            }));
        }
#endif
    }
}
