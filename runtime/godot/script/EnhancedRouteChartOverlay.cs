// SPDX-License-Identifier: MIT
// Read-only route guide. Only ordinary chapter/story starts are exposed;
// historical replay preparation remains separate from this player interface.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class EnhancedRouteChartOverlay : Control
{
    private static EnhancedRouteChartOverlay current;
    private static bool returnAvailable;
    public static event Action<EnhancedRouteCatalog.JumpRequest> JumpRequested;
    public static event Action CancelRequested;
    public static event Action ReturnRequested;
    public static event Action<bool> OpenChanged;
    public static bool IsOpen => GodotObject.IsInstanceValid(current) && current.IsInsideTree() && current.Visible && !current.IsQueuedForDeletion();
    public static bool IsBusy => IsOpen && current.busy;

    private Wa2EngineMain engine;
    private EnhancedRouteCatalog.Catalog catalog;
    private EnhancedRouteGuidePosition.Snapshot position;
    private EnhancedRouteReadCoverage.Index coverage;
    private readonly Dictionary<string, EnhancedRouteReadCoverage.Index.Snapshot> history = new();
    private CanvasLayer layer;
    private Font font;
    private Theme localTheme;
    private readonly List<Resource> ownedResources = new();
    private readonly Dictionary<string, Button> chapters = new();
    private readonly List<Button> jumpButtons = new();
    private ScrollContainer scroll, dialogScroll;
    private EnhancedRouteChartCanvas graph;
    private VBoxContainer linear;
    private VBoxContainer floatingControls;
    private HBoxContainer zoomBar, statusBar;
    private Label zoomLabel, statusLabel;
    private Button positionButton;
    private Button returnButton, cancelButton, closeButton, clearRoute, startButton;
    private Control previousFocus;
    private Control dialogShield;
    private PanelContainer dialogPanel;
    private VBoxContainer dialogBody, dialogContent;
    private Label dialogTitle;
    private string chapter = "CC", selectedRoute, selectedContext, fit = "width";
    private float zoom = 1;
    private bool busy, canCancel, dialogFitQueued, fittingFloatingControls;
    private bool exitPublished;
    private int positionFocusGeneration;
    private Control currentScriptCard;
    private StyleBoxFlat normalTabStyle, selectedTabStyle, readCardStyle, unreadCardStyle, selectedContextStyle;

    private sealed class Context
    {
        public string Key;
        public int Prefix;
        public readonly List<EnhancedRouteCatalog.Route> Routes = new();
        public readonly List<EnhancedRouteChartCanvas.Reference> References = new();
    }

    public static void Toggle(Node host, Wa2EngineMain owner)
    { if (IsOpen) { if (!current.busy) CloseCurrent(); } else Open(host, owner); }
    public static void Open(Node host, Wa2EngineMain owner)
    {
        if (!EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(host) || !host.IsInsideTree() ||
            !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree()) return;
        if (IsOpen)
        {
            if (ReferenceEquals(current.engine, owner)) { current.closeButton?.GrabFocus(); return; }
            CloseCurrent();
        }
        EnhancedLookup.CloseAll();
        var overlay = new EnhancedRouteChartOverlay { Name = "EnhancedRouteChart", engine = owner,
            MouseFilter = MouseFilterEnum.Stop, ProcessMode = ProcessModeEnum.Always };
        var hostLayer = new CanvasLayer { Name = "EnhancedRouteChartLayer", Layer = 160 };
        overlay.layer = hostLayer; current = overlay;
        hostLayer.AddChild(overlay); host.AddChild(hostLayer);
        OpenChanged?.Invoke(true);
    }
    public static void CloseCurrent()
    {
        var old = current; current = null;
        if (!GodotObject.IsInstanceValid(old)) return;
        old.Hide(); old.PublishClosed();
        if (GodotObject.IsInstanceValid(old.layer)) old.layer.QueueFree(); else old.QueueFree();
    }
    public static void SetStatus(string message, bool busy = false, bool canCancel = false)
    {
        if (!IsOpen) return;
        current.busy = busy; current.canCancel = canCancel;
        current.statusLabel.Text = message ?? "";
        current.statusBar.Visible = busy || !string.IsNullOrEmpty(message);
        current.cancelButton.Visible = busy && canCancel;
        if (busy) current.dialogShield.Hide();
        current.FitFloatingControls();
        current.RefreshAdmission();
        if (busy && canCancel) current.cancelButton.GrabFocus();
    }
    public static void SetReturnAvailable(bool value)
    { returnAvailable = value; if (IsOpen) current.RefreshAdmission(); }
    public static void NotifyJumpSucceeded() => CloseCurrent();

    public override void _Ready()
    {
        font = EnhancedCompanionFont.CreateDefaultFont();
        localTheme = new Theme { DefaultFont = font, DefaultFontSize = 18 };
        ConfigureTheme(); Theme = localTheme;
        BuildShell();
        GetWindow().SizeChanged += FitWindow;
        EnhancedRuntime.Changed += RuntimeChanged;
        FitWindow();
        try
        {
            catalog = EnhancedRouteCatalog.Load();
            position = EnhancedRouteGuidePosition.Capture(engine, catalog);
            try { coverage = EnhancedRouteReadCoverage.Load(catalog); RefreshHistory(); }
            catch (Exception error) { GD.PushWarning("Route read coverage unavailable: " + error.Message); }
            SetChapter(position?.Chapter ?? (OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special" ? "EE" : "CC"));
        }
        catch (Exception error)
        {
            statusLabel.Text = "チャートを読み込めませんでした。"; statusBar.Show();
            GD.PushWarning("Enhanced route catalog: " + error.GetType().Name + ": " + error.Message);
            foreach (var button in chapters.Values) button.Disabled = true;
        }
        closeButton.GrabFocus();
    }
    private void RuntimeChanged() { if (!EnhancedRuntime.Enabled) CloseCurrent(); }
    private T Own<T>(T resource) where T : Resource { ownedResources.Add(resource); return resource; }
    public static StyleBoxFlat Box(string fill, string border, int radius = 9) => new() {
        BgColor = new Color(fill), BorderColor = new Color(border), BorderWidthLeft = 1,
        BorderWidthTop = 1, BorderWidthRight = 1, BorderWidthBottom = 1,
        CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius,
        CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
        CornerDetail = 10, AntiAliasing = true, ContentMarginLeft = 11,
        ContentMarginRight = 11, ContentMarginTop = 6, ContentMarginBottom = 6
    };
    private void ConfigureTheme()
    {
        normalTabStyle = Own(Box("102d39", "426e7b", 9));
        selectedTabStyle = Own(Box("235d69", "9df3f6", 9));
        readCardStyle = Own(Box("1e4a51", "8be1d8", 9));
        unreadCardStyle = Own(Box("132d38", "78939c", 9));
        selectedContextStyle = Own(Box("2a606b", "a2e6df", 18));
        localTheme.SetStylebox("normal", "Button", normalTabStyle);
        localTheme.SetStylebox("hover", "Button", Own(Box("22535b", "8be1d8", 9)));
        localTheme.SetStylebox("pressed", "Button", Own(Box("28616b", "b0f8ed", 9)));
        localTheme.SetStylebox("disabled", "Button", Own(Box("132b35", "35515e", 9)));
        localTheme.SetStylebox("focus", "Button", Own(Box("00000000", "b1f9fb", 9)));
        foreach (string name in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
            localTheme.SetColor(name, "Button", new Color("d5f0f3"));
        localTheme.SetColor("font_disabled_color", "Button", new Color("63818c"));
        localTheme.SetColor("font_color", "Label", new Color("d5f0f3"));
        localTheme.SetColor("default_color", "RichTextLabel", new Color("b6d7de"));
        localTheme.SetConstant("separation", "VBoxContainer", 12);
        localTheme.SetConstant("separation", "HBoxContainer", 10);
    }
    private void BuildShell()
    {
        var background = new TextureRect { MouseFilter = MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered };
        AddChild(background); background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        background.Texture = OriginalTexture("T0000.tga");
        var dim = new ColorRect { Color = new Color(.025f, .11f, .16f, .94f), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(dim); dim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var root = new VBoxContainer { Name = "RouteGuideLayout", MouseFilter = MouseFilterEnum.Pass };
        AddChild(root); root.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); root.AddThemeConstantOverride("separation", 0);

        var header = new PanelContainer { CustomMinimumSize = new Vector2(0, 68) }; root.AddChild(header);
        header.AddThemeStyleboxOverride("panel", Own(Box("103b47", "69bdc9", 0)));
        Texture2D originalHeader = OriginalTexture("sys_05000.tga");
        if (originalHeader != null && originalHeader.GetWidth() >= 900 && originalHeader.GetHeight() >= 40)
        {
            var strip = new TextureRect { Texture = Own(new AtlasTexture { Atlas = originalHeader,
                    Region = new Rect2(256, 0, 644, 40), FilterClip = true }),
                MouseFilter = MouseFilterEnum.Ignore, ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale };
            header.AddChild(strip);
        }
        var top = new HBoxContainer(); header.AddChild(top);
        // Leave the standard macOS traffic-light region clear in windowed mode.
        top.AddChild(new Control { CustomMinimumSize = new Vector2(82, 0), MouseFilter = MouseFilterEnum.Ignore });
        top.AddChild(Text("攻略チャート", 26));
        top.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        returnButton = Button("元の位置へ戻る", () => { if (!busy) ReturnRequested?.Invoke(); });
        top.AddChild(returnButton); returnButton.Hide(); // Guide mode never creates a return checkpoint.
        closeButton = Button("", () => { if (!busy) CloseCurrent(); });
        closeButton.Icon = EnhancedUiTheme.ActionIcon("close"); closeButton.AccessibilityName = "チャートを閉じる";
        closeButton.TooltipText = "閉じる（Esc）"; closeButton.CustomMinimumSize = new Vector2(42, 42);
        closeButton.AddThemeConstantOverride("icon_max_width", 26); top.AddChild(closeButton);

        var tabs = new HBoxContainer { CustomMinimumSize = new Vector2(0, 58) }; root.AddChild(tabs);
        foreach (var item in new[] { ("IC", "Introductory Chapter"), ("CC", "Closing Chapter"), ("Coda", "Coda"), ("EE", "Extra Episode") })
        {
            string key = item.Item1;
            var tab = Button(item.Item2, () => SetChapter(key)); tab.AddThemeFontSizeOverride("font_size", 17);
            chapters.Add(key, tab); tabs.AddChild(tab);
        }
        tabs.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        positionButton = Button("現在地", () => {
            if (position == null) return;
            if (chapter != position.Chapter) SetChapter(position.Chapter); else QueuePositionFocus();
        });
        positionButton.Visible = false; tabs.AddChild(positionButton);
        startButton = Button("最初から", () => ConfirmStart(chapter == "EE" ? "special" : "base",
            chapter == "IC" ? "1001" : chapter == "CC" ? "2001" : chapter == "EE" ? "4000" : "3001",
            chapter == "IC" ? "Introductory Chapter" : chapter == "CC" ? "Closing Chapter" : chapter == "EE" ? "Special Contents" : "Coda"));
        tabs.AddChild(startButton);
        clearRoute = Button("", () => { selectedRoute = null; RenderGraph(); }); clearRoute.Hide(); tabs.AddChild(clearRoute);
        var bodyMargin = new MarginContainer { SizeFlagsVertical = SizeFlags.ExpandFill }; root.AddChild(bodyMargin);
        bodyMargin.AddThemeConstantOverride("margin_left", 18); bodyMargin.AddThemeConstantOverride("margin_right", 18);
        bodyMargin.AddThemeConstantOverride("margin_top", 8);
        scroll = new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto, VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            MouseFilter = MouseFilterEnum.Stop };
        bodyMargin.AddChild(scroll);
        scroll.Resized += ApplyFit;

        // The chart owns the full remaining height. Only the individual buttons
        // intercept pointer input in this floating layer; its gaps pass through
        // to the chart and scroll area underneath.
        floatingControls = new VBoxContainer { Name = "RouteGuideFloatingControls",
            MouseFilter = MouseFilterEnum.Ignore, GrowVertical = GrowDirection.Begin };
        AddChild(floatingControls);
        floatingControls.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        floatingControls.AddThemeConstantOverride("separation", 8);
        floatingControls.MinimumSizeChanged += FitFloatingControls;
        floatingControls.Resized += FitFloatingControls;
        statusBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; floatingControls.AddChild(statusBar);
        statusLabel = Text("", 14); statusLabel.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statusLabel.SizeFlagsHorizontal = SizeFlags.ExpandFill; statusBar.AddChild(statusLabel);
        cancelButton = Button("中止", () => { if (busy && canCancel) CancelRequested?.Invoke(); }); statusBar.AddChild(cancelButton); statusBar.Hide();
        var footer = new HBoxContainer { CustomMinimumSize = new Vector2(0, 50),
            MouseFilter = MouseFilterEnum.Ignore }; floatingControls.AddChild(footer);
        var legendPanel = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        legendPanel.AddThemeStyleboxOverride("panel", Own(Box("102d39", "426e7b", 9))); footer.AddChild(legendPanel);
        var legend = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; legendPanel.AddChild(legend);
        var unreadLegend = Text("● 未読あり", 13); unreadLegend.Modulate = new Color("78939c"); legend.AddChild(unreadLegend);
        var readLegend = Text("● 既読", 13); readLegend.Modulate = new Color("8be1d8"); legend.AddChild(readLegend);
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
        zoomBar = new HBoxContainer { MouseFilter = MouseFilterEnum.Ignore }; footer.AddChild(zoomBar);
        zoomBar.AddChild(Button("−", () => { fit = null; zoom = Math.Max(.15f, zoom / 1.2f); ApplyFit(); }));
        zoomLabel = Text("100%", 13); zoomLabel.CustomMinimumSize = new Vector2(50, 0); zoomBar.AddChild(zoomLabel);
        zoomBar.AddChild(Button("＋", () => { fit = null; zoom = Math.Min(1.5f, zoom * 1.2f); ApplyFit(); }));
        zoomBar.AddChild(Button("幅に合わせる", () => { fit = "width"; ApplyFit(); }));
        zoomBar.AddChild(Button("全体", () => { fit = "all"; ApplyFit(); scroll.ScrollVertical = 0; scroll.ScrollHorizontal = 0; }));

        dialogShield = new Control { Name = "RouteGuideDialog", MouseFilter = MouseFilterEnum.Stop, Visible = false };
        AddChild(dialogShield); dialogShield.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0, .03f, .06f, .76f), MouseFilter = MouseFilterEnum.Ignore };
        dialogShield.AddChild(shade); shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        dialogPanel = new PanelContainer { MouseFilter = MouseFilterEnum.Stop };
        dialogPanel.AddThemeStyleboxOverride("panel", Own(Box("112f3e", "75c1ca", 15))); dialogShield.AddChild(dialogPanel);
        dialogScroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.Auto,
            SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        dialogPanel.AddChild(dialogScroll);
        var dialogRoot = dialogContent = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsVertical = SizeFlags.ShrinkBegin };
        dialogScroll.AddChild(dialogRoot);
        dialogContent.MinimumSizeChanged += QueueDialogFit;
        dialogContent.Resized += QueueDialogFit;
        var heading = new HBoxContainer(); dialogRoot.AddChild(heading);
        dialogTitle = Text("", 20); dialogTitle.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        dialogTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill; heading.AddChild(dialogTitle);
        var dismiss = Button("×", () => { if (!busy) HideDialog(); }); dismiss.AccessibilityName = "閉じる"; heading.AddChild(dismiss);
        dialogBody = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; dialogRoot.AddChild(dialogBody);
    }
    private Texture2D OriginalTexture(string name)
    {
        try
        {
            byte[] bytes = Wa2Resource.LoadFileBuffer(name);
            if (bytes == null || bytes.Length > (16 << 20)) return null;
            using var image = new Image();
            if (image.LoadTgaFromBuffer(bytes) != Error.Ok) return null;
            return Own(ImageTexture.CreateFromImage(image));
        }
        catch (Exception error) { GD.PushWarning("Route guide artwork: " + name + " " + error.GetType().Name); return null; }
    }
    private static Label Text(string value, int size)
    { var label = new Label { Text = value, MouseFilter = MouseFilterEnum.Ignore, VerticalAlignment = VerticalAlignment.Center }; label.AddThemeFontSizeOverride("font_size", size); return label; }
    private static Button Button(string text, Action action)
    { var button = new Button { Text = text, FocusMode = FocusModeEnum.All }; button.Pressed += action; return button; }
    private void FitWindow()
    {
        Size = GetViewport().GetVisibleRect().Size;
        FitFloatingControls();
        FitDialog(); QueueDialogFit();
        ApplyFit();
    }
    private void FitFloatingControls()
    {
        if (floatingControls == null || fittingFloatingControls) return;
        fittingFloatingControls = true;
        try
        {
            floatingControls.OffsetLeft = 18;
            floatingControls.OffsetRight = -18;
            floatingControls.OffsetBottom = -10;
            // Status expands upward above the button row, including wrapped
            // text, without taking chart space or covering the controls.
            floatingControls.OffsetTop = -10 - floatingControls.GetCombinedMinimumSize().Y;
        }
        finally { fittingFloatingControls = false; }
    }
    private void FitDialog()
    {
        if (dialogPanel == null || dialogContent == null || !dialogShield.Visible) return;
        float maxHeight = Math.Max(1, Size.Y - 80);
        float desired = dialogContent.GetCombinedMinimumSize().Y + dialogPanel.GetThemeStylebox("panel").GetMinimumSize().Y;
        dialogPanel.Size = new Vector2(Math.Min(680, Math.Max(1, Size.X - 56)),
            Math.Clamp(desired, Math.Min(96, maxHeight), maxHeight));
        dialogPanel.Position = (Size - dialogPanel.Size) / 2;
    }
    private void QueueDialogFit()
    {
        if (dialogFitQueued || !IsInsideTree() || dialogShield == null || !dialogShield.Visible) return;
        dialogFitQueued = true;
        // Wrapping and flow rows settle after the panel width is assigned.
        // Their minimum-size signals resize the panel again without retaining
        // a provisional tall height or expanding short content to fill it.
        Callable.From(() => {
            dialogFitQueued = false;
            if (IsInsideTree() && dialogShield.Visible) FitDialog();
        }).CallDeferred();
    }
    private void Clear(Control control)
    {
        foreach (Node child in control.GetChildren()) { control.RemoveChild(child); child.QueueFree(); }
    }
    private void SetChapter(string value)
    {
        if (busy || catalog == null) return;
        chapter = value; selectedRoute = selectedContext = null; fit = "width";
        HideDialog(); Clear(scroll); graph = null; linear = null; currentScriptCard = null;
        foreach (var tab in chapters) tab.Value.ButtonPressed = tab.Key == value;
        foreach (var tab in chapters) tab.Value.AddThemeStyleboxOverride("normal", tab.Key == value ? selectedTabStyle : normalTabStyle);
        clearRoute.Hide(); scroll.ScrollVertical = scroll.ScrollHorizontal = 0;
        if (value is "CC" or "Coda") RenderGraph(); else RenderLinear();
        if (positionButton != null)
        {
            positionButton.Visible = position != null;
            positionButton.Text = position == null ? "現在地" : "現在 · " + position.Script;
            positionButton.TooltipText = "現在地を表示";
        }
        QueuePositionFocus();
        RefreshAdmission();
    }
    private void RenderGraph()
    {
        if (graph == null)
        {
            graph = new EnhancedRouteChartCanvas { Name = "RouteGraph", SizeFlagsHorizontal = SizeFlags.ShrinkCenter };
            scroll.AddChild(graph);
            graph.ChoiceActivated += id => ShowChoice(id);
            graph.EndingActivated += id => { if (busy) return; selectedRoute = selectedRoute == id ? null : id; RenderGraph(); };
            graph.BranchActivated += OpenBranch;
        }
        graph.ShowChapter(catalog, chapter, selectedRoute, history.GetValueOrDefault("base"), position);
        zoomBar.Show(); clearRoute.Visible = selectedRoute != null;
        clearRoute.Text = selectedRoute == null ? "" : EnhancedRouteChartCanvas.RouteName(selectedRoute) + " ×";
        ApplyFit();
    }
    private void QueuePositionFocus()
    {
        int generation = ++positionFocusGeneration;
        if (position == null || position.Chapter != chapter) return;
        // Containers settle their scroll extents after child minimum sizes.
        // Only initial chapter presentation or the explicit current-location
        // button recentres; normal zooming and route browsing stay where placed.
        Callable.From(() => Callable.From(() => {
            if (!IsInsideTree() || generation != positionFocusGeneration || position.Chapter != chapter) return;
            if (graph?.CurrentFocusPoint is Vector2 point)
            {
                scroll.ScrollHorizontal = Math.Max(0, (int)Math.Round(point.X - scroll.Size.X * .5f));
                scroll.ScrollVertical = Math.Max(0, (int)Math.Round(point.Y - scroll.Size.Y * .45f));
            }
            else if (GodotObject.IsInstanceValid(currentScriptCard) && currentScriptCard.IsInsideTree())
                scroll.EnsureControlVisible(currentScriptCard);
        }).CallDeferred()).CallDeferred();
    }
    private void ApplyFit()
    {
        if (graph == null || scroll == null || zoomLabel == null) return;
        float width = Math.Max(1, scroll.Size.X - 24), height = Math.Max(1, scroll.Size.Y - 22);
        if (fit == "width") zoom = Math.Min(1, width / graph.ChartSize.X);
        else if (fit == "all") zoom = Math.Min(width / graph.ChartSize.X, height / graph.ChartSize.Y);
        zoom = Math.Clamp(zoom, .1f, 1.5f); graph.SetZoom(zoom); zoomLabel.Text = Math.Round(zoom * 100) + "%";
    }
    private void RenderLinear()
    {
        zoomBar.Hide();
        linear = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(600, 0) };
        scroll.AddChild(linear);
        if (chapter == "IC")
        {
            linear.AddChild(Text("Introductory Chapter", 26));
            foreach (var group in catalog.IcScripts.GroupBy(s => s.Script.Split('_')[0]))
            {
                var row = new HBoxContainer(); linear.AddChild(row);
                foreach (var script in group.Where(s => s.Script == group.Key))
                {
                    var button = ScriptButton("base", script.Script);
                    button.CustomMinimumSize = new Vector2(110, 44);
                    row.AddChild(button);
                }
                var children = new HFlowContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; row.AddChild(children);
                foreach (var script in group.Where(s => s.Script != group.Key))
                    children.AddChild(ScriptButton("base", script.Script));
            }
        }
        else
        {
            foreach (var group in catalog.ExtraGroups)
            {
                var section = new VBoxContainer(); linear.AddChild(section);
                var heading = new HBoxContainer(); section.AddChild(heading);
                var title = Wrapped(ExtraTitle(group), 22); title.SizeFlagsHorizontal = SizeFlags.ExpandFill; heading.AddChild(title);
                if (group.Component == OS.GetEnvironment("WA2_TRIAL_COMPONENT"))
                {
                    var start = Button("最初から", () => ConfirmStart(group.Component, group.EntryScript, ExtraTitle(group)));
                    start.Disabled = !EnhancedRouteGuideNavigation.CanStart(engine, group.Component, group.EntryScript, out string reason);
                    start.TooltipText = reason ?? ""; heading.AddChild(start);
                }
                var cards = new HFlowContainer(); section.AddChild(cards);
                foreach (var script in group.Scripts)
                {
                    string groupId = group.Id, scriptId = script.Script;
                    var button = ScriptButton(group.Component, scriptId);
                    button.CustomMinimumSize = new Vector2(110, 44); cards.AddChild(button);
                }
            }
        }
    }
    // Display names only: script identities and the authenticated catalog stay
    // unchanged. Story/novel associations are recorded in SCENARIO_RESEARCH.md;
    // the final four names match original T0100.tga rows 25/11/12/13 (decoded
    // SHA256 01b8138a1df73a5c5e4b132be08f903348bf758296aa2f8119ac7702e97b1711).
    private static string ExtraTitle(EnhancedRouteCatalog.LinearGroup group) => group.EntryScript switch {
        "4000" => "不倶戴天の君へ",
        "6001" => "幸せへと戻る道",
        "6101" => "幸せへと進む道",
        "5400" => "彼の神様、あいつの救世主",
        "5000" => "雪が解け、そして雪が降るまで",
        "5300" => "祭りの後～雪菜の三十分～",
        "5200" => "Twinkle Snow～夢想～",
        "5100" => "歌を忘れた偶像",
        "7300" => "届かない恋、届いた",
        "7000" => "雪菜姫の受難と大臣の悪巧み",
        "7100" => "台風一過の小春日和",
        "7200" => "もう、ホワイトアルバムの季節じゃない",
        _ => group.Name
    };
    private static string ContextKey(EnhancedRouteCatalog.Route route, int prefix) =>
        route.Chapter + "|" + route.EntryScript + "|" + route.HistoryKey + "|" +
        string.Join(";", route.Choices.Take(prefix).Select(c => c.SiteId + "=" + c.SelectedIndex));
    private List<Context> Incoming(string site)
    {
        var groups = new Dictionary<string, Context>();
        foreach (var route in catalog.Routes.Where(r => r.Chapter == chapter))
        {
            int index = Array.FindIndex(route.Choices, c => c.SiteId == site); if (index < 0) continue;
            string key = ContextKey(route, index);
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = new Context { Key = key, Prefix = index };
            group.Routes.Add(route);
        }
        return groups.Values.ToList();
    }
    private static string ContextName(Context context) => string.Join(" / ", context.Routes.Select(r => EnhancedRouteChartCanvas.RouteName(r.Id)).Distinct());
    private Context Choose(IReadOnlyList<Context> values, string preferred) =>
        values.FirstOrDefault(g => g.Routes.Any(r => r.Id == preferred)) ??
        values.FirstOrDefault(g => g.Routes.Any(r => r.Id == selectedRoute)) ??
        values.FirstOrDefault(g => g.Routes.Any(r => r.Id == selectedContext)) ?? values.First();
    private string[] Following(EnhancedRouteChartCanvas.Reference reference)
    {
        if (reference.Segment.SourceSiteId == null) return reference.Segment.Scripts;
        string source = catalog.GetChoiceSite(reference.Segment.SourceSiteId).Script;
        int sourceIndex = Array.IndexOf(reference.Route.NumberedScriptOrder, source);
        return reference.Segment.Scripts.Where(s => Array.IndexOf(reference.Route.NumberedScriptOrder, s) > sourceIndex).ToArray();
    }
    private void OpenBranch(EnhancedRouteChartCanvas.Branch branch, string destination)
    { OpenBranchContext(branch, destination, null); }
    private void OpenBranchContext(EnhancedRouteChartCanvas.Branch branch, string destination, string preferred)
    {
        if (busy) return;
        if (branch.References.Count == 0) { ShowDialog(branch.Text); return; }
        if (destination != null) preferred = branch.References.FirstOrDefault(r => r.Destination == destination && r.Route.Id == selectedRoute)?.Route.Id ??
            branch.References.First(r => r.Destination == destination).Route.Id;
        var grouped = new Dictionary<string, Context>();
        foreach (var reference in branch.References)
        {
            string key = ContextKey(reference.Route, reference.Segment.ChoicePrefixLength) + "|" +
                string.Join(",", Following(reference)) + "|" + reference.Destination;
            if (!grouped.TryGetValue(key, out var group)) grouped[key] = group = new Context { Key = key, Prefix = reference.Segment.ChoicePrefixLength };
            group.Routes.Add(reference.Route); group.References.Add(reference);
        }
        var contexts = grouped.Values.ToList(); Context chosen = Choose(contexts, preferred);
        string initialPreferred = preferred;
        void Draw()
        {
            var reference = chosen.References.FirstOrDefault(r => r.Route.Id == initialPreferred) ??
                chosen.References.FirstOrDefault(r => r.Route.Id == selectedContext) ?? chosen.References[0];
            selectedContext = reference.Route.Id;
            ShowDialog(branch.Source == "start" ? (chapter == "CC" ? "Closing Chapter" : "Coda") : branch.Text);
            AddContexts(contexts, chosen, next => { chosen = next; initialPreferred = null; Draw(); });
            var cards = new HFlowContainer(); dialogBody.AddChild(cards);
            // Include the passage inside the choice's own numbered script;
            // coverage is scoped to this edge, not every branch of that file.
            string[] following = reference.Segment.Scripts.Distinct().ToArray();
            foreach (string script in following)
            {
                var button = ScriptButton(reference.Route.Component, script, reference);
                button.CustomMinimumSize = new Vector2(112, 54); cards.AddChild(button);
            }
            if (following.Length == 0 && reference.Segment.TargetSiteId != null)
            {
                string siteId = reference.Segment.TargetSiteId;
                var site = catalog.GetChoiceSite(siteId);
                cards.AddChild(Button(site.Script + "  選択肢 " + graph.ChoiceOrdinal(siteId) + " →", () => ShowChoice(siteId, reference.Route.Id)));
            }
        }
        Draw();
    }
    private void ShowChoice(string siteId, string preferred = null)
    {
        if (busy) return;
        var site = catalog.GetChoiceSite(siteId); var contexts = Incoming(siteId); if (contexts.Count == 0) return;
        Context chosen = Choose(contexts, preferred);
        void Draw()
        {
            ShowDialog(site.Script + " · 選択肢 " + graph.ChoiceOrdinal(siteId));
            AddContexts(contexts, chosen, next => { chosen = next; Draw(); });
            if (contexts.Count > 1)
            {
                var prior = new VBoxContainer { Visible = false }; var show = Button("ここまでの選択", () => prior.Visible = !prior.Visible);
                dialogBody.AddChild(show); dialogBody.AddChild(prior);
                foreach (var pick in chosen.Routes[0].Choices.Take(chosen.Prefix))
                    prior.AddChild(Wrapped(pick.Script + "  " + EnhancedRouteChartCanvas.Clean(EnhancedRouteChartCanvas.ReadLabel(catalog, pick.SiteId, pick.SelectedIndex)), 13));
            }
            foreach (var item in site.Items)
            {
                var branch = graph.Branches.FirstOrDefault(b => b.Source == siteId && b.Answer == item.Index);
                string label = EnhancedRouteChartCanvas.ReadLabel(catalog, siteId, item.Index);
                if (branch == null) dialogBody.AddChild(Wrapped(label, 18));
                else dialogBody.AddChild(Button(label, () => {
                    string contextRoute = branch.References.FirstOrDefault(r => chosen.Routes.Any(route => route.Id == r.Route.Id))?.Route.Id;
                    if (contextRoute == null)
                    {
                        ShowDialog(label);
                        dialogBody.AddChild(Wrapped("この履歴からの経路は未登録です。"));
                        return;
                    }
                    OpenBranchContext(branch, null, contextRoute);
                }));
            }
        }
        Draw();
    }
    private void RefreshHistory()
    {
        if (coverage == null) return;
        foreach (string component in new[] { "base", "special" })
        {
            try
            {
                byte[] bytes;
                if (component == OS.GetEnvironment("WA2_TRIAL_COMPONENT") && engine.SysSav != null)
                {
                    // Reading the live buffer includes the latest recorded flags
                    // without flushing, creating files or changing its cursor.
                    ulong cursor = engine.SysSav.GetPosition();
                    if (engine.SysSav.GetLength() != 0x26a000) throw new System.IO.InvalidDataException("System profile extent");
                    try { engine.SysSav.Seek(0); bytes = engine.SysSav.GetBuffer(0x26a000); }
                    finally { engine.SysSav.Seek(cursor); }
                }
                else
                {
                    string path = System.IO.Path.Combine(EnhancedRouteCoordinator.ProfileRoot, component, "save", "sys.sav");
                    bytes = EnhancedRouteCoordinator.ReadBounded(path, 0x26a000);
                }
                history[component] = coverage.ReadSnapshot(component, bytes);
            }
            catch (Exception error) { GD.PushWarning("Route history unavailable (" + component + "): " + error.Message); }
        }
    }
    private Button ScriptButton(string component, string script, EnhancedRouteChartCanvas.Reference passage = null)
    {
        var snapshot = history.GetValueOrDefault(component);
        var result = passage == null ? snapshot?.Script(script) : snapshot?.SegmentScript(passage.Route.Id, passage.Segment.Index, script);
        string label = result?.Label ?? "未確認";
        var button = Button(script + "\n" + label, () => { });
        button.MouseDefaultCursorShape = CursorShape.Arrow;
        button.FocusMode = FocusModeEnum.None;
        button.TooltipText = script + " · " + label;
        bool read = result?.State == EnhancedRouteReadCoverage.State.Read;
        button.AddThemeStyleboxOverride("normal", read ? readCardStyle : unreadCardStyle);
        button.AddThemeColorOverride("font_color", new Color(read ? "d5f8f1" : "8fa7ae"));
        button.AddThemeFontSizeOverride("font_size", 16);
        if (position?.MatchesScript(component, script) == true && (passage == null ||
            !position.Ambiguous && position.Segments.Any(s => s.RouteId == passage.Route.Id && s.SegmentIndex == passage.Segment.Index)))
        {
            button.Text = "現在 · " + script + "\n" + label;
            button.AddThemeStyleboxOverride("normal", selectedTabStyle);
            button.AddThemeColorOverride("font_color", new Color("d5f8f1"));
            if (passage == null) currentScriptCard = button;
        }
        return button;
    }
    private void ConfirmStart(string component, string script, string title)
    {
        if (busy) return;
        if (!EnhancedRouteGuideNavigation.CanStart(engine, component, script, out string reason))
        { SetStatus(reason); return; }
        if (engine.State == Wa2EngineMain.GameState.GAME)
        {
            ShowDialog(title);
            dialogBody.AddChild(Wrapped("現在の場面を終了します。保存していない進行は失われます。"));
            var actions = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.End }; dialogBody.AddChild(actions);
            actions.AddChild(Button("戻る", HideDialog));
            actions.AddChild(Button(EnhancedRouteGuideNavigation.ActionLabel(component), () => StartOrdinary(component, script)));
        }
        else StartOrdinary(component, script);
    }
    private async void StartOrdinary(string component, string script)
    {
        bool OwnsRequest() => ReferenceEquals(current, this) && IsOpen;
        if (busy || !OwnsRequest()) return;
        SetStatus("", true, false);
        try
        {
            bool started = await EnhancedRouteGuideNavigation.StartAsync(engine, component, script, OwnsRequest);
            if (!OwnsRequest()) return;
            if (started) CloseCurrent();
            else SetStatus("開始できませんでした。");
        }
        catch (Exception error)
        {
            if (OwnsRequest()) SetStatus(error.Message);
            GD.PushWarning("Route ordinary start: " + error.Message);
        }
    }
    private void AddContexts(IReadOnlyList<Context> contexts, Context chosen, Action<Context> select)
    {
        if (contexts.Count < 2) return;
        var row = new HFlowContainer(); dialogBody.AddChild(row);
        foreach (var context in contexts)
        {
            var button = Button(ContextName(context), () => select(context));
            button.AddThemeFontSizeOverride("font_size", 13);
            if (ReferenceEquals(context, chosen)) button.AddThemeStyleboxOverride("normal", selectedContextStyle);
            row.AddChild(button);
        }
    }
    private void ShowDialog(string title)
    {
        if (!dialogShield.Visible) previousFocus = GetViewport().GuiGetFocusOwner();
        Clear(dialogBody); jumpButtons.Clear(); dialogTitle.Text = title; dialogShield.Show();
        dialogScroll.ScrollVertical = 0;
        FitWindow();
        Callable.From(() => { if (IsInsideTree() && dialogShield.Visible) { FitWindow(); DialogButtons().FirstOrDefault()?.GrabFocus(); } }).CallDeferred();
    }
    private void HideDialog()
    {
        if (busy || dialogShield == null) return;
        dialogShield.Hide();
        if (GodotObject.IsInstanceValid(previousFocus) && previousFocus.IsVisibleInTree()) previousFocus.GrabFocus();
        previousFocus = null;
    }
    private IEnumerable<Button> DialogButtons()
    {
        var pending = new Stack<Node>(); pending.Push(dialogPanel);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is Button button && button.IsVisibleInTree() && !button.Disabled && button.FocusMode != FocusModeEnum.None) yield return button;
            var children = node.GetChildren();
            for (int i = children.Count - 1; i >= 0; i--) pending.Push(children[i]);
        }
    }
    private Label Wrapped(string value, int size = 16)
    { var label = Text(value, size); label.AutowrapMode = TextServer.AutowrapMode.WordSmart; label.SizeFlagsHorizontal = SizeFlags.ExpandFill; return label; }
    private void RefreshAdmission()
    {
        if (closeButton == null) return;
        closeButton.Disabled = busy; returnButton.Hide();
        foreach (var button in chapters.Values) button.Disabled = busy || catalog == null;
        clearRoute.Disabled = busy;
        if (startButton != null)
        {
            string component = chapter == "EE" ? "special" : "base";
            string entry = chapter == "IC" ? "1001" : chapter == "CC" ? "2001" : chapter == "EE" ? "4000" : "3001";
            startButton.Visible = chapter != "EE" || component != OS.GetEnvironment("WA2_TRIAL_COMPONENT");
            startButton.Text = EnhancedRouteGuideNavigation.ActionLabel(component);
            bool admitted = EnhancedRouteGuideNavigation.CanStart(engine, component, entry, out string reason);
            startButton.Disabled = busy || !admitted;
            startButton.TooltipText = reason ?? "";
        }
        foreach (var button in jumpButtons) if (GodotObject.IsInstanceValid(button)) button.Disabled = busy;
    }
    public override void _Input(InputEvent input)
    {
        if (!Visible || input is not InputEventFromWindow from || from.WindowId != GetWindow().GetWindowId()) return;
        if (dialogShield.Visible && input is InputEventKey tab && tab.Pressed && tab.Keycode == Key.Tab)
        {
            var buttons = DialogButtons().ToArray();
            if (buttons.Length > 0)
            {
                int index = Array.FindIndex(buttons, b => ReferenceEquals(b, GetViewport().GuiGetFocusOwner()));
                int next = index < 0 ? (tab.ShiftPressed ? buttons.Length - 1 : 0) :
                    (index + (tab.ShiftPressed ? buttons.Length - 1 : 1)) % buttons.Length;
                buttons[next].GrabFocus();
            }
            GetViewport().SetInputAsHandled(); return;
        }
        if (input is InputEventKey key && key.Pressed && !key.Echo && key.Keycode == Key.Escape ||
            input is InputEventMouseButton mouse && mouse.Pressed && mouse.ButtonIndex == MouseButton.Right)
        {
            GetViewport().SetInputAsHandled();
            if (busy) { if (canCancel) CancelRequested?.Invoke(); }
            else if (dialogShield.Visible) HideDialog(); else CloseCurrent();
        }
    }
    public override void _Process(double delta)
    {
        if (!GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree() || !ReferenceEquals(engine, Wa2EngineMain.Engine)) CloseCurrent();
    }
    private void PublishClosed() { if (exitPublished) return; exitPublished = true; OpenChanged?.Invoke(false); }
    public override void _ExitTree()
    {
        if (ReferenceEquals(current, this)) current = null;
        PublishClosed(); EnhancedRuntime.Changed -= RuntimeChanged;
        if (GodotObject.IsInstanceValid(GetWindow())) GetWindow().SizeChanged -= FitWindow;
        // Child controls are no longer drawing; only resources created by this
        // overlay are released. Shared action icons and installed files remain.
        foreach (var resource in ownedResources) resource.Dispose(); ownedResources.Clear();
        localTheme?.Dispose(); font?.Dispose();
    }
}
