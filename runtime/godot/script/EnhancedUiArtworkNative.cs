// SPDX-License-Identifier: MIT
// Native nine-patch widgets bypass Texture2D's managed draw virtuals. Give only
// those consumers independent high-resolution RIDs with ORIGINAL logical sizes.
// Call Refresh from _Process, never from a draw notification. Source textures,
// source styles, margins, control geometry and input remain authoritative.
using Godot;
using System;
using System.Collections.Generic;

public static class EnhancedUiArtworkNative
{
    private static readonly string[] IconNames = {
        "increment", "increment_highlight", "increment_pressed",
        "decrement", "decrement_highlight", "decrement_pressed"
    };
    private static readonly string[] StyleNames = {
        "scroll", "scroll_focus", "grabber", "grabber_highlight", "grabber_pressed"
    };
    private const int MaxOwners = 128, MaxViews = 64, MaxAtlasDepth = 16;
    private const long MaxViewBytes = 32L * 1024 * 1024;
    private static readonly Dictionary<ulong, OwnerState> owners = new();
    private static readonly Dictionary<ViewKey, View> views = new();
    private static readonly HashSet<ViewKey> rejectedReadbacks = new();
    private static readonly Queue<ViewKey> rejectedOrder = new();
    private static long viewBytes, sequence;
    private static int refreshCount;

    private sealed class OwnerState
    {
        public readonly WeakReference<Control> Owner;
        public readonly List<IconSlot> Icons = new();
        public readonly List<StyleSlot> Styles = new();
        public readonly TextureSlot[] Progress = { new(), new(), new() };
        public Action ThemeHandler;
        public bool ThemeDirty = true, Mutating, Enabled;
        public OwnerState(Control owner) { Owner = new(owner); }
    }
    private sealed class IconSlot
    {
        public string Name;
        public bool HadOverride;
        public Texture2D Original, Applied;
    }
    private sealed class StyleSlot
    {
        public string Name;
        public bool HadOverride;
        public StyleBox Original;
        public StyleBoxTexture Applied;
        public View View;
    }
    private sealed class TextureSlot
    {
        public Texture2D Original, Applied;
        public View View;
    }
    private readonly record struct ViewKey(ulong Leaf, Rect2I Requested,
        ulong Ready, Rect2I Binding, Vector2I PhysicalSize);
    private sealed class View
    {
        public ImageTexture Texture;
        public long Bytes, LastUse;
        public int Users;
    }

    // The callbacks retain EnhancedArtwork's asset eligibility and ready-cache
    // authority. An unready, unqualified or unsupported source stays original.
    public static void Refresh(Control owner, Func<Texture2D, Texture2D> wrap,
        Func<Texture2D, Rect2I, EnhancedUiArtwork.Region?> resolve)
    {
        if (!Live(owner) || owner is not (ScrollBar or TextureProgressBar)) return;
        if ((++refreshCount & 63) == 0) PruneOwners();
        ulong identity = owner.GetInstanceId();
        if (!owners.TryGetValue(identity, out var state))
        {
            if (owners.Count >= MaxOwners) PruneOwners();
            if (owners.Count >= MaxOwners) return;
            state = new(owner);
            if (owner is ScrollBar)
            {
                // No strong Control reference is captured by this subscription.
                OwnerState subscribed = state;
                state.ThemeHandler = () => { if (!subscribed.Mutating) subscribed.ThemeDirty = true; };
                owner.ThemeChanged += state.ThemeHandler;
            }
            owners.Add(identity, state);
        }
        bool enabled = EnhancedRuntime.Enabled && EnhancedRuntime.NeuralArtwork && resolve != null;
        if (!enabled)
        {
            Restore(owner, state);
            state.Enabled = false;
            TrimViews(0);
            return;
        }
        if (owner is ScrollBar scroll)
        {
            if (!state.Enabled || state.ThemeDirty) CaptureTheme(scroll, state);
            RefreshIcons(scroll, state, wrap);
            RefreshStyles(scroll, state, resolve);
        }
        if (owner is TextureProgressBar progress)
        {
            if (progress.NinePatchStretch) RefreshProgress(progress, state, resolve);
            else RestoreProgress(progress, state);
        }
        state.Enabled = true;
    }

    // Optional cache/model invalidation hook. Restore consumers before dropping
    // cache references. Do not Dispose a texture which a native widget may draw.
    public static void Invalidate()
    {
        foreach (var state in owners.Values)
            if (state.Owner.TryGetTarget(out var owner) && Live(owner))
            {
                Restore(owner, state);
                state.Enabled = false;
                state.ThemeDirty = true;
            }
        PruneOwners();
        TrimViews(0);
        rejectedReadbacks.Clear(); rejectedOrder.Clear();
    }

    private static void CaptureTheme(ScrollBar owner, OwnerState state)
    {
        RestoreTheme(owner, state);
        state.Icons.Clear(); state.Styles.Clear();
        foreach (string name in IconNames)
            if (owner.HasThemeIcon(name))
                state.Icons.Add(new IconSlot { Name = name, HadOverride = owner.HasThemeIconOverride(name),
                    Original = owner.GetThemeIcon(name) });
        foreach (string name in StyleNames)
            if (owner.HasThemeStylebox(name))
                state.Styles.Add(new StyleSlot { Name = name, HadOverride = owner.HasThemeStyleboxOverride(name),
                    Original = owner.GetThemeStylebox(name) });
        state.ThemeDirty = false;
    }

    private static void RefreshIcons(ScrollBar owner, OwnerState state, Func<Texture2D, Texture2D> wrap)
    {
        if (wrap == null) return;
        foreach (var slot in state.Icons)
        {
            Texture2D current = owner.GetThemeIcon(slot.Name);
            if (!Same(current, slot.Applied) && !Same(current, slot.Original))
            {
                // An external override wins. Never restore an older override
                // over a caller's independently changed resource.
                slot.Original = current; slot.HadOverride = owner.HasThemeIconOverride(slot.Name);
                slot.Applied = null;
            }
            Texture2D next;
            try { next = wrap(slot.Original); }
            catch (Exception) { next = slot.Original; }
            if (!Live(next) || Same(next, slot.Original))
            { RestoreIcon(owner, state, slot); continue; }
            if (Same(next, slot.Applied)) continue;
            Mutate(state, () => owner.AddThemeIconOverride(slot.Name, next));
            slot.Applied = next;
        }
    }

    private static void RefreshStyles(ScrollBar owner, OwnerState state,
        Func<Texture2D, Rect2I, EnhancedUiArtwork.Region?> resolve)
    {
        foreach (var slot in state.Styles)
        {
            StyleBox current = owner.GetThemeStylebox(slot.Name);
            if (!Same(current, slot.Applied) && !Same(current, slot.Original))
            {
                Release(ref slot.View);
                slot.Original = current; slot.HadOverride = owner.HasThemeStyleboxOverride(slot.Name);
                slot.Applied = null;
            }
            if (slot.Original is not StyleBoxTexture original || !Live(original.Texture) ||
                !TryStyleRegion(original, out var request))
            { RestoreStyle(owner, state, slot); continue; }
            View next = ResolveView(original.Texture, request, resolve);
            if (next == null) { RestoreStyle(owner, state, slot); continue; }
            if (ReferenceEquals(next, slot.View) && Live(slot.Applied)) continue;
            // Duplicate copies ALL content/texture/expand margins, axis stretch,
            // modulation and DrawCenter. Only the texture's private source space
            // is replaced; callers' original StyleBoxTexture remains immutable.
            StyleBoxTexture clone;
            try { clone = original.Duplicate() as StyleBoxTexture; }
            catch (Exception) { clone = null; }
            if (!Live(clone))
            { RestoreStyle(owner, state, slot); continue; }
            clone.Texture = next.Texture;
            clone.RegionRect = new Rect2(Vector2.Zero, new Vector2(request.Size.X, request.Size.Y));
            Mutate(state, () => owner.AddThemeStyleboxOverride(slot.Name, clone));
            Release(ref slot.View);
            next.Users++; slot.View = next; slot.Applied = clone;
        }
    }

    private static void RefreshProgress(TextureProgressBar owner, OwnerState state,
        Func<Texture2D, Rect2I, EnhancedUiArtwork.Region?> resolve)
    {
        for (int index = 0; index < state.Progress.Length; index++)
        {
            TextureSlot slot = state.Progress[index];
            Texture2D current = ProgressTexture(owner, index);
            if (!Live(slot.Applied) || !Same(current, slot.Applied))
            {
                Release(ref slot.View);
                slot.Original = current; slot.Applied = null;
            }
            Texture2D original = slot.Original;
            View next = Live(original) ? ResolveView(original,
                new Rect2I(0, 0, original.GetWidth(), original.GetHeight()), resolve) : null;
            if (next == null) { RestoreProgressTexture(owner, slot, index); continue; }
            if (ReferenceEquals(next, slot.View)) continue;
            SetProgressTexture(owner, index, next.Texture);
            Release(ref slot.View);
            next.Users++; slot.View = next; slot.Applied = next.Texture;
        }
    }

    private static bool TryStyleRegion(StyleBoxTexture style, out Rect2I region)
    {
        region = default;
        if (!Live(style.Texture)) return false;
        Rect2 requested = style.RegionRect;
        if (requested == new Rect2())
            requested = new Rect2(Vector2.Zero, style.Texture.GetSize());
        return TryIntegralRegion(requested, new Vector2I(style.Texture.GetWidth(), style.Texture.GetHeight()), out region);
    }

    private static View ResolveView(Texture2D source, Rect2I requested,
        Func<Texture2D, Rect2I, EnhancedUiArtwork.Region?> resolve)
    {
        if (!TryLeaf(source, requested, out var leaf, out var leafRequest)) return null;
        EnhancedUiArtwork.Region? candidate;
        try { candidate = resolve(leaf, leafRequest); }
        catch (Exception) { return null; }
        if (candidate is not EnhancedUiArtwork.Region ready ||
            !EnhancedUiArtwork.TryMapRegion(new Vector2I(leaf.GetWidth(), leaf.GetHeight()),
                new Rect2(leafRequest.Position.X, leafRequest.Position.Y, leafRequest.Size.X, leafRequest.Size.Y),
                ready, out var physical)) return null;
        Vector2I physicalSize = new(ready.Texture.GetWidth(), ready.Texture.GetHeight());
        if (!TryIntegralRegion(physical, physicalSize, out var crop)) return null;
        var key = new ViewKey(leaf.GetInstanceId(), leafRequest, ready.Texture.GetInstanceId(), ready.SourceRegion, physicalSize);
        if (views.TryGetValue(key, out var cached))
        {
            if (Live(cached.Texture)) { cached.LastUse = ++sequence; return cached; }
            views.Remove(key); viewBytes -= cached.Bytes;
        }
        if (rejectedReadbacks.Contains(key)) return null;
        long bytes = (long)crop.Size.X * crop.Size.Y * 4;
        // A full physical readback is also bounded; a tiny crop must not trigger
        // an unbounded readback of a giant atlas. The resolver can supply an
        // already isolated ready cell when a full atlas exceeds this bound.
        if (bytes <= 0 || bytes > MaxViewBytes ||
            (long)physicalSize.X * physicalSize.Y * 4 > MaxViewBytes) return null;
        TrimViews(bytes);
        if (views.Count >= MaxViews || viewBytes + bytes > MaxViewBytes) return null;
        try
        {
            using Image full = ready.Texture.GetImage();
            if (full == null || full.IsEmpty() || full.GetSize() != physicalSize || full.GetFormat() != Image.Format.Rgba8)
            { RejectReadback(key); return null; }
            using Image cell = full.GetRegion(crop);
            if (cell == null || cell.IsEmpty() || cell.GetSize() != crop.Size)
            { RejectReadback(key); return null; }
            ImageTexture view = ImageTexture.CreateFromImage(cell);
            if (!Live(view)) { RejectReadback(key); return null; }
            // Apply BEFORE any native draw. The RID's sampling extent is logical
            // while its allocation and textureSize() retain physical detail.
            // Never SetImage/Update this view after overriding its logical size.
            view.SetSizeOverride(requested.Size);
            if (view.GetWidth() != requested.Size.X || view.GetHeight() != requested.Size.Y)
            { RejectReadback(key); return null; }
            cached = new View { Texture = view, Bytes = bytes, LastUse = ++sequence };
            views[key] = cached; viewBytes += bytes;
            return cached;
        }
        catch (Exception) { RejectReadback(key); return null; }
    }

    // Flatten only ordinary, wholly in-bounds integer AtlasTexture regions with
    // zero margins. Unsupported clipping/margin semantics use the original path.
    private static bool TryLeaf(Texture2D source, Rect2I requested, out Texture2D leaf, out Rect2I region)
    {
        leaf = source; region = requested;
        if (!Live(leaf) || !Inside(region, new Vector2I(leaf.GetWidth(), leaf.GetHeight()))) return false;
        for (int depth = 0; depth < MaxAtlasDepth; depth++)
        {
            leaf = EnhancedUiArtwork.Original(leaf);
            if (!Live(leaf)) return false;
            if (leaf is not AtlasTexture atlas)
                return Inside(region, new Vector2I(leaf.GetWidth(), leaf.GetHeight()));
            if (!Live(atlas.Atlas) || atlas.Margin != new Rect2()) return false;
            Rect2 atlasRegion = atlas.Region;
            if (atlasRegion == new Rect2()) atlasRegion = new Rect2(Vector2.Zero, atlas.Atlas.GetSize());
            if (!TryIntegralRegion(atlasRegion, new Vector2I(atlas.Atlas.GetWidth(), atlas.Atlas.GetHeight()), out var crop) ||
                new Vector2I(atlas.GetWidth(), atlas.GetHeight()) != crop.Size || !Inside(region, crop.Size)) return false;
            region = new Rect2I(region.Position + crop.Position, region.Size);
            leaf = atlas.Atlas;
        }
        return false;
    }

    private static bool TryIntegralRegion(Rect2 value, Vector2I size, out Rect2I result)
    {
        result = default;
        if (!float.IsFinite(value.Position.X) || !float.IsFinite(value.Position.Y) ||
            !float.IsFinite(value.Size.X) || !float.IsFinite(value.Size.Y) ||
            value.Position.X < 0 || value.Position.Y < 0 || value.Size.X <= 0 || value.Size.Y <= 0 ||
            value.Position.X != MathF.Truncate(value.Position.X) || value.Position.Y != MathF.Truncate(value.Position.Y) ||
            value.Size.X != MathF.Truncate(value.Size.X) || value.Size.Y != MathF.Truncate(value.Size.Y) ||
            value.End.X > size.X || value.End.Y > size.Y) return false;
        result = new Rect2I((int)value.Position.X, (int)value.Position.Y, (int)value.Size.X, (int)value.Size.Y);
        return Inside(result, size);
    }
    private static bool Inside(Rect2I region, Vector2I size) => size.X > 0 && size.Y > 0 &&
        region.Position.X >= 0 && region.Position.Y >= 0 && region.Size.X > 0 && region.Size.Y > 0 &&
        (long)region.Position.X + region.Size.X <= size.X && (long)region.Position.Y + region.Size.Y <= size.Y;

    private static void Restore(Control owner, OwnerState state)
    {
        if (owner is ScrollBar scroll) RestoreTheme(scroll, state);
        if (owner is TextureProgressBar progress) RestoreProgress(progress, state);
    }
    private static void RestoreTheme(ScrollBar owner, OwnerState state)
    {
        foreach (var slot in state.Icons) RestoreIcon(owner, state, slot);
        foreach (var slot in state.Styles) RestoreStyle(owner, state, slot);
    }
    private static void RestoreIcon(ScrollBar owner, OwnerState state, IconSlot slot)
    {
        if (Live(slot.Applied) && Same(owner.GetThemeIcon(slot.Name), slot.Applied))
            Mutate(state, () => {
                if (slot.HadOverride && Live(slot.Original)) owner.AddThemeIconOverride(slot.Name, slot.Original);
                else owner.RemoveThemeIconOverride(slot.Name);
            });
        slot.Applied = null;
    }
    private static void RestoreStyle(ScrollBar owner, OwnerState state, StyleSlot slot)
    {
        if (Live(slot.Applied) && Same(owner.GetThemeStylebox(slot.Name), slot.Applied))
            Mutate(state, () => {
                if (slot.HadOverride && Live(slot.Original)) owner.AddThemeStyleboxOverride(slot.Name, slot.Original);
                else owner.RemoveThemeStyleboxOverride(slot.Name);
            });
        slot.Applied = null;
        Release(ref slot.View);
    }
    private static void RestoreProgress(TextureProgressBar owner, OwnerState state)
    {
        for (int index = 0; index < state.Progress.Length; index++) RestoreProgressTexture(owner, state.Progress[index], index);
    }
    private static void RestoreProgressTexture(TextureProgressBar owner, TextureSlot slot, int index)
    {
        if (Live(slot.Applied) && Same(ProgressTexture(owner, index), slot.Applied))
            SetProgressTexture(owner, index, slot.Original);
        slot.Applied = null;
        Release(ref slot.View);
    }
    private static Texture2D ProgressTexture(TextureProgressBar owner, int index) => index switch {
        0 => owner.TextureUnder, 1 => owner.TextureProgress, _ => owner.TextureOver
    };
    private static void SetProgressTexture(TextureProgressBar owner, int index, Texture2D texture)
    {
        switch (index) { case 0: owner.TextureUnder = texture; break;
            case 1: owner.TextureProgress = texture; break; default: owner.TextureOver = texture; break; }
    }
    private static void Mutate(OwnerState state, Action action)
    {
        state.Mutating = true;
        try { action(); }
        finally { state.Mutating = false; }
    }
    private static void Release(ref View view)
    {
        if (view != null) { view.Users--; view = null; }
    }
    private static void RejectReadback(ViewKey key)
    {
        // A ready upload is immutable for its instance identity. Remember a
        // failed conversion instead of reading the same GPU texture every frame.
        // A new upload identity or explicit Invalidate permits another attempt.
        if (!rejectedReadbacks.Add(key)) return;
        rejectedOrder.Enqueue(key);
        while (rejectedOrder.Count > 128) rejectedReadbacks.Remove(rejectedOrder.Dequeue());
    }
    private static void TrimViews(long requiredBytes)
    {
        // Active views are leased by slots. Evict only unleased cache entries,
        // dropping references rather than disposing native resources in use.
        while ((requiredBytes == 0 || views.Count >= MaxViews || viewBytes + requiredBytes > MaxViewBytes) && views.Count > 0)
        {
            ViewKey oldestKey = default; View oldest = null;
            foreach (var pair in views)
                if (pair.Value.Users == 0 && (oldest == null || pair.Value.LastUse < oldest.LastUse))
                { oldestKey = pair.Key; oldest = pair.Value; }
            if (oldest == null) break;
            views.Remove(oldestKey); viewBytes -= oldest.Bytes;
        }
    }
    private static void PruneOwners()
    {
        var expired = new List<ulong>();
        foreach (var pair in owners)
            if (!pair.Value.Owner.TryGetTarget(out var owner) || !Live(owner))
            {
                foreach (var slot in pair.Value.Styles) Release(ref slot.View);
                foreach (var slot in pair.Value.Progress) Release(ref slot.View);
                expired.Add(pair.Key);
            }
        foreach (ulong identity in expired) owners.Remove(identity);
        TrimViews(0);
    }
    private static bool Live(GodotObject value) => value != null && GodotObject.IsInstanceValid(value);
    private static bool Same(GodotObject first, GodotObject second) => ReferenceEquals(first, second) ||
        (Live(first) && Live(second) && first.GetInstanceId() == second.GetInstanceId());
}
