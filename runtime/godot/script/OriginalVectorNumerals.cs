// SPDX-License-Identifier: MIT
// Vector ink for the original fixed-cell date/slot widgets. Layout and the
// authored atlas's vertical colour ramp remain separate from glyph coverage.
using Godot;
using System;

public sealed class OriginalVectorNumerals : IDisposable
{
    private const int CellWidth = 12, CellHeight = 16;
    private readonly ImageTexture palette;
    private readonly Shader shader;
    private readonly ShaderMaterial material;
    private CanvasItem owner;

    public OriginalVectorNumerals(Image originalAtlas)
    {
        if (originalAtlas == null || originalAtlas.GetSize() != new Vector2I(192, 32))
            throw new ArgumentException("Original numeric atlas dimensions", nameof(originalAtlas));
        byte[] colours = SamplePalette(originalAtlas);
        if (colours == null) return; // Empty/unsupported ink retains the bitmap path.
        using var image = Image.CreateFromData(1, CellHeight, false, Image.Format.Rgba8, colours);
        palette = ImageTexture.CreateFromImage(image);
        shader = new Shader { Code = @"
shader_type canvas_item;
render_mode unshaded;
uniform sampler2D original_palette : filter_linear, repeat_disable;
uniform float original_top = 0.0;
varying float original_local_y;
void vertex() { original_local_y = VERTEX.y; }
void fragment() {
    // Only RGB is borrowed from the original atlas. Font coverage, caller
    // colour/alpha and CanvasItem modulation remain the normal font draw.
    float row = clamp(original_local_y - original_top, 0.5, 15.5);
    COLOR.rgb *= texture(original_palette, vec2(0.5, row / 16.0)).rgb;
}" };
        material = new ShaderMaterial { Shader = shader };
        material.SetShaderParameter("original_palette", palette);
    }

    private static byte[] SamplePalette(Image image)
    {
        // The twelve source glyphs share a vertical ramp. Prefer the most
        // opaque ink in each row so edge coverage/glow cannot darken it.
        // Original alpha chooses sample confidence only; it is never reused
        // as the vector glyph's alpha or used to clip its new descenders.
        const string glyphs = "0123456789/:";
        var rows = new Color[CellHeight];
        var present = new bool[CellHeight];
        bool any = false;
        for (int y = 0; y < CellHeight; y++)
        {
            float strongest = 0;
            var sum = Vector3.Zero;
            int count = 0;
            foreach (char glyph in glyphs)
            {
                int index = glyph - 32, left = index % 16 * CellWidth, top = index / 16 * CellHeight;
                for (int x = 0; x < CellWidth; x++)
                {
                    Color sample = image.GetPixel(left + x, top + y);
                    if (sample.A <= 0) continue;
                    if (sample.A > strongest + 0.5f / 255)
                    { strongest = sample.A; sum = Vector3.Zero; count = 0; }
                    if (sample.A >= strongest - 0.5f / 255)
                    { sum += new Vector3(sample.R, sample.G, sample.B); count++; }
                }
            }
            if (count == 0) continue;
            rows[y] = new Color(sum.X / count, sum.Y / count, sum.Z / count, 1);
            present[y] = any = true;
        }
        if (!any) return null;
        for (int y = 0; y < CellHeight; y++)
        {
            if (present[y]) continue;
            int above = y - 1, below = y + 1;
            while (above >= 0 && !present[above]) above--;
            while (below < CellHeight && !present[below]) below++;
            rows[y] = above < 0 ? rows[below] : below == CellHeight ? rows[above]
                : rows[above].Lerp(rows[below], (float)(y - above) / (below - above));
        }
        var bytes = new byte[CellHeight * 4];
        for (int y = 0; y < CellHeight; y++)
        {
            bytes[4 * y] = (byte)Math.Clamp((int)MathF.Round(rows[y].R * 255), 0, 255);
            bytes[4 * y + 1] = (byte)Math.Clamp((int)MathF.Round(rows[y].G * 255), 0, 255);
            bytes[4 * y + 2] = (byte)Math.Clamp((int)MathF.Round(rows[y].B * 255), 0, 255);
            bytes[4 * y + 3] = 255;
        }
        return bytes;
    }

    public bool TryDraw(CanvasItem target, string text, Vector2 position, Color colour)
    {
        if (!EnhancedVectorText.Enabled)
        { RestoreMaterial(); return false; }
        Font font = EnhancedVectorText.NumericFont;
        if (font == null || material == null ||
            !GodotObject.IsInstanceValid(font) || target.UseParentMaterial ||
            target.Material != null && target.Material != material || text == null || text.Length > 64)
        { RestoreMaterial(); return false; }
        // Validate the complete domain before submitting anything; unsupported
        // text must fall back as a whole rather than duplicate a drawn prefix.
        foreach (char glyph in text)
            if (glyph != ' ' && (!(glyph is >= '0' and <= '9' or '/' or ':') || !font.HasChar(glyph)))
            { RestoreMaterial(); return false; }
        if (owner != target) { RestoreMaterial(); owner = target; }
        target.Material = material;
        material.SetShaderParameter("original_top", position.Y);
        for (int column = 0; column < text.Length; column++)
            if (text[column] != ' ')
                font.DrawChar(target.GetCanvasItem(), position + new Vector2(column * CellWidth, CellHeight),
                    text[column], CellHeight, colour);
        // The shared vector font owns physical-resolution raster settings.
        // Never dispose it, change its metrics, kern, shear or stretch it here.
        return true;
    }

    private void RestoreMaterial()
    {
        if (owner != null && GodotObject.IsInstanceValid(owner) && owner.Material == material)
            owner.Material = null;
        owner = null;
    }

    public void Dispose()
    {
        RestoreMaterial();
        material?.Dispose(); shader?.Dispose(); palette?.Dispose();
    }
}
