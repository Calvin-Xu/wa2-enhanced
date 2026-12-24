// SPDX-License-Identifier: MIT
// Presentation-only continuous navigation for the Enhanced in-game readers.
using Godot;
using System;

internal static class BacklogScrollInput
{
    // Godot's macOS backend scales precise NSEvent scrolling deltas by 0.03
    // before producing a pan gesture. Keep the fine delta (including momentum)
    // rather than converting it to an entry index or a synthesized wheel step.
    // https://github.com/godotengine/godot/blob/4.5.1-stable/platform/macos/godot_content_view.mm#L817-L849
    private const double PanPixels = 1.0 / 0.03;

    public static bool OwnsWindow(InputEvent input, Window window) =>
        input is InputEventFromWindow from && from.WindowId == window.GetWindowId();

    public static bool TryMovement(InputEvent input, double pageSize, out double pixels)
    {
        pixels = 0;
        if (input is InputEventPanGesture pan && float.IsFinite(pan.Delta.Y))
            pixels = pan.Delta.Y * PanPixels;
        else if (input is InputEventMouseButton mouse && mouse.Pressed &&
            mouse.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
        {
            double factor = Math.Abs(mouse.Factor);
            if (!double.IsFinite(factor)) return false;
            pixels = (mouse.ButtonIndex == MouseButton.WheelUp ? -64 : 64) * (factor == 0 ? 1 : factor);
        }
        else if (input is InputEventKey key && key.Pressed)
        {
            pixels = key.Keycode switch {
                Key.Up => -42,
                Key.Down => 42,
                Key.Pageup => -Math.Max(42, pageSize - 42),
                Key.Pagedown => Math.Max(42, pageSize - 42),
                _ => 0
            };
        }
        return pixels != 0 && double.IsFinite(pixels);
    }
}
