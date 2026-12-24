// SPDX-License-Identifier: MIT
// Scene target resolution only. Original coordinates and neural cache format
// remain independent of the physical framebuffer dimensions.
using Godot;
using System;

public static class EnhancedRenderScale
{
    public const double Maximum = 4;
    public static bool IsSetting(double value) => double.IsFinite(value) &&
        (value == 0 || value >= 1 && value <= Maximum);

    public static double ReadSetting(Variant value)
    {
        if (value.VariantType is not (Variant.Type.Int or Variant.Type.Float)) return 0;
        double scale = value.AsDouble();
        return IsSetting(scale) ? scale : 0;
    }

    public static Transform2D ScreenTransform(CanvasItem presentationRoot) =>
        presentationRoot.GetViewport().GetScreenTransform() * presentationRoot.GetGlobalTransformWithCanvas();

    public static Vector2I Target(Vector2I logical, double setting, Transform2D toScreen)
    {
        if (logical.X <= 0 || logical.Y <= 0 || logical.X > 2048 || logical.Y > 2048)
            throw new ArgumentOutOfRangeException(nameof(logical));
        double scale = IsSetting(setting) ? setting : 0;
        if (scale == 0)
        {
            // This is the unmodified root scene control's explicit viewport-to-
            // screen mapping. CanvasItem.GetScreenTransform can omit Window
            // stretch when embedded subwindows are enabled. Never measure the compensated presenter
            // or multiply window pixels by the monitor's Retina scale again.
            scale = Math.Max(toScreen.X.Length(), toScreen.Y.Length());
            if (!double.IsFinite(scale) || scale <= 0) scale = 1;
            scale = Math.Clamp(scale, 1, Maximum);
        }
        // Round to physical pixels; ceiling float-derived 2.7 can spuriously
        // add a column to an exactly3456-wide display.
        return new Vector2I((int)Math.Round(logical.X * scale, MidpointRounding.AwayFromZero),
            (int)Math.Round(logical.Y * scale, MidpointRounding.AwayFromZero));
    }
}
