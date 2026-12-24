// SPDX-License-Identifier: MIT
// Enhanced-only native appearance. Original game controls keep their own UI.
using Godot;
using System;
using System.Collections.Generic;

public static class EnhancedUiTheme
{
    private sealed class Binding
    {
        public readonly WeakReference<Node> Owner;
        public ColorRect Background;
        public EnhancedNativeTitlebar Titlebar;
        public Binding(Node owner) { Owner = new WeakReference<Node>(owner); }
    }

    private static readonly Dictionary<ulong, Binding> bindings = new();
    private static readonly Dictionary<ulong, EnhancedThemeWatcher> watchers = new();
    private static readonly List<Resource> resources = new();
    private static Theme sharedTheme;
    private static bool initialized, dark;
    private static Color background, panel, foreground, secondary, accent, border;
    public static event Action Changed;

    public static bool IsDark { get { Ensure(); return dark; } }
    public static Color Background { get { Ensure(); return background; } }
    public static Color Panel { get { Ensure(); return panel; } }
    public static Color Text { get { Ensure(); return foreground; } }
    public static Color Secondary { get { Ensure(); return secondary; } }
    public static Color Accent { get { Ensure(); return accent; } }
    public static Color Border { get { Ensure(); return border; } }
    public static Texture2D ActionIcon(string name)
    { Ensure(); return sharedTheme.GetIcon(name, "EnhancedActions"); }

    public static void Apply(Control control) => Attach(control);
    public static void Attach(Control control)
    {
        if (!GodotObject.IsInstanceValid(control)) return;
        Ensure();
        control.Theme = sharedTheme;
        Register(control);
    }
    public static void Attach(Window window)
    {
        if (!GodotObject.IsInstanceValid(window)) return;
        Ensure();
        window.Theme = sharedTheme;
        var binding = Register(window);
        if (!GodotObject.IsInstanceValid(binding.Background))
        {
            var fill = binding.Background = new ColorRect {
                Name = "EnhancedSystemBackground", Color = background,
                MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = -100
            };
            fill.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            // Attach may be called from a child's ready while this Window is
            // still admitting that child. Defer the insertion through that
            // one busy-tree boundary; ZIndex keeps it behind existing controls.
            Callable.From(() => {
                if (!GodotObject.IsInstanceValid(window) || !GodotObject.IsInstanceValid(fill)) return;
                window.AddChild(fill);
                window.MoveChild(fill, 0);
            }).CallDeferred();
        }
    }

    // Companion windows reserve content padding beneath their native buttons.
    // Main-window chrome has its own helper and preserves the original canvas.
    public static void AttachTitlebar(Window window, MarginContainer content, int padding)
    {
        if (!GodotObject.IsInstanceValid(window) || !GodotObject.IsInstanceValid(content) ||
            !window.IsInsideTree() || window.IsEmbedded() ||
            !DisplayServer.HasFeature(DisplayServer.Feature.ExtendToTitle)) return;
        var binding = Register(window);
        if (GodotObject.IsInstanceValid(binding.Titlebar)) return;
        window.ExtendToTitle = true;
        binding.Titlebar = new EnhancedNativeTitlebar {
            Name = "EnhancedNativeTitlebar", OwnerWindow = window,
            ContentMargins = content, ContentPadding = Math.Max(0, padding),
            MouseFilter = Control.MouseFilterEnum.Stop, FocusMode = Control.FocusModeEnum.None
        };
        window.AddChild(binding.Titlebar);
    }

    private static Binding Register(Node owner)
    {
        ulong id = owner.GetInstanceId();
        if (bindings.TryGetValue(id, out var binding)) return binding;
        bindings[id] = binding = new Binding(owner);
        owner.TreeExiting += () => bindings.Remove(id);
        if (owner.IsInsideTree()) EnsureWatcher(owner);
        else owner.Ready += () => EnsureWatcher(owner);
        return binding;
    }
    private static void EnsureWatcher(Node owner)
    {
        if (!GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree()) return;
        Window root = owner.GetTree().Root;
        ulong id = root.GetInstanceId();
        if (watchers.TryGetValue(id, out var previous) && GodotObject.IsInstanceValid(previous)) return;
        var watcher = new EnhancedThemeWatcher { Name = "EnhancedSystemAppearance", ProcessMode = Node.ProcessModeEnum.Always };
        watchers[id] = watcher;
        watcher.TreeExiting += () => watchers.Remove(id);
        // Root may still be admitting a scene; never mutate its children in
        // the middle of another child's ready notification.
        root.CallDeferred(Node.MethodName.AddChild, watcher);
    }
    private static void Ensure()
    {
        if (!initialized) Refresh();
    }
    internal static void Poll()
    {
        bool nextDark = DisplayServer.IsDarkModeSupported() && DisplayServer.IsDarkMode();
        Color nextAccent = SystemAccent(nextDark);
        if (!initialized || nextDark != dark || !nextAccent.IsEqualApprox(accent)) Refresh();
    }
    private static Color SystemAccent(bool isDark)
    {
        Color selected = DisplayServer.GetAccentColor();
        // Unsupported display backends return transparent black. A real dark
        // or black system accent is retained when its alpha is nonzero.
        return selected.A > 0 ? new Color(selected, 1) : new Color(isDark ? "77b5ff" : "0066cc");
    }
    private static void Refresh()
    {
        dark = DisplayServer.IsDarkModeSupported() && DisplayServer.IsDarkMode();
        background = new Color(dark ? "202124" : "f5f5f7");
        panel = new Color(dark ? "2b2d31" : "ffffff");
        foreground = new Color(dark ? "f2f3f5" : "202124");
        secondary = new Color(dark ? "aeb2ba" : "60656f");
        border = new Color(dark ? "62656c" : "c3c7ce");
        accent = SystemAccent(dark);
        initialized = true;
        Theme oldTheme = sharedTheme;
        Resource[] oldResources = resources.ToArray(); resources.Clear();
        sharedTheme = BuildTheme();
        var stale = new List<ulong>();
        foreach (var pair in bindings)
        {
            if (!pair.Value.Owner.TryGetTarget(out var owner) || !GodotObject.IsInstanceValid(owner))
            { stale.Add(pair.Key); continue; }
            if (owner is Control control) control.Theme = sharedTheme;
            else if (owner is Window window) window.Theme = sharedTheme;
            if (GodotObject.IsInstanceValid(pair.Value.Background)) pair.Value.Background.Color = background;
        }
        foreach (ulong id in stale) bindings.Remove(id);
        Changed?.Invoke();
        oldTheme?.Dispose();
        foreach (var resource in oldResources) resource.Dispose();
    }

    private static T Own<T>(T resource) where T : Resource { resources.Add(resource); return resource; }
    private static StyleBoxFlat Box(Color fill, Color line, int radius = 6, int stroke = 1, int x = 10, int y = 7)
    {
        return Own(new StyleBoxFlat {
            BgColor = fill, BorderColor = line,
            BorderWidthLeft = stroke, BorderWidthRight = stroke, BorderWidthTop = stroke, BorderWidthBottom = stroke,
            CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius, CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
            ContentMarginLeft = x, ContentMarginRight = x, ContentMarginTop = y, ContentMarginBottom = y
        });
    }
    private static ImageTexture Svg(string body, int width = 24, int height = 24)
    {
        using var image = new Image();
        string svg = $"<svg xmlns='http://www.w3.org/2000/svg' width='{width}' height='{height}' viewBox='0 0 {width} {height}'>{body}</svg>";
        if (image.LoadSvgFromString(svg) != Error.Ok) throw new InvalidOperationException("Enhanced theme icon could not be rendered");
        return Own(ImageTexture.CreateFromImage(image));
    }
    private static string Html(Color color) => "#" + color.ToHtml(false);
    private static ImageTexture Check(bool selected, bool radio, bool disabled = false)
    {
        Color ink = disabled ? secondary.Lerp(panel, 0.45f) : foreground;
        string outer = radio
            ? $"<circle cx='12' cy='12' r='8' fill='{Html(panel)}' stroke='{Html(ink)}' stroke-width='1.5'/>"
            : $"<rect x='3.5' y='3.5' width='17' height='17' rx='4' fill='{Html(panel)}' stroke='{Html(ink)}' stroke-width='1.5'/>";
        if (selected) outer += radio
            ? $"<circle cx='12' cy='12' r='4' fill='{Html(ink)}'/>"
            : $"<path d='M7 12l3.4 3.5L17 8.5' fill='none' stroke='{Html(ink)}' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'/>";
        return Svg(outer);
    }
    private static ImageTexture Switch(bool selected, bool disabled)
    {
        Color track = selected ? accent : border;
        if (disabled) track = track.Lerp(panel, 0.55f);
        Color thumb = dark && !selected ? foreground : Colors.White;
        string svg = $"<rect x='1' y='2' width='42' height='22' rx='11' fill='{Html(track)}'/>" +
            $"<circle cx='{(selected ? 32 : 12)}' cy='13' r='8.5' fill='{Html(thumb)}'/>";
        return Svg(svg, 44, 26);
    }
    private static ImageTexture Arrow(string direction, Color color)
    {
        string points = direction switch { "up" => "6,15 12,9 18,15", "left" => "15,6 9,12 15,18", "right" => "9,6 15,12 9,18", _ => "6,9 12,15 18,9" };
        return Svg($"<polyline points='{points}' fill='none' stroke='{Html(color)}' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'/>");
    }

    private static StyleBoxFlat ScrollThumb(bool vertical, Color color)
    {
        // The native ScrollBar retains an 8px drag target; negative expansion
        // draws a 6px rounded thumb inside it. Along-axis content margins keep
        // the shortest grabber usable without adding visible arrow buttons.
        return Own(new StyleBoxFlat {
            BgColor = color, BorderColor = Colors.Transparent,
            CornerRadiusTopLeft = 3, CornerRadiusTopRight = 3,
            CornerRadiusBottomLeft = 3, CornerRadiusBottomRight = 3,
            ContentMarginLeft = vertical ? 4 : 10, ContentMarginRight = vertical ? 4 : 10,
            ContentMarginTop = vertical ? 10 : 4, ContentMarginBottom = vertical ? 10 : 4,
            ExpandMarginLeft = vertical ? -1 : 0, ExpandMarginRight = vertical ? -1 : 0,
            ExpandMarginTop = vertical ? 0 : -1, ExpandMarginBottom = vertical ? 0 : -1
        });
    }

    private static Theme BuildTheme()
    {
        var theme = new Theme {
            DefaultFont = Own(EnhancedCompanionFont.CreateDefaultFont(true)),
            DefaultFontSize = 20
        };
        Color hover = panel.Lerp(accent, dark ? 0.19f : 0.09f);
        Color pressed = panel.Lerp(accent, dark ? 0.31f : 0.17f);
        Color disabled = panel.Lerp(background, 0.6f);
        Color disabledText = secondary.Lerp(panel, 0.30f);
        foreach (string type in new[] { "Button", "OptionButton", "CheckButton", "CheckBox", "MenuButton" })
        {
            theme.SetStylebox("normal", type, Box(panel, border));
            theme.SetStylebox("hover", type, Box(hover, accent));
            theme.SetStylebox("pressed", type, Box(pressed, accent));
            theme.SetStylebox("hover_pressed", type, Box(pressed, accent));
            theme.SetStylebox("disabled", type, Box(disabled, border.Lerp(panel, 0.5f)));
            theme.SetStylebox("focus", type, Box(Colors.Transparent, accent, 6, 2));
            foreach (string key in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_hover_pressed_color", "font_focus_color", "icon_normal_color", "icon_hover_color", "icon_pressed_color", "icon_focus_color" })
                theme.SetColor(key, type, foreground);
            theme.SetColor("font_disabled_color", type, disabledText);
            theme.SetColor("icon_disabled_color", type, disabledText);
            theme.SetColor("font_outline_color", type, Colors.Transparent);
            theme.SetConstant("outline_size", type, 0);
            theme.SetConstant("h_separation", type, 8);
        }
        foreach (string type in new[] { "CheckButton", "CheckBox" })
        {
            // Check controls rely on icons even when no label is supplied.
            // Do not inherit Godot's dark-theme white glyphs on a light panel.
            theme.SetStylebox("normal", type, Box(Colors.Transparent, Colors.Transparent, 6, 0, 4, 5));
            theme.SetStylebox("hover", type, Box(hover, Colors.Transparent, 6, 0, 4, 5));
            theme.SetStylebox("pressed", type, Box(pressed, Colors.Transparent, 6, 0, 4, 5));
            // Button sizes are measured from normal. Inheriting the generic
            // hover_pressed 10px padding leaves less room inside that same
            // width than the 4px normal padding and clips the last CJK glyph.
            theme.SetStylebox("hover_pressed", type, Box(pressed, Colors.Transparent, 6, 0, 4, 5));
            theme.SetStylebox("disabled", type, Box(Colors.Transparent, Colors.Transparent, 6, 0, 4, 5));
            theme.SetStylebox("focus", type, Box(Colors.Transparent, accent, 6, 2, 4, 5));
            foreach (string key in new[] { "icon_normal_color", "icon_hover_color", "icon_pressed_color", "icon_focus_color", "icon_disabled_color" })
                theme.SetColor(key, type, Colors.White); // SVG already contains its palette colors.
            theme.SetIcon("checked", type, type == "CheckButton" ? Switch(true, false) : Check(true, false));
            theme.SetIcon("unchecked", type, type == "CheckButton" ? Switch(false, false) : Check(false, false));
            theme.SetIcon("checked_disabled", type, type == "CheckButton" ? Switch(true, true) : Check(true, false, true));
            theme.SetIcon("unchecked_disabled", type, type == "CheckButton" ? Switch(false, true) : Check(false, false, true));
            theme.SetIcon("radio_checked", type, Check(true, true)); theme.SetIcon("radio_unchecked", type, Check(false, true));
            theme.SetIcon("radio_checked_disabled", type, Check(true, true, true)); theme.SetIcon("radio_unchecked_disabled", type, Check(false, true, true));
        }
        theme.SetIcon("arrow", "OptionButton", Arrow("down", foreground));
        // One independent filled turquoise/teal family for Enhanced actions.
        // Text/checkbox/scrollbar controls retain the normal system theme.
        // Callers retain logical icon widths; 144px supports the larger 36px
        // toolbar glyphs at up to four physical pixels per logical pixel.
        foreach (string name in EnhancedFeatureIcons.Names)
            theme.SetIcon(name, "EnhancedActions", Own(EnhancedFeatureIcons.Create(name, 144)));
        theme.SetConstant("arrow_margin", "OptionButton", 8);
        theme.SetConstant("modulate_arrow", "OptionButton", 0);
        theme.SetStylebox("normal", "LineEdit", Box(panel, border));
        theme.SetStylebox("read_only", "LineEdit", Box(disabled, border));
        theme.SetStylebox("focus", "LineEdit", Box(Colors.Transparent, accent, 6, 2));
        theme.SetStylebox("normal", "TextEdit", Box(panel, border));
        theme.SetStylebox("read_only", "TextEdit", Box(disabled, border));
        theme.SetStylebox("focus", "TextEdit", Box(Colors.Transparent, accent, 6, 2));
        foreach (string type in new[] { "LineEdit", "TextEdit" })
        {
            theme.SetColor("font_color", type, foreground); theme.SetColor("font_uneditable_color", type, secondary);
            theme.SetColor("font_placeholder_color", type, secondary);
            theme.SetColor("caret_color", type, foreground); theme.SetColor("selection_color", type, new Color(accent, 0.27f));
            theme.SetColor("font_selected_color", type, foreground);
            theme.SetColor("font_outline_color", type, Colors.Transparent); theme.SetConstant("outline_size", type, 0);
        }
        theme.SetIcon("updown", "SpinBox", Svg($"<path d='M6 11l6-6 6 6M6 21l6 6 6-6' fill='none' stroke='{Html(foreground)}' stroke-width='2' stroke-linecap='round' stroke-linejoin='round'/>", 24, 32));
        theme.SetIcon("clear", "LineEdit", Svg($"<path d='M7 7l10 10M17 7L7 17' fill='none' stroke='{Html(secondary)}' stroke-width='2' stroke-linecap='round'/>"));
        foreach (string type in new[] { "Label", "RichTextLabel", "TooltipLabel" })
        {
            theme.SetColor(type == "RichTextLabel" ? "default_color" : "font_color", type, foreground);
            theme.SetColor("font_outline_color", type, Colors.Transparent);
            theme.SetColor("font_shadow_color", type, Colors.Transparent);
            theme.SetConstant("outline_size", type, 0); theme.SetConstant("shadow_outline_size", type, 0);
        }
        theme.SetColor("font_color", "LinkButton", accent);
        // Tooltip text should remain secondary to the control it explains.
        theme.SetFontSize("font_size", "TooltipLabel", 14);
        theme.SetColor("font_hover_color", "LinkButton", accent); theme.SetColor("font_pressed_color", "LinkButton", accent);
        theme.SetColor("font_focus_color", "LinkButton", accent); theme.SetColor("font_disabled_color", "LinkButton", disabledText);
        theme.SetColor("selection_color", "RichTextLabel", new Color(accent, 0.27f));
        theme.SetColor("font_selected_color", "RichTextLabel", foreground);
        theme.SetStylebox("panel", "PanelContainer", Box(panel, border, 8, 1, 10, 10));
        theme.SetStylebox("panel", "Panel", Box(panel, border, 8, 1, 10, 10));
        theme.SetStylebox("panel", "PopupPanel", Box(panel, border, 8, 1, 8, 8));
        theme.SetStylebox("panel", "TooltipPanel", Box(panel, border, 6, 1, 8, 5));
        theme.SetStylebox("panel", "PopupMenu", Box(panel, border, 8, 1, 6, 6));
        theme.SetStylebox("hover", "PopupMenu", Box(hover, Colors.Transparent, 4, 0, 6, 4));
        foreach (string key in new[] { "font_color", "font_hover_color", "font_accelerator_color", "font_separator_color" }) theme.SetColor(key, "PopupMenu", foreground);
        theme.SetColor("font_disabled_color", "PopupMenu", disabledText);
        theme.SetConstant("v_separation", "PopupMenu", 8);
        theme.SetIcon("checked", "PopupMenu", Check(true, false)); theme.SetIcon("unchecked", "PopupMenu", Check(false, false));
        theme.SetIcon("radio_checked", "PopupMenu", Check(true, true)); theme.SetIcon("radio_unchecked", "PopupMenu", Check(false, true));
        theme.SetIcon("submenu", "PopupMenu", Arrow("right", foreground));
        theme.SetIcon("submenu_mirrored", "PopupMenu", Arrow("left", foreground));
        var separator = Own(new StyleBoxLine { Color = border, Thickness = 1, ContentMarginTop = 5, ContentMarginBottom = 5 });
        theme.SetStylebox("separator", "PopupMenu", separator);
        theme.SetStylebox("labeled_separator_left", "PopupMenu", separator);
        theme.SetStylebox("labeled_separator_right", "PopupMenu", separator);
        theme.SetStylebox("separator", "HSeparator", separator);
        theme.SetStylebox("separator", "VSeparator", Own(new StyleBoxLine { Color = border, Thickness = 1, Vertical = true, ContentMarginLeft = 5, ContentMarginRight = 5 }));
        foreach (string type in new[] { "TabBar", "TabContainer" })
        {
            theme.SetStylebox("tab_selected", type, Box(panel, border, 6, 1, 12, 8));
            theme.SetStylebox("tab_unselected", type, Box(background, Colors.Transparent, 6, 0, 12, 8));
            theme.SetStylebox("tab_hovered", type, Box(hover, border, 6, 1, 12, 8));
            theme.SetStylebox("tab_disabled", type, Box(background, Colors.Transparent, 6, 0, 12, 8));
            theme.SetStylebox("tab_focus", type, Box(Colors.Transparent, accent, 6, 2, 12, 8));
            theme.SetColor("font_selected_color", type, foreground); theme.SetColor("font_unselected_color", type, secondary);
            theme.SetColor("font_hovered_color", type, foreground); theme.SetColor("font_disabled_color", type, disabledText);
            theme.SetColor("font_outline_color", type, Colors.Transparent); theme.SetConstant("outline_size", type, 0);
        }
        theme.SetStylebox("panel", "TabContainer", Box(panel, border, 6, 1, 10, 10));
        foreach (string suffix in new[] { "", "_highlight" })
        {
            theme.SetIcon("increment" + suffix, "TabBar", Arrow("right", foreground));
            theme.SetIcon("decrement" + suffix, "TabBar", Arrow("left", foreground));
        }
        theme.SetIcon("menu", "TabContainer", Arrow("down", foreground));
        theme.SetIcon("menu_highlight", "TabContainer", Arrow("down", foreground));
        // A non-null transparent icon is intentional: clearing an icon lets
        // Godot fall back to its built-in 24px scrollbar arrows. This 1px
        // spacer has no visible glyph and does not determine the cross-axis size.
        var noScrollArrow = Svg("<rect width='1' height='1' fill='#000000' fill-opacity='0'/>", 1, 1);
        foreach (string type in new[] { "VScrollBar", "HScrollBar" })
        {
            bool vertical = type == "VScrollBar";
            theme.SetStylebox("scroll", type, Own(new StyleBoxEmpty {
                ContentMarginLeft = vertical ? 4 : 0, ContentMarginRight = vertical ? 4 : 0,
                ContentMarginTop = vertical ? 0 : 4, ContentMarginBottom = vertical ? 0 : 4
            }));
            theme.SetStylebox("scroll_focus", type, Own(new StyleBoxFlat {
                BgColor = Colors.Transparent, BorderColor = new Color(accent, .22f),
                BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
                CornerRadiusTopLeft = 4, CornerRadiusTopRight = 4,
                CornerRadiusBottomLeft = 4, CornerRadiusBottomRight = 4,
                ContentMarginLeft = vertical ? 4 : 0, ContentMarginRight = vertical ? 4 : 0,
                ContentMarginTop = vertical ? 0 : 4, ContentMarginBottom = vertical ? 0 : 4
            }));
            theme.SetStylebox("grabber", type, ScrollThumb(vertical, new Color(secondary, dark ? .58f : .72f)));
            theme.SetStylebox("grabber_highlight", type, ScrollThumb(vertical, new Color(secondary, dark ? .8f : .88f)));
            theme.SetStylebox("grabber_pressed", type, ScrollThumb(vertical, new Color(secondary.Lerp(accent, .24f), .95f)));
            foreach (string suffix in new[] { "", "_highlight", "_pressed" })
            {
                theme.SetIcon("increment" + suffix, type, noScrollArrow);
                theme.SetIcon("decrement" + suffix, type, noScrollArrow);
            }
        }
        theme.SetStylebox("background", "ProgressBar", Box(background, border, 5, 1, 4, 4));
        theme.SetStylebox("fill", "ProgressBar", Box(accent, Colors.Transparent, 5, 0, 4, 4));
        theme.SetColor("font_color", "ProgressBar", foreground);
        theme.SetColor("font_outline_color", "ProgressBar", Colors.Transparent); theme.SetConstant("outline_size", "ProgressBar", 0);
        foreach (string type in new[] { "HSlider", "VSlider" })
        {
            theme.SetStylebox("slider", type, Box(border, Colors.Transparent, 3, 0, 3, 3));
            theme.SetStylebox("grabber_area", type, Box(accent, Colors.Transparent, 3, 0, 3, 3));
            theme.SetStylebox("grabber_area_highlight", type, Box(accent, Colors.Transparent, 3, 0, 3, 3));
            var knob = Svg($"<circle cx='12' cy='12' r='9' fill='{Html(panel)}' stroke='{Html(border)}' stroke-width='1.5'/>");
            theme.SetIcon("grabber", type, knob); theme.SetIcon("grabber_highlight", type, knob); theme.SetIcon("grabber_disabled", type, knob);
        }
        theme.SetColor("title_color", "Window", foreground);
        // Dialogs paint their own panel over the Window background. Style it
        // explicitly so the default dark panel cannot hide light-theme text.
        foreach (string type in new[] { "AcceptDialog", "ConfirmationDialog" })
            theme.SetStylebox("panel", type, Box(panel, border, 8, 1, 14, 14));
        theme.SetStylebox("embedded_border", "Window", Box(background, border, 8, 1, 10, 10));
        theme.SetStylebox("embedded_unfocused_border", "Window", Box(background, border, 8, 1, 10, 10));
        return theme;
    }
}

internal partial class EnhancedThemeWatcher : Node
{
    private double elapsed;
    public override void _Process(double delta)
    {
        elapsed += delta;
        if (elapsed < 0.5) return;
        elapsed = 0;
        EnhancedUiTheme.Poll();
    }
}

// A blank native-title strip, not a replacement window frame. Native traffic
// lights and resizing remain under DisplayServer's ownership. No game input,
// screen transparency, custom button offset or root viewport layout is changed.
internal partial class EnhancedNativeTitlebar : Control
{
    internal Window OwnerWindow;
    internal MarginContainer ContentMargins;
    internal int ContentPadding;
    internal bool WindowedOnly;
    private bool refreshQueued;
    private bool AllowsDrag => !WindowedOnly || OwnerWindow.Mode is not
        (Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen or Window.ModeEnum.Minimized);

    public override void _Ready()
    {
        OwnerWindow.TitlebarChanged += QueueRefresh;
        OwnerWindow.DpiChanged += QueueRefresh;
        OwnerWindow.SizeChanged += QueueRefresh;
        OwnerWindow.VisibilityChanged += QueueRefresh;
        RefreshLayout();
        QueueRefresh(); // Native decoration geometry may settle after ready.
    }

    private void QueueRefresh()
    {
        if (refreshQueued || !IsInsideTree()) return;
        refreshQueued = true;
        Callable.From(() => {
            refreshQueued = false;
            if (IsInsideTree()) RefreshLayout();
        }).CallDeferred();
    }

    private void RefreshLayout()
    {
        if (!GodotObject.IsInstanceValid(OwnerWindow) ||
            ContentMargins != null && !GodotObject.IsInstanceValid(ContentMargins)) return;
        // Native child windows created hidden do not receive a DisplayServer
        // window id until Show(). Ready and its deferred refresh can both run
        // before that point; visibility supplies a new refresh after creation.
        int windowId = OwnerWindow.GetWindowId();
        if (!OwnerWindow.Visible || windowId == DisplayServer.InvalidWindowId ||
            !AllowsDrag)
        { Visible = false; return; }
        Vector3I physical = OwnerWindow.ExtendToTitle
            ? DisplayServer.WindowGetSafeTitleMargins(windowId) : Vector3I.Zero;
        // Godot's macOS backend reports the native button-view bounds multiplied
        // by its screen scale. Remove only the screen-transform basis: absolute
        // desktop origin must never be mistaken for a local title-bar margin.
        Transform2D toScreen = OwnerWindow.GetScreenTransform();
        float determinant = toScreen.Determinant();
        if (!float.IsFinite(determinant) || Math.Abs(determinant) < 0.00001f) return;
        Transform2D fromScreen = toScreen.AffineInverse();
        float left = Math.Abs(fromScreen.BasisXform(new Vector2(Math.Max(0, physical.X), 0)).X);
        float right = Math.Abs(fromScreen.BasisXform(new Vector2(Math.Max(0, physical.Y), 0)).X);
        float height = Math.Abs(fromScreen.BasisXform(new Vector2(0, Math.Max(0, physical.Z))).Y);
        if (!float.IsFinite(left) || !float.IsFinite(right) || !float.IsFinite(height)) return;
        ContentMargins?.AddThemeConstantOverride("margin_top", ContentPadding + (int)Math.Ceiling(height));
        Position = new Vector2(left, 0);
        Size = new Vector2(Math.Max(0, OwnerWindow.GetVisibleRect().Size.X - left - right), height);
        Visible = Size.X > 0 && height > 0;
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton mouse && mouse.Pressed && mouse.ButtonIndex == MouseButton.Left &&
            OwnerWindow.Visible && AllowsDrag && OwnerWindow.GetWindowId() != DisplayServer.InvalidWindowId)
        {
            AcceptEvent();
            OwnerWindow.StartDrag();
        }
    }

    public override void _ExitTree()
    {
        if (!GodotObject.IsInstanceValid(OwnerWindow)) return;
        OwnerWindow.TitlebarChanged -= QueueRefresh;
        OwnerWindow.DpiChanged -= QueueRefresh;
        OwnerWindow.SizeChanged -= QueueRefresh;
        OwnerWindow.VisibilityChanged -= QueueRefresh;
    }
}
