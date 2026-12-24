// SPDX-License-Identifier: MIT
// Read-only guide coverage. No VM execution, progress writes, or save publication.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public static class EnhancedRouteReadCoverage
{
    public const string ResourcePath = "res://data/route_read_coverage.json";
    public const int SystemLength = 0x26a000;
    public enum State { Unknown, Unread, Partial, Read }
    public sealed record Result(State State, int Read, int Total)
    {
        public string Label => State switch { State.Unread => "未読", State.Partial => "一部既読", State.Read => "既読", _ => "未確認" };
        public bool HasUnread => State is State.Unread or State.Partial;
    }
    public static readonly Result Unknown = new(State.Unknown, 0, 0);
    public sealed class ScriptMask
    {
        public string Component { get; set; }
        public string Script { get; set; }
        public int Slot { get; set; }
        public string BinaryHash { get; set; }
        public string TextHash { get; set; }
        public int[] ReadIds { get; set; } = Array.Empty<int>();
    }
    public sealed class SegmentScriptMask
    {
        public string Script { get; set; }
        public int[] ReadIds { get; set; } = Array.Empty<int>();
    }
    public sealed class SegmentMask
    {
        public string RouteId { get; set; }
        public int Index { get; set; }
        public string Variant { get; set; }
        public string SourceSiteId { get; set; }
        public string TargetSiteId { get; set; }
        public int? SelectedIndex { get; set; }
        public SegmentScriptMask[] Scripts { get; set; } = Array.Empty<SegmentScriptMask>();
    }
    public sealed class Document
    {
        public string Schema { get; set; }
        public string CatalogSha256 { get; set; }
        public string SlotTableSha256 { get; set; }
        public ScriptMask[] Scripts { get; set; } = Array.Empty<ScriptMask>();
        public SegmentMask[] Segments { get; set; } = Array.Empty<SegmentMask>();
    }

    public static Index Load(EnhancedRouteCatalog.Catalog catalog)
    {
        byte[] data = Godot.FileAccess.GetFileAsBytes(ResourcePath);
        byte[] catalogData = Godot.FileAccess.GetFileAsBytes(EnhancedRouteCatalog.ResourcePath);
        if (data == null || data.Length == 0 || data.Length > 2_000_000 || catalogData == null)
            throw new InvalidDataException("Read coverage resource extent");
        var doc = JsonSerializer.Deserialize<Document>(data) ?? throw new InvalidDataException("Read coverage resource");
        if (doc.Scripts == null || doc.Scripts.Any(s => s == null))
            throw new InvalidDataException("Read coverage script extent");
        string hash = Convert.ToHexString(SHA256.HashData(catalogData)).ToLowerInvariant();
        if (doc.CatalogSha256 != hash) throw new InvalidDataException("Read coverage catalog identity");
        // Exact original Base/Special read-slot table, independently recorded in
        // research/phase1/native-read-state.json. Bind the projected slots too:
        // merely copying the table's hash beside altered rows is insufficient.
        const string tableHash = "344237e3d15b8d5e3d1490d4a71f2a9063d7a1ae878b2bc572ce56ea106a3c50";
        const string projectedSlotsHash = "9f933f9fc3c926514ca9b46602f7d09b95c5bb01baff5f743e960774f05dc61d";
        string slots = string.Join("\n", doc.Scripts.OrderBy(s => s.Component, StringComparer.Ordinal)
            .ThenBy(s => s.Script, StringComparer.Ordinal).Select(s => s.Component + "/" + s.Script + "/" + s.Slot));
        if (doc.SlotTableSha256 != tableHash || Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(slots))).ToLowerInvariant() != projectedSlotsHash)
            throw new InvalidDataException("Read coverage slot identities");
        return new Index(catalog, doc);
    }

    public sealed class Index
    {
        private readonly Dictionary<string, ScriptMask> scripts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, SegmentMask> segments = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> routeChapters = new(StringComparer.Ordinal);
        private static string Key(string component, string script) => component + "/" + script;
        private static string SegmentKey(string route, int index, string variant) => route + "/" + index + "/" + variant;

        // Public for isolated synthetic controls. A live caller uses Load(),
        // which additionally binds the document to the packaged catalog bytes.
        public Index(EnhancedRouteCatalog.Catalog catalog, Document doc)
        {
            ArgumentNullException.ThrowIfNull(catalog); ArgumentNullException.ThrowIfNull(doc);
            if (doc.Schema != "wa2.route-read-coverage.v1" || doc.Scripts == null || doc.Segments == null ||
                doc.Scripts.Length != catalog.Scripts.Length || doc.Scripts.Length > 1024 || doc.Segments.Length > 1024)
                throw new InvalidDataException("Read coverage schema/extent");
            foreach (var source in doc.Scripts)
            {
                var expected = catalog.GetScript(source.Component, source.Script);
                if (source.Component is not ("base" or "special") || source.Slot is < -1 or >= 1024 ||
                    source.BinaryHash != expected.BinaryHash || source.TextHash != expected.TextHash ||
                    !scripts.TryAdd(Key(source.Component, source.Script), source))
                    throw new InvalidDataException("Read coverage script identity");
                ValidateIds(source.ReadIds);
            }
            foreach (var route in catalog.Routes) routeChapters.Add(route.Id, route.Chapter);
            foreach (var source in doc.Segments)
            {
                var route = catalog.GetRoute(source.RouteId);
                if (source.Index < 0 || source.Index >= route.Segments.Length ||
                    source.Variant is not ("first" or "earned"))
                    throw new InvalidDataException("Read coverage route variant");
                var expected = route.Segments[source.Index];
                if (source.SourceSiteId != expected.SourceSiteId || source.TargetSiteId != expected.TargetSiteId ||
                    source.SelectedIndex != expected.SelectedIndex || source.Scripts == null ||
                    !source.Scripts.Select(x => x.Script).SequenceEqual(expected.Scripts) ||
                    !segments.TryAdd(SegmentKey(source.RouteId, source.Index, source.Variant), source))
                    throw new InvalidDataException("Read coverage segment identity");
                foreach (var part in source.Scripts)
                {
                    ValidateIds(part.ReadIds);
                    var whole = scripts[Key(route.Component, part.Script)];
                    if (part.ReadIds.Except(whole.ReadIds).Any()) throw new InvalidDataException("Segment includes nonmessage IDs");
                }
            }
        }
        private static void ValidateIds(int[] ids)
        {
            if (ids == null || ids.Length > 4096) throw new InvalidDataException("Read coverage ID extent");
            int previous = -1;
            foreach (int id in ids)
            {
                if (id <= previous || id >= 4096) throw new InvalidDataException("Read coverage sorted unique ID range");
                previous = id;
            }
        }

        // null/short/missing profile means unknown, never an invented empty save.
        // Copy only the fixed read bitmap plus history selector. Caller owns any
        // I/O and can take this snapshot without flushing/changing the live SYS.
        public Snapshot ReadSnapshot(string component, byte[] systemBytes)
        {
            if (component is not ("base" or "special")) throw new ArgumentException("Unknown component", nameof(component));
            byte[] bitmap = systemBytes?.Length == SystemLength ? systemBytes.AsSpan(0, 0x80000).ToArray() : null;
            bool earnedCoda = bitmap != null && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(systemBytes.AsSpan(0x268480 + 4 * 4, 4)) != 0;
            bool earnedClosing = bitmap != null && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(systemBytes.AsSpan(0x268480 + 4 * 5, 4)) != 0;
            return new Snapshot(this, component, bitmap, earnedCoda, earnedClosing);
        }

        public sealed class Snapshot
        {
            private readonly Index index;
            private readonly string component;
            private readonly byte[] bitmap;
            private readonly bool earnedCoda, earnedClosing;
            internal Snapshot(Index index, string component, byte[] bitmap, bool earnedCoda, bool earnedClosing)
            { this.index=index; this.component=component; this.bitmap=bitmap; this.earnedCoda=earnedCoda; this.earnedClosing=earnedClosing; }

            private Result Count(ScriptMask script, int[] ids)
            {
                if (bitmap == null || script == null || script.Slot < 0 || ids.Length == 0) return Unknown;
                int read = 0;
                foreach (int id in ids)
                    if ((bitmap[script.Slot * 512 + id / 8] & (1 << (7 - id % 8))) != 0) read++;
                return new Result(read == 0 ? State.Unread : read == ids.Length ? State.Read : State.Partial, read, ids.Length);
            }
            public Result Script(string script)
                => index.scripts.TryGetValue(Key(component, script), out var mask) ? Count(mask, mask.ReadIds) : Unknown;
            private SegmentMask Find(string routeId, int segmentIndex)
            {
                if (component != "base" || !index.routeChapters.TryGetValue(routeId, out var chapter)) return null;
                bool earned = chapter == "Coda" ? earnedCoda : earnedClosing;
                index.segments.TryGetValue(SegmentKey(routeId, segmentIndex, earned ? "earned" : "first"), out var result);
                return result;
            }
            public Result SegmentScript(string routeId, int segmentIndex, string script)
            {
                var part = Find(routeId, segmentIndex)?.Scripts.SingleOrDefault(s => s.Script == script);
                return part != null && index.scripts.TryGetValue(Key(component, script), out var mask) ? Count(mask, part.ReadIds) : Unknown;
            }
            public Result Segment(string routeId, int segmentIndex)
            {
                var segment = Find(routeId, segmentIndex);
                if (segment == null || bitmap == null) return Unknown;
                // Empty boundary scripts add no dialogue to this edge. Exclude
                // them from the denominator rather than demanding fake read IDs.
                var parts = segment.Scripts.Where(s => s.ReadIds.Length > 0)
                    .Select(s => SegmentScript(routeId, segmentIndex, s.Script)).ToArray();
                return Combine(parts);
            }
        }
    }

    public static Result Combine(IEnumerable<Result> values)
    {
        var all = values?.ToArray() ?? Array.Empty<Result>();
        if (all.Length == 0) return Unknown;
        int read = all.Sum(x => x?.Read ?? 0), total = all.Sum(x => x?.Total ?? 0);
        if (all.Any(x => x == null || x.State == State.Unknown))
            return all.Any(x => x?.HasUnread == true) ? new Result(State.Partial, read, total) : Unknown;
        return new Result(read == 0 ? State.Unread : read == total ? State.Read : State.Partial, read, total);
    }
}
