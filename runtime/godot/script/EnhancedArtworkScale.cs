// SPDX-License-Identifier: MIT
// Generation resolution is independent of scene framebuffer resolution.
using Godot;
using System;

public static class EnhancedArtworkScale
{
    public static bool IsSetting(int scale) => scale is 2 or 3 or 4;
    public static int ReadSetting(Variant value) => value.VariantType == Variant.Type.Int &&
        value.AsInt64() is >= 2 and <= 4 ? value.AsInt32() : 2;
    public static int Native(string model) => model is "illustrationjanai-v1" or
        "illustrationjanai-v1-esrgan" or "ultrasharp-v2" or "ultrasharp-v2-lite" ? 4 : 2;
    public static int Effective(string model, int preference) => Math.Min(Native(model), IsSetting(preference) ? preference : 2);
}
