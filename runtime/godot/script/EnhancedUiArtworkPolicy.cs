// SPDX-License-Identifier: MIT
// Public metadata only: classify visible UI art and ORIGINAL atlas rectangles.
// No unclassified texture, font/glyph sheet, movie, mask or LUT is admitted.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

public sealed class EnhancedUiArtworkPolicy
{
    public sealed class Asset
    {
        public string Name { get; }
        public string Kind { get; }
        public Vector2I Size { get; }
        public bool AllowRuntimeCrop { get; }
        // This sheet contains only the primary title lettering (normal/hover),
        // including ruby. Glows, logos and menu footers use other resources.
        public bool IsPrimaryTitleLettering => Name == "t0100.tga" &&
            (Size == new Vector2I(640, 640) || Size == new Vector2I(800, 1040));
        private readonly Rect2I[] regions;
        internal Asset(string name, string kind, Vector2I size, bool runtimeCrop, Rect2I[] regions)
        { Name = name; Kind = kind; Size = size; AllowRuntimeCrop = runtimeCrop; this.regions = regions; }
        public bool TryRegion(Rect2I requested, out Rect2I selected)
        {
            selected = default;
            if (!Within(requested, Size)) return false;
            if (Kind is "image" or "thumbnail") { selected = new Rect2I(Vector2I.Zero, Size); return true; }
            long area = long.MaxValue;
            foreach (Rect2I region in regions)
                if (Covers(region, requested) && (long)region.Size.X * region.Size.Y < area)
                { selected = region; area = (long)region.Size.X * region.Size.Y; }
            if (area != long.MaxValue) return true;
            if (!AllowRuntimeCrop) return false;
            selected = requested;
            return true;
        }
    }

    private readonly Dictionary<string, Asset> assets = new(StringComparer.Ordinal);
    private readonly HashSet<string> excluded = new(StringComparer.Ordinal);
    private const int MaxInputBytes = 16 << 20;
    private static readonly Regex NamePattern = new("\\A(?:sys_[0-9]{5}|t0[0-9]{3}|tv[0-9]{6}|vd[0-9]{2}|vd_title|bg_voicedrama)\\.tga\\z", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> FontSheets = new(StringComparer.Ordinal)
        { "page_01.tga", "page_02.tga", "sys_01013.tga", "sys_01015.tga" };

    public static EnhancedUiArtworkPolicy Load(string path = "res://EnhancedUiArtRegions.json")
    {
        using Godot.FileAccess file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read);
        if (file == null || file.GetLength() is 0 or > (512 << 10)) throw new InvalidDataException("UI artwork metadata unavailable or unbounded");
        return Parse(file.GetBuffer((long)file.GetLength()));
    }

    public static EnhancedUiArtworkPolicy Parse(byte[] json)
    {
        if (json == null || json.Length is 0 or > (512 << 10)) throw new InvalidDataException("UI artwork metadata extent");
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
        JsonElement root = document.RootElement;
        if (root.GetProperty("schema").GetString() != "wa2.enhanced-ui-art-regions.v1" ||
            root.GetProperty("crop_policy").GetString() != "original-rgba-crop-before-inference")
            throw new InvalidDataException("UI artwork metadata identity");
        var result = new EnhancedUiArtworkPolicy();
        JsonElement exclusions = root.GetProperty("excluded_fonts"), rows = root.GetProperty("assets");
        if (exclusions.GetArrayLength() != FontSheets.Count || rows.GetArrayLength() is 0 or > 4096) throw new InvalidDataException("UI artwork metadata roster");
        foreach (JsonElement value in exclusions.EnumerateArray())
        {
            string name = value.GetString();
            if (name == null || !FontSheets.Contains(name) || !result.excluded.Add(name))
                throw new InvalidDataException("UI artwork exclusion name");
        }
        foreach (string required in FontSheets)
            if (!result.excluded.Contains(required)) throw new InvalidDataException("UI glyph sheet exclusion missing");
        int totalRegions = 0;
        foreach (JsonElement row in rows.EnumerateArray())
        {
            string name = row.GetProperty("name").GetString(), kind = row.GetProperty("kind").GetString();
            Vector2I size = Size(row.GetProperty("size"));
            if (name == null || !NamePattern.IsMatch(name) || result.excluded.Contains(name) ||
                kind is not ("image" or "thumbnail" or "atlas") || !Valid(size)) throw new InvalidDataException("UI artwork asset identity");
            bool runtimeCrop = row.GetProperty("allow_runtime_crop").GetBoolean();
            if (!runtimeCrop) throw new InvalidDataException("UI artwork runtime crop policy mismatch");
            JsonElement sourceRegions = row.GetProperty("regions"), components = row.GetProperty("components");
            if (sourceRegions.GetArrayLength() > 4096 || components.GetArrayLength() is < 1 or > 2)
                throw new InvalidDataException("UI artwork asset extent");
            var rectangles = new List<Rect2I>(); var unique = new HashSet<Rect2I>();
            foreach (JsonElement value in sourceRegions.EnumerateArray())
            {
                if (value.GetArrayLength() != 4) throw new InvalidDataException("UI artwork rectangle shape");
                var region = new Rect2I(value[0].GetInt32(), value[1].GetInt32(), value[2].GetInt32(), value[3].GetInt32());
                if (!Within(region, size) || !unique.Add(region) || ++totalRegions > 20000)
                    throw new InvalidDataException("UI artwork rectangle bounds/duplicate");
                rectangles.Add(region);
            }
            if ((kind is "image" or "thumbnail") && !unique.Contains(new Rect2I(Vector2I.Zero, size)))
                throw new InvalidDataException("Whole artwork rectangle missing");
            if (rectangles.Count == 0 && (kind != "atlas" || !row.TryGetProperty("offline_layout", out var layout) ||
                layout.GetString() != "runtime-crops-only")) throw new InvalidDataException("UI unknown offline layout");
            if (kind == "thumbnail" && (!name.StartsWith("tv", StringComparison.Ordinal) || size != new Vector2I(256, 144)))
                throw new InvalidDataException("UI thumbnail identity/extent");
            var asset = new Asset(name, kind, size, runtimeCrop, rectangles.ToArray());
            var componentNames = new HashSet<string>();
            foreach (JsonElement value in components.EnumerateArray())
            {
                string component = value.GetString();
                if (component is not ("base" or "special") || !componentNames.Add(component) ||
                    !result.assets.TryAdd(Key(component, name), asset)) throw new InvalidDataException("UI artwork component identity");
            }
        }
        return result;
    }

    public bool TryAsset(string component, string name, Vector2I size, out Asset asset)
    {
        asset = null;
        if (component is not ("base" or "special") || name == null || name != name.ToLowerInvariant() || excluded.Contains(name) ||
            !assets.TryGetValue(Key(component, name), out var selected) || selected.Size != size) return false;
        asset = selected;
        return true;
    }
    private static string Key(string component, string name) => component + "|" + name;
    private static Vector2I Size(JsonElement value)
    {
        if (value.GetArrayLength() != 2) throw new InvalidDataException("UI artwork size shape");
        return new Vector2I(value[0].GetInt32(), value[1].GetInt32());
    }
    private static bool Valid(Vector2I size) => size.X > 0 && size.Y > 0 && size.X <= 8192 && size.Y <= 8192 &&
        (long)size.X * size.Y * 4 <= MaxInputBytes;
    private static bool Within(Rect2I region, Vector2I size) => Valid(region.Size) && region.Position.X >= 0 && region.Position.Y >= 0 &&
        (long)region.Position.X + region.Size.X <= size.X && (long)region.Position.Y + region.Size.Y <= size.Y;
    private static bool Covers(Rect2I outer, Rect2I inner) => inner.Position.X >= outer.Position.X && inner.Position.Y >= outer.Position.Y &&
        (long)inner.Position.X + inner.Size.X <= (long)outer.Position.X + outer.Size.X &&
        (long)inner.Position.Y + inner.Size.Y <= (long)outer.Position.Y + outer.Size.Y;
}
