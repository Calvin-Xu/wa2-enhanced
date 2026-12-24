// SPDX-License-Identifier: MIT
// Opt-in presentation preferences, separate from original game/profile state.
using Godot;
using System;
using System.IO;
using System.Text;

public static class EnhancedRuntime
{
    public static bool Available => ProjectSettings.GetSetting("wa2/enhanced", false).AsBool();
    private static bool enabled = true;
    public static bool Enabled => Available && enabled && !EnhancedRouteCoordinator.IsPreparation;
    public static bool NeuralArtwork { get; private set; }
    public static bool ParallelEnglish { get; private set; }
    public static bool VectorText { get; private set; } = true;
    // Zero follows actual window pixels; manual scales are bounded1x..4x.
    public static double RenderScale { get; private set; }
    // Presentation pacing only; the original logical 60 Hz scheduler is unchanged.
    public static int RenderFrameLimit { get; private set; } = 0;
    public static bool RenderVsync { get; private set; } = true;
    public static readonly int[] RenderFrameLimits = { 0, 30, 60, 90, 120, 144, 165, 240 };
    public static int ArtworkScale { get; private set; } = 3;
    public static int OfflineScale { get; private set; } = 3;
    public static string ArtworkFormat { get; private set; } = "webp";
    public static string ScreenshotFormat { get; private set; } = "avif";
    public static int ScreenshotQuality { get; private set; } = 85;
    public static string Model { get; private set; } = "ultrasharp-v2";
    public static readonly string[] Models = { "animesharp-v4", "animesharp-v4-fast", "illustrationjanai-v1", "illustrationjanai-v1-esrgan", "ultrasharp-v2", "ultrasharp-v2-lite" };
    public static readonly string[] ModelLabels = { "AnimeSharp V4", "AnimeSharp V4 Fast", "IllustrationJaNai V1 (DAT2)", "IllustrationJaNai V1 (ESRGAN)", "UltraSharp V2", "UltraSharp V2 Lite" };
    public static string ArtworkPolicy { get; private set; } = "jit";
    public static string ArtworkDirectory { get; private set; }
    public static bool OfflineRunning { get; private set; }
    public static bool QaDiagnostics { get; private set; }
    public static string ParallelJapaneseFont { get; private set; } = "";
    public static string ParallelEnglishFont { get; private set; } = "";
    public static int ParallelJapaneseFontSize { get; private set; } = 24;
    public static int ParallelEnglishFontSize { get; private set; } = 24;
    public static string BacklogJapaneseFont { get; private set; } = "";
    public static string BacklogEnglishFont { get; private set; } = "";
    public static int BacklogJapaneseFontSize { get; private set; } = 24;
    public static int BacklogEnglishFontSize { get; private set; } = 24;
    public static event Action Changed;
    private static bool initialized;
    private static string settingsPath;
    private const int MaxPreferenceBytes = 65536;
    private static readonly Encoding PreferenceEncoding = new UTF8Encoding(false, true);
    private static bool preferencesUnreadable;
    public static string PreferencesWarning { get; private set; }
    public static string PreferredComponent { get; private set; }
    public static string LastComponent { get; private set; }
    public static string ProfileRoot { get; private set; }
    public static void ConfigureLaunch()
    {
        if (!Available) return;
        string component = null, root = null, routePrepare = null, routeArrival = null;
        string[] args = OS.GetCmdlineUserArgs();
        for (int i = 0; i < args.Length; i += 2)
        {
            if (i + 1 >= args.Length) throw new PlayerProfileException("invalid_launch_arguments");
            // Godot 4.5 macOS editor-runtime create_instance appends --path
            // after our user-argument separator on restart. Accept only that
            // final, exact current-project pair; Release retains strict args.
            if (OS.HasFeature("editor") && i==args.Length-2 && args[i]=="--path" &&
                Path.GetFullPath(args[i+1]).TrimEnd(Path.DirectorySeparatorChar)==
                Path.GetFullPath(ProjectSettings.GlobalizePath("res://")).TrimEnd(Path.DirectorySeparatorChar)) continue;
            if (args[i] == "--enhanced-component" && component == null && args[i + 1] is "base" or "special")
                component = args[i + 1];
            else if (args[i] == "--profile-root" && root == null && OS.IsDebugBuild() && Path.IsPathFullyQualified(args[i + 1]))
                root = args[i + 1];
            else if (args[i] == "--route-prepare" && routePrepare == null && Path.IsPathFullyQualified(args[i + 1]))
                routePrepare = args[i + 1];
            else if (args[i] == "--route-arrival" && routeArrival == null && Path.IsPathFullyQualified(args[i + 1]))
                routeArrival = args[i + 1];
            else throw new PlayerProfileException("invalid_launch_arguments");
        }
        if (routePrepare != null && (routeArrival != null || root != null || component != null))
            throw new PlayerProfileException("invalid_route_launch_arguments");
        if (routePrepare != null)
        {
            var job = EnhancedRouteCoordinator.Configure(routePrepare, true);
            component = job.Request.Component; root = Path.Combine(routePrepare, "profile");
        }
        if (routeArrival != null)
        {
            var job = EnhancedRouteCoordinator.Configure(routeArrival, false);
            if (component != job.Request.Component || (root ?? OS.GetUserDataDir()) != job.SourceProfileRoot)
                throw new PlayerProfileException("route_arrival_profile_mismatch");
        }
        PreferredComponent = component ?? LastComponent; ProfileRoot = root;
    }
    public static string[] RestartArguments(string component)
    {
        var args=new System.Collections.Generic.List<string>();
        if(OS.HasFeature("editor"))
        {
            args.Add("--path");args.Add(ProjectSettings.GlobalizePath("res://"));
            if(DisplayServer.GetName()=="headless")args.Add("--headless");
            if(AudioServer.GetDriverName()=="Dummy"){args.Add("--audio-driver");args.Add("Dummy");}
        }
        args.AddRange(new[]{"--","--enhanced-component",component});
        if(ProfileRoot!=null)args.AddRange(new[]{"--profile-root",ProfileRoot});
        return args.ToArray();
    }

    public static void Initialize()
    {
        if (!Available || initialized) return;
        ConfigureLaunch();
        // Native player admission clears inherited WA2_* variables. Retain
        // this bounded debug-only observation preference before that reset.
        QaDiagnostics = OS.IsDebugBuild() && OS.GetEnvironment("WA2_ENHANCED_QA") == "1";
        initialized = true;
        settingsPath = Path.Combine(ProfileRoot ?? OS.GetUserDataDir(), "enhanced.cfg");
        ArtworkDirectory = EnhancedPaths.DefaultArtworkDirectory;
        if (EnhancedRouteCoordinator.IsPreparation)
        { VectorText = false; RenderScale = 1; RenderFrameLimit = 0; RenderVsync = false; return; }
        using var config = new ConfigFile();
        try
        {
            string text = ReadPreferences(settingsPath);
            if (text == null) return;
            if (config.Parse(text) != Error.Ok) throw new IOException("Invalid enhanced preferences");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            // Keep the launcher usable and preserve the unreadable file. This
            // session can use defaults, but cannot replace the user's settings.
            preferencesUnreadable = true;
            PreferencesWarning = "拡張設定を読み込めませんでした。この起動中の変更は保存されません。";
            GD.PushWarning("Enhanced preferences read failed: " + error.GetType().Name);
            return;
        }
        string lastComponent = config.GetValue("launcher", "last_component", "").AsString();
        if (lastComponent is "base" or "special") LastComponent = lastComponent;
        PreferredComponent ??= LastComponent;
        enabled = config.GetValue("presentation", "enabled", true).AsBool();
        VectorText = config.GetValue("presentation", "vector_text", true).AsBool();
        RenderScale = EnhancedRenderScale.ReadSetting(config.GetValue("presentation", "render_scale", 0));
        RenderFrameLimit = ReadRenderFrameLimit(config.GetValue("presentation", "render_frame_limit", 0));
        Variant vsync = config.GetValue("presentation", "render_vsync", true);
        RenderVsync = vsync.VariantType != Variant.Type.Bool || vsync.AsBool();
        ArtworkScale = EnhancedArtworkScale.ReadSetting(config.GetValue("presentation", "artwork_scale", 3));
        OfflineScale = EnhancedArtworkScale.ReadSetting(config.GetValue("presentation", "offline_scale", 3));
        ArtworkFormat = EnhancedArtworkFormat.ReadSetting(config.GetValue("presentation", "artwork_format", "webp"));
        string screenshotFormat = config.GetValue("screenshots", "format", "avif").AsString();
        if (EnhancedScreenshotCodec.IsFormat(screenshotFormat)) ScreenshotFormat = screenshotFormat;
        Variant screenshotQuality = config.GetValue("screenshots", "quality", 85);
        if (screenshotQuality.VariantType == Variant.Type.Int)
            ScreenshotQuality = (int)Math.Clamp(screenshotQuality.AsInt64(), 70, 100);
        // Existing v1 installs selected CUGAN by default. Migrate those to the
        // new explicit Lanczos default rather than silently retaining inference.
        string upscaler = config.GetValue("presentation", "upscaler", "lanczos").AsString();
        NeuralArtwork = Array.IndexOf(Models, upscaler) >= 0;
        ParallelEnglish = config.GetValue("presentation", "parallel_english", false).AsBool();
        string model = NeuralArtwork ? upscaler : config.GetValue("presentation", "model", Model).AsString();
        if (Array.IndexOf(Models, model) >= 0) Model = model;
        string policy = config.GetValue("presentation", "artwork_policy", "jit").AsString();
        if (policy is "jit" or "hybrid" or "offline") ArtworkPolicy = policy;
        string artwork = config.GetValue("presentation", "artwork_directory", ArtworkDirectory).AsString();
        if (Path.IsPathFullyQualified(artwork) && artwork.IndexOf('\0') < 0)
            ArtworkDirectory = Path.GetFullPath(artwork);
        ParallelJapaneseFont = config.GetValue("fonts", "parallel_japanese", "").AsString();
        ParallelEnglishFont = config.GetValue("fonts", "parallel_english", "").AsString();
        BacklogJapaneseFont = config.GetValue("fonts", "backlog_japanese", "").AsString();
        BacklogEnglishFont = config.GetValue("fonts", "backlog_english", "").AsString();
        ParallelJapaneseFontSize = Math.Clamp(config.GetValue("fonts", "parallel_japanese_size", 24).AsInt32(), 12, 72);
        ParallelEnglishFontSize = Math.Clamp(config.GetValue("fonts", "parallel_english_size", 24).AsInt32(), 12, 72);
        BacklogJapaneseFontSize = Math.Clamp(config.GetValue("fonts", "backlog_japanese_size", 24).AsInt32(), 12, 72);
        BacklogEnglishFontSize = Math.Clamp(config.GetValue("fonts", "backlog_english_size", 24).AsInt32(), 12, 72);
        // Companion windows are now one transcript. Preserve an explicitly
        // changed old backlog preference, otherwise carry over parallel fonts.
        BacklogJapaneseFont = config.GetValue("fonts", "transcript_japanese", BacklogJapaneseFont.Length > 0 ? BacklogJapaneseFont : ParallelJapaneseFont).AsString();
        BacklogEnglishFont = config.GetValue("fonts", "transcript_english", BacklogEnglishFont.Length > 0 ? BacklogEnglishFont : ParallelEnglishFont).AsString();
        BacklogJapaneseFontSize = Math.Clamp(config.GetValue("fonts", "transcript_japanese_size", BacklogJapaneseFontSize != 24 ? BacklogJapaneseFontSize : ParallelJapaneseFontSize).AsInt32(), 12, 72);
        BacklogEnglishFontSize = Math.Clamp(config.GetValue("fonts", "transcript_english_size", BacklogEnglishFontSize != 24 ? BacklogEnglishFontSize : ParallelEnglishFontSize).AsInt32(), 12, 72);
    }
    public static void SetEnabled(bool value) { if (!Available) return; Initialize(); enabled = value; ApplyRenderFrameLimit(); Save(); Changed?.Invoke(); }
    internal static int ReadRenderFrameLimit(Variant value) =>
        value.VariantType == Variant.Type.Int && value.AsInt64() is 0 or 30 or 60 or 90 or 120 or 144 or 165 or 240 ? value.AsInt32() : 0;
    public static void ApplyRenderFrameLimit()
    {
        Initialize();
        EnhancedDisplayPacing.ApplyPreferences();
    }
    public static void SetRenderFrameLimit(int value)
    {
        if (!Available || Array.IndexOf(RenderFrameLimits, value) < 0) return;
        Initialize(); RenderFrameLimit = value; ApplyRenderFrameLimit(); Save(); Changed?.Invoke();
    }
    public static void SetRenderVsync(bool value)
    {
        if (!Available) return;
        Initialize(); RenderVsync = value; Save(); Changed?.Invoke();
        // Runtime toggles are unsafe across existing macOS CGL contexts.
        // EnhancedDisplayPacing applies this preference once on the next boot.
    }
    public static void SetNeuralArtwork(bool value) { if (!Available) return; Initialize(); NeuralArtwork = value; Save(); Changed?.Invoke(); }
    public static void SetParallelEnglish(bool value) { if (!Available) return; Initialize(); ParallelEnglish = value; Save(); Changed?.Invoke(); }
    public static void SetVectorText(bool value) { if (!Available) return; Initialize(); VectorText = value; Save(); Changed?.Invoke(); }
    public static void SetRenderScale(double value)
    {
        if (!Available || !EnhancedRenderScale.IsSetting(value)) return;
        Initialize(); RenderScale = value; Save(); Changed?.Invoke();
    }
    public static void SetArtworkScale(int value, bool offline)
    {
        if (!Available || !EnhancedArtworkScale.IsSetting(value)) return;
        Initialize(); if (offline) OfflineScale = value; else ArtworkScale = value;
        Save(); Changed?.Invoke();
    }
    public static void SetArtworkFormat(string value)
    {
        if (!Available || !EnhancedArtworkFormat.IsSetting(value)) return;
        Initialize(); ArtworkFormat = value; Save(); Changed?.Invoke();
    }
    public static void SetScreenshotFormat(string value)
    {
        if (!Available || !EnhancedScreenshotCodec.IsFormat(value)) return;
        Initialize(); ScreenshotFormat = value; Save();
    }
    public static void SetScreenshotQuality(int value)
    {
        if (!Available || value is < 70 or > 100) return;
        Initialize(); ScreenshotQuality = value; Save();
    }
    public static void SetModel(string value)
    {
        if (!Available || Array.IndexOf(Models, value) < 0) return;
        Initialize(); Model = value; Save(); Changed?.Invoke();
    }
    public static void SetUpscaler(string value)
    {
        if (!Available || value != "lanczos" && Array.IndexOf(Models, value) < 0) return;
        Initialize(); NeuralArtwork = value != "lanczos";
        if (NeuralArtwork) Model = value;
        Save(); Changed?.Invoke();
    }
    public static void SetArtworkPolicy(string value)
    { if (value is not ("jit" or "hybrid" or "offline")) return; Initialize(); ArtworkPolicy = value; Save(); Changed?.Invoke(); }
    public static void SetOfflineRunning(bool value) { OfflineRunning = value; Changed?.Invoke(); }
    // Only a successfully admitted component becomes the next launch target.
    // A missing installation / cancelled switch must keep the previous choice.
    public static void RememberStartedComponent(string component)
    {
        if (!Available || component is not ("base" or "special")) return;
        Initialize();
        if (LastComponent == component) return;
        LastComponent = component;
        Save();
    }
    public static void SetFont(string window, bool japanese, string family, int size)
    {
        Initialize(); family = (family ?? "").Trim(); if (family.Length > 1024) return; size = Math.Clamp(size, 12, 72);
        // Merely leaving a text field must not rewrite preferences and trigger
        // every presentation subscriber while music is playing.
        if (window == "parallel" && (japanese
            ? ParallelJapaneseFont == family && ParallelJapaneseFontSize == size
            : ParallelEnglishFont == family && ParallelEnglishFontSize == size) ||
            window == "backlog" && (japanese
            ? BacklogJapaneseFont == family && BacklogJapaneseFontSize == size
            : BacklogEnglishFont == family && BacklogEnglishFontSize == size)) return;
        if (window == "parallel")
        { if (japanese) { ParallelJapaneseFont = family; ParallelJapaneseFontSize = size; }
          else { ParallelEnglishFont = family; ParallelEnglishFontSize = size; } }
        else if (window == "backlog")
        { if (japanese) { BacklogJapaneseFont = family; BacklogJapaneseFontSize = size; }
          else { BacklogEnglishFont = family; BacklogEnglishFontSize = size; } }
        else return;
        Save(); Changed?.Invoke();
    }
    private static void Save()
    {
        Initialize();
        if (!Available || EnhancedRouteCoordinator.IsPreparation || preferencesUnreadable) return;
        using var config = new ConfigFile();
        if (LastComponent is "base" or "special") config.SetValue("launcher", "last_component", LastComponent);
        config.SetValue("presentation", "enabled", Enabled);
        config.SetValue("presentation", "vector_text", VectorText);
        config.SetValue("presentation", "render_scale", RenderScale);
        config.SetValue("presentation", "render_frame_limit", RenderFrameLimit);
        config.SetValue("presentation", "render_vsync", RenderVsync);
        config.SetValue("presentation", "artwork_scale", ArtworkScale);
        config.SetValue("presentation", "offline_scale", OfflineScale);
        config.SetValue("presentation", "artwork_format", ArtworkFormat);
        config.SetValue("screenshots", "format", ScreenshotFormat);
        config.SetValue("screenshots", "quality", ScreenshotQuality);
        config.SetValue("presentation", "neural_artwork", NeuralArtwork);
        config.SetValue("presentation", "parallel_english", ParallelEnglish);
        config.SetValue("presentation", "model", Model);
        config.SetValue("presentation", "upscaler", NeuralArtwork ? Model : "lanczos");
        config.SetValue("presentation", "artwork_policy", ArtworkPolicy);
        config.SetValue("presentation", "artwork_directory", ArtworkDirectory);
        config.SetValue("fonts", "parallel_japanese", ParallelJapaneseFont);
        config.SetValue("fonts", "parallel_english", ParallelEnglishFont);
        config.SetValue("fonts", "parallel_japanese_size", ParallelJapaneseFontSize);
        config.SetValue("fonts", "parallel_english_size", ParallelEnglishFontSize);
        config.SetValue("fonts", "backlog_japanese", BacklogJapaneseFont);
        config.SetValue("fonts", "backlog_english", BacklogEnglishFont);
        config.SetValue("fonts", "backlog_japanese_size", BacklogJapaneseFontSize);
        config.SetValue("fonts", "backlog_english_size", BacklogEnglishFontSize);
        config.SetValue("fonts", "transcript_japanese", BacklogJapaneseFont);
        config.SetValue("fonts", "transcript_english", BacklogEnglishFont);
        config.SetValue("fonts", "transcript_japanese_size", BacklogJapaneseFontSize);
        config.SetValue("fonts", "transcript_english_size", BacklogEnglishFontSize);
        try
        {
            WritePreferences(settingsPath, config.EncodeToText());
            PreferencesWarning = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or EncoderFallbackException)
        {
            PreferencesWarning = "拡張設定を保存できませんでした。保存先と空き容量を確認してください。";
            GD.PushWarning("Enhanced preferences write failed: " + error.GetType().Name);
        }
    }

    internal static string ReadPreferences(string path)
    {
        if (new FileInfo(path).LinkTarget != null) throw new IOException("Enhanced preferences are a link");
        FileStream stream;
        try { stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        using (stream)
        {
            long length = stream.Length;
            if (length < 1 || length > MaxPreferenceBytes) throw new IOException("Enhanced preferences size");
            byte[] bytes = new byte[length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new IOException("Enhanced preferences changed during read");
            return PreferenceEncoding.GetString(bytes).TrimStart('\uFEFF');
        }
    }

    internal static void WritePreferences(string path, string text)
    {
        byte[] bytes = PreferenceEncoding.GetBytes(text);
        if (bytes.Length < 1 || bytes.Length > MaxPreferenceBytes) throw new IOException("Enhanced preferences size");
        string directory = Path.GetDirectoryName(path);
        Directory.CreateDirectory(directory);
        if (new FileInfo(path).LinkTarget != null) throw new IOException("Enhanced preferences are a link");
        string pending = Path.Combine(directory, ".enhanced-pending-" + Guid.NewGuid().ToString("N"));
        bool owned = false;
        try
        {
            using (var stream = new FileStream(pending, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
            {
                owned = true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(pending, path, true);
            owned = false;
        }
        finally
        {
            if (owned) File.Delete(pending);
        }
    }
}

public partial class EnhancedLauncher : Control
{
    public bool ShowSetupChooser { get; set; }
    private bool launchStarted;
    private ColorRect background;
    private Button settingsButton;
    public override void _Ready()
    {
        EnhancedRuntime.Initialize();
        EnhancedDisplayPacing.Attach(GetTree().Root);
        EnhancedSettingsCommands.Attach(this);
        GetTree().Root.TransparentBg = false;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        EnhancedUiTheme.Attach(this);
        // Do not construct or draw the selector on normal subsequent boots.
        // This also removes a frame of launcher UI before the startup splash.
        if (!ShowSetupChooser && EnhancedRuntime.PreferredComponent != null)
        {
            Hide();
            Callable.From(() => Launch(EnhancedRuntime.PreferredComponent)).CallDeferred();
            return;
        }
        background = new ColorRect { Color = EnhancedUiTheme.Background, MouseFilter = MouseFilterEnum.Ignore };
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect); AddChild(background);
        EnhancedUiTheme.Changed += UpdateBackground;
        var panel = new VBoxContainer { Position = new Vector2(240, 150), Size = new Vector2(800, 440) };
        panel.AddThemeConstantOverride("separation", 22); AddChild(panel);
        var title = new Label { Text = "WHITE ALBUM2 Enhanced" }; title.AddThemeFontSizeOverride("font_size", 38); panel.AddChild(title);
        panel.AddChild(new Label { Text = "初回設定：起動するゲームを選択してください。セーブデータは別々に保存されます。", AutowrapMode = TextServer.AutowrapMode.WordSmart });
        foreach (string component in new[] { "base", "special" })
        {
            string selected = component;
            var button = new Button { Text = component == "base" ? "本編  ·  IC / CC / Coda" : "スペシャルコンテンツ  ·  追加シナリオ / デジタルノベル / おまけ", CustomMinimumSize = new Vector2(0, 64) };
            button.Pressed += () => Launch(selected); panel.AddChild(button);
        }
        var enhanced = new CheckButton { Text = "拡張機能を有効にする", ButtonPressed = EnhancedRuntime.Enabled };
        enhanced.Toggled += EnhancedRuntime.SetEnabled; panel.AddChild(enhanced);
        settingsButton = new Button { Text = "拡張設定", Icon = EnhancedUiTheme.ActionIcon("settings"),
            CustomMinimumSize = new Vector2(0, 48) };
        foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus", "disabled" })
            settingsButton.AddThemeColorOverride("icon_" + state + "_color", Colors.White);
        settingsButton.AddThemeConstantOverride("icon_max_width", 24);
        settingsButton.Pressed += () => EnhancedSettingsWindow.Open(this, null); panel.AddChild(settingsButton);
    }
    private void UpdateBackground()
    {
        if (GodotObject.IsInstanceValid(background)) background.Color = EnhancedUiTheme.Background;
        if (GodotObject.IsInstanceValid(settingsButton)) settingsButton.Icon = EnhancedUiTheme.ActionIcon("settings");
    }
    public override void _Input(InputEvent input) => EnhancedSettingsWindow.HandleShortcut(input, this, null);
    private void Launch(string component)
    {
        if (launchStarted) return;
        launchStarted = true;
        Hide();
        EnhancedSettingsWindow.CloseCurrent();
        GetParent().AddChild(new NativePlayerSetup { Name = "NativePlayerSetup", EnhancedComponent = component });
        QueueFree();
    }
    public override void _ExitTree()
    {
        EnhancedUiTheme.Changed -= UpdateBackground;
    }
}

public partial class EnhancedSessionHost : Node
{
    private CanvasLayer toolbarLayer;
    private HBoxContainer toolbar;
    private Control toolbarSurface;
    private Button settingsButton, backlogButton, switchButton, routeButton;
    private float toolbarAlpha;
    private double hoverGrace;
    private Vector2? pointerViewport;
    private Window pointerWindow;
    private int qaHoverEvents;
    private string qaHoverState;
    private Wa2EngineMain engine;
    private EnhancedScreenshot screenshot;
    public override void _Ready()
    {
        pointerWindow = GetWindow();
        pointerWindow.MouseExited += ClearToolbarPointer;
        pointerWindow.FocusExited += ClearToolbarPointer;
        pointerWindow.SizeChanged += ClearToolbarPointer;
        AddChild(new EnhancedLookup { Name = "EnhancedLookup" });
        AddChild(new EnhancedTextWarmup { Name = "EnhancedTextWarmup" });
        AddChild(new EnhancedArtwork { Name = "EnhancedArtwork" });
        screenshot = new EnhancedScreenshot { Name = "EnhancedScreenshot" }; AddChild(screenshot);
        AddChild(new EnhancedRouteCoordinator { Name = "EnhancedRouteCoordinator" });
        toolbarLayer = new CanvasLayer { Layer = 128, Name = "EnhancedFeatureButtons" }; AddChild(toolbarLayer);
        toolbarSurface = new Control { Name = "EnhancedControlsSurface", MouseFilter = Control.MouseFilterEnum.Ignore };
        toolbarSurface.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        EnhancedUiTheme.Attach(toolbarSurface); toolbarLayer.AddChild(toolbarSurface);
        var bar = toolbar = new HBoxContainer { AnchorLeft = 1, AnchorRight = 1, OffsetLeft = -236, OffsetRight = -12,
            OffsetTop = 10, OffsetBottom = 50, Alignment = BoxContainer.AlignmentMode.End,
            MouseFilter = Control.MouseFilterEnum.Pass };
        toolbarSurface.AddChild(bar);
        settingsButton = new Button { Icon = EnhancedUiTheme.ActionIcon("settings"), TooltipText = "拡張設定（⌘,）",
            AccessibilityName = "拡張設定", IconAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(52, 44) };
        EnhancedFeatureIcons.ApplyIconButton(settingsButton, 6, 4);
        settingsButton.AddThemeConstantOverride("icon_max_width", 36);
        settingsButton.Pressed += () => EnhancedSettingsWindow.Open(this, engine); bar.AddChild(settingsButton);
        EnhancedUiTheme.Changed += RefreshToolbarIcons;
        backlogButton = new Button { Icon = EnhancedUiTheme.ActionIcon("history"), TooltipText = "履歴・音声再生",
            AccessibilityName = "履歴・音声再生", IconAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(52, 44) };
        EnhancedFeatureIcons.ApplyIconButton(backlogButton, 6, 4);
        backlogButton.AddThemeConstantOverride("icon_max_width", 36);
        backlogButton.Pressed += () => EnhancedBacklogWindow.Toggle(engine); bar.AddChild(backlogButton);
        routeButton = new Button { Icon = EnhancedUiTheme.ActionIcon("route"), TooltipText = "ルート",
            AccessibilityName = "ルート", IconAlignment = HorizontalAlignment.Center, CustomMinimumSize = new Vector2(52,44) };
        EnhancedFeatureIcons.ApplyIconButton(routeButton,6,4); routeButton.AddThemeConstantOverride("icon_max_width",36);
        routeButton.Pressed += () => EnhancedRouteChartOverlay.Toggle(this,engine); bar.AddChild(routeButton);
        switchButton = new Button { Icon = EnhancedUiTheme.ActionIcon("switch"), TooltipText = "本編・スペシャルコンテンツの切り替え",
            AccessibilityName = "本編・スペシャルコンテンツの切り替え", IconAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(52, 44) };
        EnhancedFeatureIcons.ApplyIconButton(switchButton, 6, 4);
        switchButton.AddThemeConstantOverride("icon_max_width", 36);
        switchButton.Pressed += () => EnhancedSettingsWindow.ConfirmSwitch(this, engine); bar.AddChild(switchButton);
        toolbar.Modulate = new Color(1, 1, 1, 0); toolbar.Hide();
        Callable.From(() => { if (IsInsideTree()) EnhancedSettingsWindow.Prepare(this); }).CallDeferred();
    }
    public override void _Process(double delta)
    {
        if (!EnhancedRuntime.Available) return;
        var current = Wa2EngineMain.Engine;
        if (current == null || !GodotObject.IsInstanceValid(current) || !current.IsInsideTree()) return;
        if (engine != current)
        {
            engine = current;
            // Root input is reverse tree order; host shortcuts precede gameplay.
            GetParent().MoveChild(this, GetParent().GetChildCount() - 1);
        }
        bool gameplay = engine.State == Wa2EngineMain.GameState.GAME;
        backlogButton.Visible = gameplay && EnhancedRuntime.Enabled;
        switchButton.Visible = EnhancedSettingsWindow.IsTitle(engine);
        routeButton.Visible = EnhancedRuntime.Enabled && (gameplay || EnhancedSettingsWindow.IsTitle(engine));
        if (EnhancedRuntime.Enabled && gameplay)
            EnhancedEnglishPanel.ObserveForSession(engine);
        else EnhancedEnglishPanel.CloseForSession();
        bool context = !EnhancedRouteChartOverlay.IsOpen && (gameplay || EnhancedSettingsWindow.IsTitle(engine));
        // Delivered mouse positions and this overlay share one Window viewport.
        // Window screen transforms and CanvasItem screen transforms differ
        // under fullscreen/content scaling; never bridge between those domains.
        Vector2 pointer = pointerViewport.HasValue
            ? toolbarSurface.GetGlobalTransformWithCanvas().AffineInverse() * pointerViewport.Value : new Vector2(-1, -1);
        Vector2 extent = toolbarSurface.Size;
        bool inside = pointerWindow.HasFocus() && pointerViewport.HasValue &&
            new Rect2(Vector2.Zero, extent).HasPoint(pointer);
        Rect2 hoverBounds = ToolbarHoverBounds();
        bool over = inside && hoverBounds
            .HasPoint(toolbar.GetGlobalTransformWithCanvas().AffineInverse() * pointerViewport.Value);
        if (context && over) hoverGrace = 0.55;
        else hoverGrace = Math.Max(0, hoverGrace - delta);
        toolbarAlpha = Mathf.MoveToward(toolbarAlpha, context && hoverGrace > 0 ? 1 : 0, (float)delta * 7);
        toolbar.Visible = toolbarAlpha > 0.01;
        toolbar.Modulate = new Color(1, 1, 1, toolbarAlpha);
        if (EnhancedRuntime.QaDiagnostics)
        {
            string observed = $"{engine.State}|{context}|{over}|{toolbar.Visible}";
            if (qaHoverEvents < 32 && qaHoverState != observed)
            {
                qaHoverState = observed; qaHoverEvents++;
                GD.Print(System.Text.Json.JsonSerializer.Serialize(new { kind = "enhanced_controls", state = engine.State.ToString(),
                    context, over, visible = toolbar.Visible, pointer_x = pointer.X, pointer_y = pointer.Y,
                    hover_x = hoverBounds.Position.X, hover_y = hoverBounds.Position.Y,
                    hover_width = hoverBounds.Size.X, hover_height = hoverBounds.Size.Y,
                    width = extent.X, height = extent.Y, queue_count = engine.UiMgr.UiQueue.Count }));
            }
        }
    }
    private Rect2 ToolbarHoverBounds()
    {
        // Hidden HBoxes do not lay out their children. Their minimum size still
        // reflects each child's Visible flag, theme and icon size. These buttons
        // do not expand horizontally, so this is the end-aligned row's footprint,
        // including before first reveal or after its eligible buttons change.
        Vector2 minimum = toolbar.GetMinimumSize();
        Vector2 size = new(Mathf.Max(toolbar.Size.X, minimum.X), Mathf.Max(toolbar.Size.Y, minimum.Y));
        float left = toolbar.IsLayoutRtl() ? 0 : size.X - minimum.X;
        return new Rect2(new Vector2(left, 0), new Vector2(minimum.X, size.Y)).Grow(16);
    }
    public override void _Input(InputEvent input)
    {
        if (EnhancedSettingsWindow.HandleShortcut(input, this, engine)) return;
        if (EnhancedLookup.InputBlocked(GetWindow())) return;
        if (input is InputEventMouse mouse && engine != null && GodotObject.IsInstanceValid(engine) &&
            mouse.WindowId == pointerWindow.GetWindowId() && mouse.Position.IsFinite()) pointerViewport = mouse.Position;
        if (input is not InputEventKey key || !key.Pressed || key.Echo ||
            engine == null || !GodotObject.IsInstanceValid(engine) ||
            key.WindowId != engine.GetWindow().GetWindowId()) return;
        if (key.Keycode == Key.S && !key.CtrlPressed && !key.MetaPressed && !key.AltPressed && !key.ShiftPressed &&
            pointerWindow.HasFocus() && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
        { if (screenshot.Request(engine)) GetViewport().SetInputAsHandled(); }
        else if (key.Keycode == Key.F9 && EnhancedRuntime.Enabled && engine.State == Wa2EngineMain.GameState.GAME)
        { GetViewport().SetInputAsHandled(); EnhancedBacklogWindow.Toggle(engine); }
        else if (key.Keycode == Key.F8 && EnhancedRuntime.Enabled)
        { GetViewport().SetInputAsHandled(); ToggleLanguages(); }
    }
    private void ToggleLanguages()
    {
        EnhancedRuntime.SetParallelEnglish(!EnhancedRuntime.ParallelEnglish);
        if (engine != null && engine.State == Wa2EngineMain.GameState.GAME)
            EnhancedBacklogWindow.ShowForSession(engine);
    }
    private void ClearToolbarPointer() { pointerViewport = null; hoverGrace = 0; }
    private void RefreshToolbarIcons()
    {
        if (GodotObject.IsInstanceValid(settingsButton)) settingsButton.Icon = EnhancedUiTheme.ActionIcon("settings");
        if (GodotObject.IsInstanceValid(backlogButton)) backlogButton.Icon = EnhancedUiTheme.ActionIcon("history");
        if (GodotObject.IsInstanceValid(switchButton)) switchButton.Icon = EnhancedUiTheme.ActionIcon("switch");
        if (GodotObject.IsInstanceValid(routeButton)) routeButton.Icon = EnhancedUiTheme.ActionIcon("route");
    }
    public override void _ExitTree()
    {
        EnhancedUiTheme.Changed -= RefreshToolbarIcons;
        if (GodotObject.IsInstanceValid(pointerWindow))
        { pointerWindow.MouseExited -= ClearToolbarPointer; pointerWindow.FocusExited -= ClearToolbarPointer; pointerWindow.SizeChanged -= ClearToolbarPointer; }
        EnhancedEnglishPanel.CloseForSession(engine);
        EnhancedSettingsWindow.CloseCurrent();
        EnhancedRouteChartOverlay.CloseCurrent();
    }
}
