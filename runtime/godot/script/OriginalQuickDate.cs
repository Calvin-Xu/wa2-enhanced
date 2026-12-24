// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Original type-7 date sprite string; see the private source/atlas receipts.
using Godot;
using System;
using System.Globalization;

public partial class OriginalQuickDate : Node2D
{
    private Texture2D atlas;
    private OriginalVectorNumerals vectorNumerals;
    private string text = "";

    public override void _EnterTree()
    { EnhancedRuntime.Changed += QueueRedraw; EnhancedVectorText.FontsReady += QueueRedraw; }
    public override void _ExitTree()
    {
        EnhancedRuntime.Changed -= QueueRedraw;
        EnhancedVectorText.FontsReady -= QueueRedraw;
        vectorNumerals?.Dispose(); vectorNumerals = null;
    }

    public void SetDate(DateTime date, bool zeroPadYear = false)
    {
        if (atlas == null)
        {
            // UI sprites use their original pixels, independent of scene effects.
            byte[] bytes = Wa2Resource.LoadFileBuffer("sys_01013.tga");
            using var image = new Image();
            if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok ||
                image.GetSize() != new Vector2I(192, 32))
                throw new System.IO.InvalidDataException("Original date atlas unavailable");
            atlas = ImageTexture.CreateFromImage(image);
            vectorNumerals = new OriginalVectorNumerals(image);
        }
        // Original quick dates use %4d (spaces); numbered Base dates use %04d
        // (zeros). Keep the existing gameplay/quick callers' space policy.
        string year = date.Year.ToString(CultureInfo.InvariantCulture);
        text = (zeroPadYear ? year.PadLeft(4, '0') : year.PadLeft(4)) +
            date.ToString(" MM/dd HH:mm", CultureInfo.InvariantCulture);
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (atlas == null) return;
        if (vectorNumerals == null && EnhancedVectorText.Enabled)
        {
            using var image = atlas.GetImage();
            vectorNumerals = new OriginalVectorNumerals(image);
        }
        if (vectorNumerals?.TryDraw(this, text, Vector2.Zero, Colors.White) == true) return;
        for (int column = 0; column < text.Length; column++)
        {
            int code = text[column];
            if (code == 32) continue; // Space advances one cell without a draw.
            int index = code - 32;
            // This widget accepts only the invariant date domain, not scenario text.
            if (index < 0 || index >= 32) continue;
            DrawTextureRectRegion(atlas, new Rect2(column * 12, 0, 12, 16),
                new Rect2(index % 16 * 12, index / 16 * 16, 12, 16));
        }
    }
}
