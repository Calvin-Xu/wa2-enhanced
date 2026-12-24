// SPDX-License-Identifier: MIT
// Independently drawn, filled turquoise Enhanced actions. Original game
// controls and artwork are not changed; no third-party icon set is used.
using Godot;
using System;
using System.Collections.Generic;

public static class EnhancedFeatureIcons
{
    private static readonly Dictionary<string, string> paths = new()
    {
        ["route"] = "<path d='M10 2h4v5h-4ZM2 17h5v5H2ZM10 17h4v5h-4ZM17 17h5v5h-5ZM11 7h2v4h7v6h-2v-4h-5v4h-2v-4H6v4H4v-6h7Z'/>",
        ["settings"] = "<path d='M19.46 9.72 21.45 10.33 21.45 13.67 19.46 14.28 18.89 15.66 19.86 17.51 17.51 19.86 15.66 18.89 14.28 19.46 13.67 21.45 10.33 21.45 9.72 19.46 8.34 18.89 6.49 19.86 4.14 17.51 5.11 15.66 4.54 14.28 2.55 13.67 2.55 10.33 4.54 9.72 5.11 8.34 4.14 6.49 6.49 4.14 8.34 5.11 9.72 4.54 10.33 2.55 13.67 2.55 14.28 4.54 15.66 5.11 17.51 4.14 19.86 6.49 18.89 8.34Z M15.5 12a3.5 3.5 0 1 0-7 0 3.5 3.5 0 1 0 7 0Z'/>",
        ["down"] = "<path d='M10 3.5h4v10.2l4.1-4.1 2.8 2.8L12 21.3l-8.9-8.9 2.8-2.8 4.1 4.1Z'/>",
        ["history"] = "<path d='M5 3.5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2h-7l-5.5 4v-4H5a2 2 0 0 1-2-2v-10a2 2 0 0 1 2-2Z M6.5 7.5v2h11v-2Z M6.5 11.5v2h8v-2Z'/>",
        ["switch"] = "<path d='M3 5.5h12V2l6 5-6 5V8.5H3Z M21 15.5H9V12l-6 5 6 5v-3.5h12Z'/>",
        ["word"] = "<path d='M2.5 8.5h4L12 4v16l-5.5-4.5h-4Z M15 7.3a6.2 6.2 0 0 1 0 9.4l-1.3-1.5a4.2 4.2 0 0 0 0-6.4Z M18 4a10.5 10.5 0 0 1 0 16l-1.3-1.5a8.5 8.5 0 0 0 0-13Z'/>",
        ["entry"] = "<path d='M6 3.8a1 1 0 0 1 1.5-.85l13 8.2a1 1 0 0 1 0 1.7l-13 8.2A1 1 0 0 1 6 20.2Z'/>",
        ["stop"] = "<rect x='4.5' y='4.5' width='15' height='15' rx='1.5'/>",
        ["more"] = "<circle cx='4.5' cy='12' r='2'/><circle cx='12' cy='12' r='2'/><circle cx='19.5' cy='12' r='2'/>",
        ["search"] = "<path d='M17.2 14.5 22 19.3 19.3 22l-4.8-4.8a8 8 0 1 1 2.7-2.7Z M15 10a5 5 0 1 0-10 0 5 5 0 1 0 10 0Z'/>",
        ["close"] = "<path d='m4 6.5 2.5-2.5 5.5 5.5L17.5 4 20 6.5 14.5 12l5.5 5.5-2.5 2.5-5.5-5.5L6.5 20 4 17.5 9.5 12Z'/>",
        ["add"] = "<path d='M10 3h4v7h7v4h-7v7h-4v-7H3v-4h7Z'/>",
        ["done"] = "<path d='m2.5 12.5 3-3 4 4 9-9 3 3-12 12Z'/>",
        ["error"] = "<path d='M21.5 12a9.5 9.5 0 1 1-19 0 9.5 9.5 0 1 1 19 0Z M10.5 6v7h3V6Z M10.5 15.5v3h3v-3Z'/>",
    };

    // Reused styles are immutable after creation. Font/theme refreshes reuse
    // the same small padding-keyed set rather than allocating new resources.
    private static readonly Dictionary<(int X, int Y), (StyleBoxEmpty Clear, StyleBoxFlat Focus)> buttonStyles = new();

    public static IEnumerable<string> Names => paths.Keys;

    public static string Svg(string name, int rasterPixels = 72)
    {
        if (!paths.TryGetValue(name, out string path))
            throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown Enhanced action icon");
        if (rasterPixels < 1 || rasterPixels > 576)
            throw new ArgumentOutOfRangeException(nameof(rasterPixels));
        // Original Base sys_00010 settings row0: modal opaque cyan A2E6EC,
        // cyan edge 20A6C3. The narrow outer edge uses the row40 shadow395968
        // to retain contrast on white panels. Row40 itself is white/blue-gray,
        // not the turquoise normal state. No game pixels are copied here.
        // Even-odd holes retain transparent counters in gears/search/history.
        return $"<svg xmlns='http://www.w3.org/2000/svg' width='{rasterPixels}' height='{rasterPixels}' viewBox='0 0 24 24'>" +
            $"<g fill='#A2E6EC' fill-rule='evenodd' stroke='#395968' stroke-width='.95' stroke-linejoin='round'>{path}</g>" +
            $"<g fill='#A2E6EC' fill-rule='evenodd' stroke='#20A6C3' stroke-width='.5' stroke-linejoin='round'>{path}</g></svg>";
    }

    public static void ApplyIconButton(Button button, int paddingX = 6, int paddingY = 6)
    {
        if (!GodotObject.IsInstanceValid(button)) return;
        var key = (Math.Clamp(paddingX, 0, 128), Math.Clamp(paddingY, 0, 128));
        if (!buttonStyles.TryGetValue(key, out var style))
        {
            var clear = new StyleBoxEmpty {
                ContentMarginLeft = key.Item1, ContentMarginRight = key.Item1,
                ContentMarginTop = key.Item2, ContentMarginBottom = key.Item2
            };
            var focus = new StyleBoxFlat {
                BgColor = Colors.Transparent, BorderColor = new Color("20A6C3"),
                BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
                CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4, CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
                ContentMarginLeft = key.Item1, ContentMarginRight = key.Item1,
                ContentMarginTop = key.Item2, ContentMarginBottom = key.Item2
            };
            buttonStyles[key] = style = (clear, focus);
        }
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
            button.AddThemeStyleboxOverride(state, style.Clear);
        button.AddThemeStyleboxOverride("focus", style.Focus);
        button.AddThemeColorOverride("icon_normal_color", Colors.White);
        button.AddThemeColorOverride("icon_hover_color", new Color(1.15f, 1.15f, 1.15f));
        button.AddThemeColorOverride("icon_pressed_color", new Color(.8f, .8f, .8f));
        button.AddThemeColorOverride("icon_hover_pressed_color", new Color(.8f, .8f, .8f));
        button.AddThemeColorOverride("icon_focus_color", Colors.White);
        button.AddThemeColorOverride("icon_disabled_color", new Color(1, 1, 1, .38f));
        // Leave the existing hit area, icon width, tooltip, text/font and focus
        // policy untouched. All states have equal margins, so hovering cannot
        // change layout; the transparent outline retains visible focus.
    }

    public static ImageTexture Create(string name, int rasterPixels = 72)
    {
        using var image = new Image();
        if (image.LoadSvgFromString(Svg(name, rasterPixels)) != Error.Ok)
            throw new InvalidOperationException("Enhanced action icon could not be rendered");
        return ImageTexture.CreateFromImage(image);
    }
}
