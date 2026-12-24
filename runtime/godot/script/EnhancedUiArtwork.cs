// SPDX-License-Identifier: MIT
// Logical-size-preserving presentation adapter. Eligibility and inference belong
// to EnhancedArtwork; this file never reads assets, runs workers, or changes UI
// layout. AtlasTexture retains its native region/margin/hover-state behaviour.
using Godot;
using System;
using System.Collections.Generic;

public static class EnhancedUiArtwork
{
    // Texture contains an enhanced rendering of SourceRegion in ORIGINAL leaf
    // pixels. Returning a whole-resource binding also serves moving gallery pans;
    // atlas buttons can instead return an isolated cell without neighbouring art.
    public readonly record struct Region(Texture2D Texture, Rect2I SourceRegion);
    public static Func<Texture2D, Rect2I, Region?> ResolveRegion { get; set; }
    // Optional scheduling observations only. The resolver still owns policy,
    // cache identity and presentation. A canvas identifies its weak UI owner;
    // the host canonicalizes atlas requests before recording interest.
    public static Action<CanvasItem> RegisterOwner { get; set; }
    public static Action<Rid, Texture2D, Rect2I> ObservedDraw { get; set; }

    private static readonly Dictionary<ulong, WeakReference<EnhancedUiArtworkTexture>> wrappers = new();
    private static readonly Dictionary<ulong, WeakReference<AtlasTexture>> atlases = new();
    private static readonly Dictionary<ulong, WeakReference<CanvasItem>> drawers = new();
    private static readonly HashSet<string> warnings = new();
    private const int MaxAtlasDepth = 16, MaxTiles = 4096;

    // Call only for policy-qualified visible art. Dedicated glyph atlases,
    // movies, transition masks, LUTs and other data textures are not candidates.
    // The ORIGINAL objects/bytes and TextureButton click masks stay authoritative.
    public static Texture2D Wrap(Texture2D original) => Wrap(original, 0);
    private static Texture2D Wrap(Texture2D original, int depth)
    {
        if (!Live(original) || original is EnhancedUiArtworkTexture || depth >= MaxAtlasDepth) return original;
        if (original is AtlasTexture atlas)
        {
            // Keep the SAME AtlasTexture object: callers may change its region
            // on hover or page changes and may require its concrete native type.
            // Godot applies its own clipping/margins before forwarding a draw to
            // this wrapped leaf, so no copy of those layout rules is necessary.
            Texture2D next = Wrap(atlas.Atlas, depth + 1);
            if (!ReferenceEquals(next, atlas.Atlas)) atlas.Atlas = next;
            ulong atlasIdentity = atlas.GetInstanceId();
            if (!atlases.TryGetValue(atlasIdentity, out var tracked) || !tracked.TryGetTarget(out var prior) || !Live(prior))
            {
                if (atlases.Count >= 1024) Prune(atlases);
                atlases[atlasIdentity] = new(atlas);
            }
            return atlas;
        }
        ulong identity = original.GetInstanceId();
        if (wrappers.TryGetValue(identity, out var reference) && reference.TryGetTarget(out var current) && Live(current))
            return current;
        if (wrappers.Count >= 1024) Prune(wrappers);
        var wrapped = new EnhancedUiArtworkTexture();
        wrapped.SetOriginal(original);
        wrappers[identity] = new(wrapped);
        return wrapped;
    }

    // Call this before GetImage()/registration. A logical wrapper deliberately
    // exposes the original RID to non-drawing consumers, never an inference RID.
    public static Texture2D Original(Texture2D texture) => texture is EnhancedUiArtworkTexture wrapped ? wrapped.Original : texture;

    // Root calls after an upload, model/scale/format preference change, or cache
    // invalidation. Weak references cannot keep abandoned UI/resources alive.
    public static void Invalidate()
    {
        var active = new List<EnhancedUiArtworkTexture>();
        foreach (var reference in wrappers.Values)
            if (reference.TryGetTarget(out var texture) && Live(texture)) active.Add(texture);
        foreach (var texture in active) texture.Refresh();
        // Godot's AtlasTexture only forwards Changed automatically from another
        // AtlasTexture, so explicitly notify wrappers' native atlas owners too.
        var activeAtlases = new List<AtlasTexture>();
        foreach (var reference in atlases.Values)
            if (reference.TryGetTarget(out var atlas) && Live(atlas)) activeAtlases.Add(atlas);
        foreach (var atlas in activeAtlases) atlas.EmitChanged();
        var activeDrawers = new List<CanvasItem>();
        foreach (var reference in drawers.Values)
            if (reference.TryGetTarget(out var drawer) && Live(drawer)) activeDrawers.Add(drawer);
        foreach (var drawer in activeDrawers) drawer.QueueRedraw();
        Prune(wrappers); Prune(atlases); Prune(drawers);
    }

    public static void DrawRect(CanvasItem owner, Texture2D original, Rect2 destination,
        bool tile = false, Color? modulate = null, bool transpose = false)
    {
        if (!Live(owner) || !Live(original)) return;
        Track(owner);
        if (original is AtlasTexture or EnhancedUiArtworkTexture)
        { Wrap(original).DrawRect(owner.GetCanvasItem(), destination, tile, modulate ?? Colors.White, transpose); return; }
        Color tint = modulate ?? Colors.White;
        bool drawn = tile ? DrawTiled(owner.GetCanvasItem(), original, destination, tint, transpose) :
            DrawResolved(owner.GetCanvasItem(), original, destination, new Rect2(Vector2.Zero, original.GetSize()), tint, transpose, true);
        if (!drawn) original.DrawRect(owner.GetCanvasItem(), destination, tile, tint, transpose);
    }

    public static void DrawRegion(CanvasItem owner, Texture2D original, Rect2 destination, Rect2 source,
        Color? modulate = null, bool transpose = false, bool clipUv = true)
    {
        if (!Live(owner) || !Live(original)) return;
        Track(owner);
        if (original is AtlasTexture or EnhancedUiArtworkTexture)
        { Wrap(original).DrawRectRegion(owner.GetCanvasItem(), destination, source, modulate ?? Colors.White, transpose, clipUv); return; }
        Color tint = modulate ?? Colors.White;
        if (!DrawResolved(owner.GetCanvasItem(), original, destination, source, tint, transpose, clipUv))
            original.DrawRectRegion(owner.GetCanvasItem(), destination, source, tint, transpose, clipUv);
    }

    private static void Track(CanvasItem owner)
    {
        // A new artwork host can attach while these weak drawer entries remain.
        // Registration must therefore also run for an already known drawer.
        RegisterOwner?.Invoke(owner);
        ulong identity = owner.GetInstanceId();
        if (drawers.ContainsKey(identity)) return;
        if (drawers.Count >= 1024) Prune(drawers);
        drawers[identity] = new(owner);
    }

    internal static bool DrawResolved(Rid canvas, Texture2D original, Rect2 destination, Rect2 source,
        Color modulate, bool transpose, bool clipUv)
    {
        if (!Enabled || !TryRequest(original, source, out var request)) return false;
        Region? binding;
        try
        {
            ObservedDraw?.Invoke(canvas, original, request);
            binding = ResolveRegion(original, request);
        }
        catch (Exception failure)
        {
            // An optional presentation callback must not break the original UI.
            string name = failure.GetType().Name;
            if (warnings.Count < 16 && warnings.Add(name)) GD.PushWarning("Enhanced UI artwork fallback: " + name);
            return false;
        }
        if (binding is not Region ready || !TryMapRegion(new Vector2I(original.GetWidth(), original.GetHeight()),
            source, ready, out var physicalSource)) return false;
        ready.Texture.DrawRectRegion(canvas, destination, physicalSource, modulate, transpose, clipUv);
        return true;
    }

    // Separate pure geometry from drawing for bounded actual-method checks.
    // No target rectangle, node scale, clipping owner, pivot or input is changed.
    public static bool TryMapRegion(Vector2I originalSize, Rect2 requested, Region ready, out Rect2 physicalSource)
    {
        physicalSource = default;
        if (!Valid(originalSize) || !FinitePositive(requested) || !Live(ready.Texture) ||
            ready.Texture is EnhancedUiArtworkTexture || !Valid(ready.SourceRegion.Size)) return false;
        Rect2I region = ready.SourceRegion;
        if (region.Position.X < 0 || region.Position.Y < 0 ||
            (long)region.Position.X + region.Size.X > originalSize.X ||
            (long)region.Position.Y + region.Size.Y > originalSize.Y ||
            requested.Position.X < region.Position.X || requested.Position.Y < region.Position.Y ||
            requested.End.X > region.End.X || requested.End.Y > region.End.Y) return false;
        int width = ready.Texture.GetWidth(), height = ready.Texture.GetHeight();
        if (width <= 0 || height <= 0 || width % region.Size.X != 0 || height % region.Size.Y != 0) return false;
        int scale = width / region.Size.X;
        if (scale is < 2 or > 4 || height / region.Size.Y != scale) return false;
        physicalSource = new Rect2((requested.Position - new Vector2(region.Position.X, region.Position.Y)) * scale,
            requested.Size * scale);
        return FinitePositive(physicalSource);
    }

    internal static bool DrawTiled(Rid canvas, Texture2D original, Rect2 destination, Color modulate, bool transpose)
    {
        // Keep the native path for unusual flipped/transposed tiling and for
        // huge repeat grids. Ordinary UI tiling uses its ORIGINAL pixel period.
        if (!Enabled || transpose || !FinitePositive(destination) || !Live(original)) return false;
        int width = original.GetWidth(), height = original.GetHeight();
        if (width <= 0 || height <= 0) return false;
        double cols = Math.Ceiling(destination.Size.X / width), rows = Math.Ceiling(destination.Size.Y / height);
        if (cols < 1 || rows < 1 || cols * rows > MaxTiles) return false;
        Rect2 whole = new(Vector2.Zero, new Vector2(width, height));
        Region? binding;
        try
        {
            var request = new Rect2I(0, 0, width, height);
            ObservedDraw?.Invoke(canvas, original, request);
            binding = ResolveRegion(original, request);
        }
        catch (Exception) { return false; }
        if (binding is not Region ready || !TryMapRegion(new Vector2I(width, height), whole, ready, out _)) return false;
        for (int row = 0; row < (int)rows; row++)
            for (int column = 0; column < (int)cols; column++)
            {
                var offset = new Vector2(column * (float)width, row * (float)height);
                var extent = new Vector2(Math.Min(width, destination.Size.X - offset.X),
                    Math.Min(height, destination.Size.Y - offset.Y));
                var source = new Rect2(Vector2.Zero, extent);
                if (!TryMapRegion(new Vector2I(width, height), source, ready, out var physical)) return false;
                ready.Texture.DrawRectRegion(canvas, new Rect2(destination.Position + offset, extent), physical, modulate, false, true);
            }
        return true;
    }

    private static bool Enabled => EnhancedRuntime.Enabled && EnhancedRuntime.NeuralArtwork && ResolveRegion != null;
    private static bool TryRequest(Texture2D original, Rect2 source, out Rect2I request)
    {
        request = default;
        if (!Live(original) || !FinitePositive(source)) return false;
        int width = original.GetWidth(), height = original.GetHeight();
        if (width <= 0 || height <= 0 || source.Position.X < 0 || source.Position.Y < 0 ||
            source.End.X > width || source.End.Y > height) return false;
        int left = (int)Math.Floor(source.Position.X), top = (int)Math.Floor(source.Position.Y);
        int right = (int)Math.Ceiling(source.End.X), bottom = (int)Math.Ceiling(source.End.Y);
        request = new Rect2I(left, top, right - left, bottom - top);
        return Valid(request.Size);
    }
    private static bool Valid(Vector2I size) => size.X > 0 && size.Y > 0;
    private static bool FinitePositive(Rect2 value) =>
        float.IsFinite(value.Position.X) && float.IsFinite(value.Position.Y) &&
        float.IsFinite(value.Size.X) && float.IsFinite(value.Size.Y) && value.Size.X > 0 && value.Size.Y > 0 &&
        float.IsFinite(value.End.X) && float.IsFinite(value.End.Y);
    private static bool Live(GodotObject value) => value != null && GodotObject.IsInstanceValid(value);
    private static void Prune<T>(Dictionary<ulong, WeakReference<T>> dictionary) where T : GodotObject
    {
        var expired = new List<ulong>();
        foreach (var pair in dictionary)
            if (!pair.Value.TryGetTarget(out var value) || !Live(value)) expired.Add(pair.Key);
        foreach (ulong identity in expired) dictionary.Remove(identity);
    }
}
