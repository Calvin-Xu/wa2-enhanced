// SPDX-License-Identifier: MIT
// Read the actual parser's visible glyph cells; never alter its text/layout.
using Godot;
using System;
using System.Text;

public partial class Wa2Label
{
    private BacklogEntry lookupEntry;
    public string EnhancedLookupFingerprint { get; private set; }
    public BacklogEntry EnhancedLookupEntry
    {
        get => lookupEntry;
        set { lookupEntry = value; EnhancedLookupFingerprint = value == null ? null : EnhancedMiningContext.RowFingerprint(value); }
    }
    public bool TryEnhancedLookupAt(Vector2 viewportPoint, out string text, out int index)
    {
        text = ""; index = -1;
        if (!IsVisibleInTree() || Modulate.A <= 0.01f) return false;
        // InputEventMouse.Position already belongs to this Window viewport.
        // Mixing Window and CanvasItem screen transforms breaks fullscreen.
        var local = GetGlobalTransformWithCanvas().AffineInverse() * viewportPoint;
        var body = new StringBuilder();
        foreach (var glyph in _renderDatas)
        {
            if (glyph.Ruby || glyph.Alpha < 0.1f || glyph.UnicodeCodepoint is not int code || !Rune.IsValid(code)) continue;
            string character = char.ConvertFromUtf32(code);
            bool half = glyph.SourceUnit?.HalfWidth ?? (code >= 0x20 && code <= 0x7e || code >= 0xff71 && code <= 0xff9d);
            var cell = new Rect2(glyph.X, glyph.Y, Math.Max(1, half ? glyph.Size / 2f : glyph.Size), Math.Max(1, glyph.Size));
            if (index < 0 && cell.HasPoint(local)) index = body.Length;
            body.Append(character);
        }
        text = body.ToString();
        return index >= 0 && index < text.Length;
    }
}
