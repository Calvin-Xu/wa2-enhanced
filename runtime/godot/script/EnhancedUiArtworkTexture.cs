// SPDX-License-Identifier: MIT
// A 2D draw adapter, not a replacement source resource. Original logical size,
// atlas coordinates, RID and alpha hit-test bitmap remain authoritative.
using Godot;
using System;

public partial class EnhancedUiArtworkTexture : Texture2D
{
    public Texture2D Original { get; private set; }
    private Bitmap originalAlpha;
    internal void SetOriginal(Texture2D value)
    {
        if (Original != null || value == null || value is EnhancedUiArtworkTexture || value is AtlasTexture)
            throw new ArgumentException("UI artwork adapter requires one original leaf texture");
        Original = value;
        ResourceName = value.ResourceName;
    }
    public override int _GetWidth() => Live ? Original.GetWidth() : 0;
    public override int _GetHeight() => Live ? Original.GetHeight() : 0;
    public override bool _HasAlpha() => Live && Original.HasAlpha();
    public override Rid _GetRid() => Live ? Original.GetRid() : default;
    private bool Live => Original != null && GodotObject.IsInstanceValid(Original);

    internal void Refresh()
    {
        // Neural/preferences invalidation does not change immutable source alpha.
        // Keep its small hit-test bitmap rather than reading it back repeatedly.
        EmitChanged();
    }
    public override bool _IsPixelOpaque(int x, int y)
    {
        if (!Live || !Original.HasAlpha()) return true;
        // Mirrors native ImageTexture's lazy alpha bitmap. This is a rare pixel
        // hit-test, never the draw hot path; inference pixels never define hits.
        if (originalAlpha == null)
        {
            using Image image = Original.GetImage();
            if (image != null && !image.IsEmpty())
            {
                originalAlpha = new Bitmap();
                originalAlpha.CreateFromImageAlpha(image);
            }
        }
        if (originalAlpha == null) return true;
        Vector2I size = originalAlpha.GetSize();
        int width = Original.GetWidth(), height = Original.GetHeight();
        if (size.X <= 0 || size.Y <= 0 || width <= 0 || height <= 0) return true;
        int px = (int)Math.Clamp((long)x * size.X / width, 0, size.X - 1);
        int py = (int)Math.Clamp((long)y * size.Y / height, 0, size.Y - 1);
        return originalAlpha.GetBitv(new Vector2I(px, py));
    }
    public override void _Draw(Rid canvas, Vector2 position, Color modulate, bool transpose)
    {
        if (!Live) return;
        var size = new Vector2(_GetWidth(), _GetHeight());
        if (!EnhancedUiArtwork.DrawResolved(canvas, Original, new Rect2(position, size), new Rect2(Vector2.Zero, size),
            modulate, transpose, true)) Original.Draw(canvas, position, modulate, transpose);
    }
    public override void _DrawRect(Rid canvas, Rect2 rect, bool tile, Color modulate, bool transpose)
    {
        if (!Live) return;
        bool drawn = tile ? EnhancedUiArtwork.DrawTiled(canvas, Original, rect, modulate, transpose) :
            EnhancedUiArtwork.DrawResolved(canvas, Original, rect, new Rect2(Vector2.Zero, Original.GetSize()), modulate, transpose, true);
        if (!drawn) Original.DrawRect(canvas, rect, tile, modulate, transpose);
    }
    public override void _DrawRectRegion(Rid canvas, Rect2 rect, Rect2 source, Color modulate, bool transpose, bool clipUv)
    {
        if (Live && !EnhancedUiArtwork.DrawResolved(canvas, Original, rect, source, modulate, transpose, clipUv))
            Original.DrawRectRegion(canvas, rect, source, modulate, transpose, clipUv);
    }
}
