// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Original numbered-card type-7 sprite string; see the source/atlas receipt.
using Godot;
using System;
using System.Globalization;

public partial class OriginalSaveSlotNumber : Node2D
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

    public void SetNumber(int number)
    {
        if (number is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(number));
        if (atlas == null)
        {
            byte[] bytes = Wa2Resource.LoadFileBuffer("sys_01013.tga");
            using var image = new Image();
            if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok ||
                image.GetSize() != new Vector2I(192, 32))
                throw new System.IO.InvalidDataException("Original slot-number atlas unavailable");
            atlas = ImageTexture.CreateFromImage(image);
            vectorNumerals = new OriginalVectorNumerals(image);
        }
        // The original formats 1..99 as " %02d", and 100 as "%03d".
        // The leading space occupies one full sprite cell; no proportional
        // alignment, system font, or story-text origin compensation applies.
        text = number == 100 ? "100" : " " + number.ToString("D2", CultureInfo.InvariantCulture);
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
            if (text[column] == ' ') continue;
            int digit = text[column] - '0';
            DrawTextureRectRegion(atlas, new Rect2(column * 12, 0, 12, 16),
                new Rect2(digit * 12, 16, 12, 16));
        }
    }
}
