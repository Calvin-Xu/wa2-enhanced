// SPDX-License-Identifier: MIT
// Discoverable Enhanced controls. These preferences never alter scenario state.
using Godot;
using System;
using System.IO;
using System.Threading.Tasks;

public partial class EnhancedSettingsWindow : Window
{
    private static EnhancedSettingsWindow current;
    private Wa2EngineMain engine;
    private ProgressBar progress;
    private Label progressLabel;
    private Button startButton, cancelButton, clearCacheButton, clearPinnedButton, refreshStoreButton;
    private Label cacheStatus, storeUsage;
    private Label glyphUsage;
    private Task glyphRefresh;
    private Button clearGlyphsButton;
    private CheckBox bakeBackgrounds, bakeCharacters, bakeUi, bakeGlyphs;
    private bool clearingGlyphs;
    private bool refreshingStore, storeUsageKnown;
    private long pinnedCount, pinnedBytes;
    private Button contentsButton, transcriptButton;
    private CheckButton translationsPreference;
    private CheckButton modePreference, vsyncPreference;
    private OptionButton frameLimitPreference;
    private Label renderResolution, presentationStatus;
    private Label preferencesWarning;
    private OptionButton offlineModel, components;
    private OptionButton artworkScale, offlineScale, artworkFormat;
    private double updateTime;

    // Build controls before gameplay starts. Closing retains their layouts and
    // fonts; Godot recreates the OS window on Show. Session shutdown disposes
    // the retained controls as well.
    public static void Prepare(Node parent)
    {
        EnhancedRuntime.Initialize();
        EnhancedSettingsCommands.Attach(parent);
        if (GodotObject.IsInstanceValid(current)) return;
        EnhancedFlowTrace.Mark("settings.prepare.begin");
        current = new EnhancedSettingsWindow { Visible = false, ForceNative = true,
            Mode = ModeEnum.Windowed, Transient = true, TransientToFocused = true, Exclusive = false,
            ContentScaleMode = ContentScaleModeEnum.Disabled,
            Title = "WHITE ALBUM2 · 拡張設定", Size = new Vector2I(820, 680), MinSize = new Vector2I(700, 580) };
        parent.GetTree().Root.AddChild(current);
        current.Position = parent.GetWindow().Position + new Vector2I(40, 40);
        EnhancedFlowTrace.Mark("settings.prepare.end");
    }
    public static void Open(Node parent, Wa2EngineMain owner)
    {
        EnhancedFlowTrace.Mark("settings.open.begin");
        Prepare(parent);
        current.engine = owner;
        if (!current.Visible)
        {
            current.RefreshStatus();
            _ = current.RefreshStoreUsage();
            _ = current.RefreshGlyphUsage();
        }
        current.Show(); current.GrabFocus();
        EnhancedFlowTrace.Mark("settings.open.end");
    }
    public static bool HandleShortcut(InputEvent input, Node parent, Wa2EngineMain owner)
    {
        if (input is not InputEventKey key || !key.Pressed || key.Echo || key.Keycode != Key.Comma ||
            !key.MetaPressed || key.CtrlPressed || key.AltPressed || key.ShiftPressed ||
            key.WindowId != parent.GetWindow().GetWindowId() || !parent.GetWindow().HasFocus()) return false;
        parent.GetViewport().SetInputAsHandled(); Open(parent, owner); return true;
    }
    public static void CloseCurrent()
    { if (GodotObject.IsInstanceValid(current)) current.QueueFree(); current = null; }
    public override void _Ready()
    {
        CloseRequested += CloseWindow;
        EnhancedUiTheme.Attach(this);
        EnhancedUiTheme.Changed += RefreshActionIcons;
        var margin = new MarginContainer(); margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 20);
        AddChild(margin);
        EnhancedUiTheme.AttachTitlebar(this, margin, 20);
        var layout = new VBoxContainer(); margin.AddChild(layout);
        var heading = new HBoxContainer(); layout.AddChild(heading);
        heading.AddChild(new Label { Text = "拡張設定", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        preferencesWarning = Wrap("");
        preferencesWarning.Hide(); layout.AddChild(preferencesWarning);
        var tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill }; layout.AddChild(tabs);
        var art = Page(tabs, "画像");
        art.AddChild(new Label { Text = "画像の拡大方式" });
        var upscaler = new OptionButton { FitToLongestItem = false, ClipText = true }; upscaler.AddItem("Lanczos · 標準");
        foreach (string name in EnhancedRuntime.ModelLabels) upscaler.AddItem(name);
        upscaler.Selected = EnhancedRuntime.NeuralArtwork ? Array.IndexOf(EnhancedRuntime.Models, EnhancedRuntime.Model) + 1 : 0;
        upscaler.ItemSelected += i => {
            EnhancedRuntime.SetUpscaler(i == 0 ? "lanczos" : EnhancedRuntime.Models[(int)i - 1]);
            RefreshGenerationScales();
        }; art.AddChild(upscaler);
        art.AddChild(Wrap("Lanczos は GPU で直接拡大し、生成画像のキャッシュを使いません。文字と動画の描画方式は変更しません。"));
        art.AddChild(new Label { Text = "シーンの描画解像度" });
        var resolution = new HBoxContainer(); art.AddChild(resolution);
        var autoResolution = new CheckButton { Text = "自動（画面に合わせる）", ButtonPressed = EnhancedRuntime.RenderScale == 0,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var manualResolution = new SpinBox { MinValue = 1, MaxValue = EnhancedRenderScale.Maximum, Step = .25,
            Value = EnhancedRuntime.RenderScale == 0 ? 2 : EnhancedRuntime.RenderScale, Suffix = "×",
            Editable = EnhancedRuntime.RenderScale != 0, CustomMinimumSize = new Vector2(140, 0) };
        resolution.AddChild(autoResolution); resolution.AddChild(manualResolution);
        autoResolution.Toggled += automatic => {
            manualResolution.Editable = !automatic;
            EnhancedRuntime.SetRenderScale(automatic ? 0 : manualResolution.Value);
        };
        manualResolution.ValueChanged += scale => { if (!autoResolution.ButtonPressed) EnhancedRuntime.SetRenderScale(scale); };
        renderResolution = Wrap(""); art.AddChild(renderResolution); UpdateRenderResolution();
        art.AddChild(Wrap("自動は表示ピクセル数に追従します（最大4倍）。手動は1〜4倍で即時に切り替えられます。高い倍率ほどGPUメモリーを使用します。AI画像の生成倍率とは独立した設定です。"));
        art.AddChild(new Label { Text = "描画フレームレートの上限" });
        var frameLimit = frameLimitPreference = new OptionButton { Disabled = !EnhancedRuntime.Enabled };
        foreach (int limit in EnhancedRuntime.RenderFrameLimits)
            frameLimit.AddItem(limit == 0 ? "自動（ディスプレイに同期）" : $"{limit} fps", limit);
        frameLimit.Selected = frameLimit.GetItemIndex(EnhancedRuntime.RenderFrameLimit);
        frameLimit.ItemSelected += index => EnhancedRuntime.SetRenderFrameLimit(frameLimit.GetItemId((int)index));
        art.AddChild(frameLimit);
        art.AddChild(Wrap("自動＋垂直同期ではディスプレイ側の同期に任せます。手動の値は描画速度の上限です。実際の表示速度は画面と処理負荷によります。ゲームの進行速度は変わりません。"));
        var vsync = vsyncPreference = new CheckButton { Text = "垂直同期（再起動後に適用）",
            ButtonPressed = EnhancedRuntime.RenderVsync, Disabled = !EnhancedRuntime.Enabled };
        vsync.Toggled += EnhancedRuntime.SetRenderVsync;
        art.AddChild(vsync);
        art.AddChild(Wrap("通常は有効にしてください。ProMotion／可変リフレッシュレートは macOS とディスプレイが制御します。同期を無効にした自動設定は画面の最大レートを上限にします。"));
        presentationStatus = Wrap(""); art.AddChild(presentationStatus); UpdatePresentationStatus();
        art.AddChild(new Label { Text = "随時生成するAI画像の倍率" });
        artworkScale = ScaleOptions(); art.AddChild(artworkScale);
        artworkScale.ItemSelected += i => EnhancedRuntime.SetArtworkScale((int)i + 2, false);
        art.AddChild(new Label { Text = "生成画像の保存形式" });
        artworkFormat = new OptionButton(); artworkFormat.AddItem("WebP · ロスレス（標準）"); artworkFormat.AddItem("PNG");
        artworkFormat.Selected = EnhancedRuntime.ArtworkFormat == "png" ? 1 : 0;
        artworkFormat.ItemSelected += i => EnhancedRuntime.SetArtworkFormat(i == 0 ? "webp" : "png"); art.AddChild(artworkFormat);
        var policy = new OptionButton();
        policy.FitToLongestItem = false; policy.ClipText = true;
        policy.AddItem("併用（背景は事前生成・立ち絵は随時）");
        policy.AddItem("随時生成"); policy.AddItem("事前生成のみ（未生成は Lanczos）");
        policy.Selected = EnhancedRuntime.ArtworkPolicy == "hybrid" ? 0 : EnhancedRuntime.ArtworkPolicy == "jit" ? 1 : 2;
        policy.ItemSelected += i => EnhancedRuntime.SetArtworkPolicy(i == 0 ? "hybrid" : i == 1 ? "jit" : "offline"); art.AddChild(policy);
        Location(art, "画像ストア", EnhancedRuntime.ArtworkDirectory);
        art.AddChild(Wrap("随時生成と事前生成は同じ画像を共有します。事前生成した画像は保持され、随時生成の一時画像だけが容量上限（1 GiB）に従って自動整理されます。"));
        storeUsage = new Label { Text = "使用量を確認しています…", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        art.AddChild(storeUsage);
        var storageActions = new HBoxContainer(); art.AddChild(storageActions);
        clearCacheButton = new Button { Text = "一時画像を消去" };
        clearCacheButton.Pressed += () => ClearArtworkCache(false); storageActions.AddChild(clearCacheButton);
        clearPinnedButton = new Button { Text = "保持済み画像を削除…" };
        clearPinnedButton.Pressed += ConfirmClearPinned; storageActions.AddChild(clearPinnedButton);
        refreshStoreButton = new Button { Text = "使用量を更新" };
        refreshStoreButton.Pressed += async () => await RefreshStoreUsage(); storageActions.AddChild(refreshStoreButton);
        cacheStatus = Wrap("一時画像の消去では、保持済みの事前生成画像は削除されません。"); art.AddChild(cacheStatus);
        art.AddChild(new HSeparator()); art.AddChild(new Label { Text = "画像・文字の事前生成" });
        var selectors = new HBoxContainer(); art.AddChild(selectors);
        offlineModel = new OptionButton { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, FitToLongestItem = false, ClipText = true, CustomMinimumSize = new Vector2(240, 0) };
        foreach (string name in EnhancedRuntime.ModelLabels) offlineModel.AddItem(name);
        offlineModel.Selected = Math.Max(0, Array.IndexOf(EnhancedRuntime.Models, EnhancedRuntime.Model)); selectors.AddChild(offlineModel);
        offlineModel.ItemSelected += _ => RefreshGenerationScales();
        components = new OptionButton { FitToLongestItem = false, ClipText = true, CustomMinimumSize = new Vector2(160, 0) }; foreach (string name in new[] { "両方", "本編", "スペシャルコンテンツ" }) components.AddItem(name); selectors.AddChild(components);
        var categories = new HFlowContainer(); art.AddChild(categories);
        CheckBox Category(string text, bool selected)
        {
            var box = new CheckBox { Text = text, ButtonPressed = selected };
            box.Toggled += _ => RefreshGenerationControls(); categories.AddChild(box); return box;
        }
        bakeBackgrounds = Category("背景・CG", true);
        bakeCharacters = Category("立ち絵", false);
        bakeUi = Category("メニュー・アイコン", false);
        bakeGlyphs = Category("文字・影（3倍）", true);
        art.AddChild(new Label { Text = "事前生成するAI画像の倍率" });
        offlineScale = ScaleOptions(); art.AddChild(offlineScale);
        offlineScale.ItemSelected += i => EnhancedRuntime.SetArtworkScale((int)i + 2, true);
        RefreshGenerationScales();
        art.AddChild(Wrap("4倍モデルは2・3・4倍の画像を保存できます。2倍モデルは2倍のみです。倍率の切り替えで以前の画像を消去しません。モデル・倍率・保存形式ごとに画像を保持します。"));
        art.AddChild(Wrap("同じ画像がストアにあれば再生成せずに保持対象にします。中断後も再開できます。生成中はゲーム内の随時生成を一時停止し、キャンセルは処理の区切りで反映されます。"));
        art.AddChild(Wrap("文字・ルビ・影を先に準備し、その後に画像を生成します。文字はロスレスで保存し、次回起動や通常の文字描画でも再利用します。画像モデルの倍率には依存しません。"));
        var actions = new HBoxContainer(); art.AddChild(actions);
        startButton = new Button { Text = "生成を開始・再開" };
        startButton.Pressed += () => {
            string selectedRoles = SelectedGenerationRoles();
            if (selectedRoles.Length == 0 && !bakeGlyphs.ButtonPressed) return;
            EnhancedOfflineJob.Start(this, EnhancedRuntime.Models[offlineModel.Selected],
                components.Selected == 0 ? "both" : components.Selected == 1 ? "base" : "special",
                selectedRoles.Length == 0 ? "glyphs" : selectedRoles, bakeGlyphs.ButtonPressed);
        }; actions.AddChild(startButton);
        cancelButton = new Button { Text = "キャンセル", Disabled = true }; cancelButton.Pressed += EnhancedOfflineJob.Cancel; actions.AddChild(cancelButton);
        progress = new ProgressBar { ShowPercentage = true, CustomMinimumSize = new Vector2(0, 25) }; art.AddChild(progress);
        progressLabel = Wrap("準備完了"); art.AddChild(progressLabel);
        var fonts = Page(tabs, "文字");
        var vectorText = new CheckButton { Text = "ゲームの文字をベクターフォントで描画する", ButtonPressed = EnhancedRuntime.VectorText };
        vectorText.Toggled += EnhancedRuntime.SetVectorText; fonts.AddChild(vectorText);
        fonts.AddChild(Wrap("本文は FOT-Seurat Pro M、ルビは FOT-Seurat Pro DB、日時・番号は専用フォントを使用します。元の字間・改行・文字送りを保ちます。対応しない字形やフォントがない場合は元の文字画像を使います。"));
        Location(fonts, "ゲーム用フォント", EnhancedVectorText.FontDirectory);
        Location(fonts, "文字・影キャッシュ", EnhancedGlyphStore.DirectoryPath);
        glyphUsage = Wrap(""); fonts.AddChild(glyphUsage);
        clearGlyphsButton = new Button { Text = "文字・影キャッシュを消去" };
        clearGlyphsButton.Pressed += ClearGlyphCache; fonts.AddChild(clearGlyphsButton);
        fonts.AddChild(Wrap("事前生成と随時生成で共有します。消去後は必要な文字を再生成します。元のフォントとゲームの文字画像は残ります。"));
        fonts.AddChild(Wrap("フォント名、またはフォントファイルの絶対パスを指定できます。空欄の場合は FOT-Seurat Pro M を使います。変更は履歴ウィンドウに反映されます。"));
        Fonts(fonts, "履歴ウィンドウ", "backlog", true, EnhancedRuntime.BacklogJapaneseFont, EnhancedRuntime.BacklogJapaneseFontSize);
        Fonts(fonts, "", "backlog", false, EnhancedRuntime.BacklogEnglishFont, EnhancedRuntime.BacklogEnglishFontSize);
        MiningPage(tabs);
        var general = Page(tabs, "拡張機能");
        var mode = modePreference = new CheckButton { Text = "拡張機能を有効にする", ButtonPressed = EnhancedRuntime.Enabled };
        mode.Toggled += value => { EnhancedRuntime.SetEnabled(value); frameLimit.Disabled = !value; vsync.Disabled = !value; }; general.AddChild(mode);
        var parallel = translationsPreference = new CheckButton { Text = "履歴の日本語の下に翻訳を表示する", ButtonPressed = EnhancedRuntime.ParallelEnglish };
        parallel.Toggled += EnhancedRuntime.SetParallelEnglish; general.AddChild(parallel);
        var backlog = transcriptButton = new Button { Text = "履歴を開く・閉じる", Icon = EnhancedUiTheme.ActionIcon("history"),
            Disabled = !GodotObject.IsInstanceValid(engine) || engine.State != Wa2EngineMain.GameState.GAME };
        backlog.Pressed += () => EnhancedBacklogWindow.Toggle(engine); general.AddChild(backlog);
        var change = contentsButton = new Button { Text = "本編・スペシャルコンテンツを切り替える", Icon = EnhancedUiTheme.ActionIcon("switch"),
            Disabled = !IsTitle(engine) };
        change.Pressed += () => ConfirmSwitch(this, engine); general.AddChild(change);
        foreach (var button in new[] { transcriptButton, contentsButton })
        {
            button.AddThemeConstantOverride("icon_max_width", 24);
            foreach (string state in new[] { "normal", "hover", "pressed", "hover_pressed", "focus" })
                button.AddThemeColorOverride("icon_" + state + "_color", Colors.White);
            button.AddThemeColorOverride("icon_disabled_color", new Color(1, 1, 1, .4f));
        }
        Location(general, "スクリーンショットの保存先", EnhancedScreenshot.DirectoryPath);
        general.AddChild(new Label { Text = "スクリーンショットの保存形式" });
        var screenshotFormat = new OptionButton { Name = "ScreenshotFormat" };
        screenshotFormat.AddItem("AVIF（高効率圧縮）");
        screenshotFormat.AddItem("HEIC（macOS 標準の高効率圧縮）");
        screenshotFormat.AddItem("WebP（高画質・小さいファイル）");
        screenshotFormat.AddItem("WebP（ロスレス・画質を完全に保持）");
        screenshotFormat.AddItem("PNG（ロスレス）");
        string[] screenshotFormats = EnhancedScreenshotCodec.Formats;
        for (int i = 0; i < screenshotFormats.Length; i++) screenshotFormat.SetItemMetadata(i, screenshotFormats[i]);
        screenshotFormat.Selected = Array.IndexOf(screenshotFormats, EnhancedRuntime.ScreenshotFormat);
        general.AddChild(screenshotFormat);
        var screenshotQuality = new SpinBox { Name = "ScreenshotQuality", MinValue = 70, MaxValue = 100,
            Step = 1, Value = EnhancedRuntime.ScreenshotQuality, Prefix = "画質", Suffix = "%",
            Editable = EnhancedScreenshotCodec.IsLossy(EnhancedRuntime.ScreenshotFormat) };
        screenshotFormat.ItemSelected += index => {
            EnhancedRuntime.SetScreenshotFormat(screenshotFormats[index]);
            screenshotQuality.Editable = EnhancedScreenshotCodec.IsLossy(EnhancedRuntime.ScreenshotFormat);
        };
        screenshotQuality.ValueChanged += value => EnhancedRuntime.SetScreenshotQuality((int)value);
        general.AddChild(screenshotQuality);
        general.AddChild(Wrap("ゲーム画面の右上にマウスを重ねると拡張機能のボタンが表示されます。⌘, で拡張設定、F8 で翻訳を切り替え、F9 で履歴を開けます。S で操作ボタンを除いたゲーム画面（台詞を含む）を保存できます。圧縮と保存はバックグラウンドで行います。ゲームの切り替えはタイトル画面で行えます。"));
        _ = RefreshStoreUsage();
        _ = RefreshGlyphUsage();
    }
    public override void _Input(InputEvent input)
    {
        if (HandleShortcut(input, this, engine)) return;
        if (input is InputEventKey key && key.WindowId == GetWindowId() && key.Pressed && !key.Echo &&
            key.Keycode == Key.Escape)
        { SetInputAsHandled(); CloseWindow(); }
    }
    private void CloseWindow()
    {
        // A retained hidden Window still owns its child Controls. Close its
        // dictionary overlays so an invisible popup cannot block gameplay.
        EnhancedLookup.CloseWindow(this);
        Hide();
    }
    private static VBoxContainer Page(TabContainer tabs, string title)
    {
        var scroll = new ScrollContainer { Name = title, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; tabs.AddChild(scroll);
        var box = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        box.AddThemeConstantOverride("separation", 14); scroll.AddChild(box); return box;
    }
    private static OptionButton ScaleOptions()
    {
        var options = new OptionButton();
        foreach (int scale in new[] { 2, 3, 4 }) options.AddItem(scale + "×");
        return options;
    }
    private void RefreshGenerationScales()
    {
        void SelectScale(OptionButton options, string model, int preference)
        {
            if (options == null) return;
            int native = EnhancedArtworkScale.Native(model);
            options.SetItemDisabled(1, native < 3); options.SetItemDisabled(2, native < 4);
            options.Selected = EnhancedArtworkScale.Effective(model, preference) - 2;
            options.TooltipText = $"このモデルは最大{native}倍の生成に対応しています。";
        }
        SelectScale(artworkScale, EnhancedRuntime.Model, EnhancedRuntime.ArtworkScale);
        if (offlineModel != null) SelectScale(offlineScale, EnhancedRuntime.Models[offlineModel.Selected], EnhancedRuntime.OfflineScale);
    }
    private string SelectedGenerationRoles()
    {
        var selected = new System.Collections.Generic.List<string>(4);
        if (bakeBackgrounds?.ButtonPressed == true) { selected.Add("background"); selected.Add("cg"); }
        if (bakeCharacters?.ButtonPressed == true) selected.Add("character");
        if (bakeUi?.ButtonPressed == true) selected.Add("ui");
        return string.Join(",", selected);
    }
    private void RefreshGenerationControls()
    {
        if (startButton == null) return;
        bool running = EnhancedRuntime.OfflineRunning;
        bool artwork = SelectedGenerationRoles().Length > 0;
        startButton.Disabled = running || EnhancedArtwork.ClearingCache || EnhancedVectorText.ClearingCache || clearingGlyphs ||
            !artwork && !bakeGlyphs.ButtonPressed;
        offlineModel.Disabled = offlineScale.Disabled = components.Disabled = running || !artwork;
        foreach (var category in new[] { bakeBackgrounds, bakeCharacters, bakeUi, bakeGlyphs }) category.Disabled = running;
    }
    private static void RevealDirectory(string path)
    {
        // Missing generated folders need not exist before first use. Reveal
        // the nearest existing parent without creating data as a UI side effect.
        if (!Path.IsPathFullyQualified(path)) return;
        string folder = path;
        while (!Directory.Exists(folder))
        { folder = Path.GetDirectoryName(folder); if (string.IsNullOrEmpty(folder)) return; }
        OS.ShellShowInFileManager(folder, true);
    }
    private static void Location(VBoxContainer parent, string label, string path)
    {
        parent.AddChild(new Label { Text = label });
        var row = new HBoxContainer(); parent.AddChild(row);
        row.AddChild(new LineEdit { Text = path, TooltipText = path, Editable = false,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        var reveal = new Button { Text = "開く", TooltipText = label + "の場所を開く" };
        reveal.Pressed += () => RevealDirectory(path); row.AddChild(reveal);
    }
    private void MiningPage(TabContainer tabs)
    {
        EnhancedLookupSettings.Initialize();
        var page = Page(tabs, "辞書・Anki");
        page.AddChild(Wrap("ゲーム中や履歴の日本語にマウスを重ね、Shift を押すと辞書を引けます。語釈の中でも同じ操作で調べられます。"));
        var enabled = new CheckButton { Text = "ポップアップ辞書を有効にする", ButtonPressed = EnhancedLookupSettings.Enabled }; page.AddChild(enabled);
        var modifier = new OptionButton(); foreach (string text in new[] { "Shift（標準）", "Control", "Alt / Option", "キーを押さずに調べる" }) modifier.AddItem(text);
        string[] keys = { "shift", "ctrl", "alt", "none" }; modifier.Selected = Math.Max(0, Array.IndexOf(keys, EnhancedLookupSettings.Modifier)); page.AddChild(modifier);
        LineEdit Field(string title, string value)
        {
            page.AddChild(new Label { Text = title });
            var edit = new LineEdit { Text = value, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; page.AddChild(edit); return edit;
        }
        var database = Field("Memento の共有辞書データベース（読み取り専用）", EnhancedLookupSettings.DictionaryPath);
        Location(page, "活用形の検索データ", EnhancedLookupSettings.DeconjugationDataPath);
        var ankiConfig = Field("Memento の Anki 設定（Mining-475ae）", EnhancedLookupSettings.AnkiConfig);
        var gameDeck = Field("ゲームから登録するデッキ（空欄なら Memento の設定を使用）", EnhancedLookupSettings.GameDeck);
        var recursiveDeck = Field("語釈・手入力から登録する別のデッキ", EnhancedLookupSettings.RecursiveDeck);
        var recursive = new CheckButton { Text = "語釈の中でも辞書を引けるようにする", ButtonPressed = EnhancedLookupSettings.RecursiveLookups }; page.AddChild(recursive);
        var captures = new CheckButton { Text = "過去の台詞に対応する画面を保存する", ButtonPressed = EnhancedLookupSettings.CaptureHistory }; page.AddChild(captures);
        page.AddChild(new Label { Text = "履歴画像のキャッシュ容量" });
        var cache = new SpinBox { MinValue = 32, MaxValue = 2048, Step = 32, Value = EnhancedLookupSettings.SceneCacheMiB, Suffix = "MiB" }; page.AddChild(cache);
        page.AddChild(new Label { Text = "辞書の文字" });
        var fontRow = new HBoxContainer(); page.AddChild(fontRow);
        var lookupFont = new LineEdit { Text = EnhancedLookupSettings.FontFamily, PlaceholderText = EnhancedCompanionFont.DefaultJapaneseFamily + "（標準）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; fontRow.AddChild(lookupFont);
        var lookupSize = new SpinBox { MinValue = 12, MaxValue = 72, Step = 1, Value = EnhancedLookupSettings.FontSize, Suffix = "px" }; fontRow.AddChild(lookupSize);
        page.AddChild(Wrap("辞書のフォント名またはフォントファイルの絶対パスを指定できます。画面の保存には台詞も含まれます。画像が残っていない履歴には別の場面の画像を使いません。語釈から登録する場合はゲームの画像・台詞音声・翻訳を付けません。登録先のデッキは Anki であらかじめ作成してください。"));
        void SaveMining() => EnhancedLookupSettings.Update(enabled.ButtonPressed, keys[modifier.Selected], database.Text,
            ankiConfig.Text, recursiveDeck.Text, recursive.ButtonPressed, captures.ButtonPressed, gameDeck.Text, (int)cache.Value,
            lookupFont.Text, (int)lookupSize.Value);
        enabled.Toggled += _ => SaveMining(); modifier.ItemSelected += _ => SaveMining();
        recursive.Toggled += _ => SaveMining(); captures.Toggled += _ => SaveMining();
        cache.ValueChanged += _ => SaveMining();
        lookupFont.TextChanged += _ => SaveMining(); lookupSize.ValueChanged += _ => SaveMining();
        foreach (var field in new[] { database, ankiConfig, gameDeck, recursiveDeck })
        { field.TextSubmitted += _ => SaveMining(); field.FocusExited += SaveMining; }
        var actions = new HBoxContainer(); page.AddChild(actions);
        var testLookup = new Button { Text = "辞書を開く" }; actions.AddChild(testLookup);
        testLookup.Pressed += () => EnhancedLookup.OpenManual(this, engine);
        var testAnki = new Button { Text = "Anki の接続を確認" }; actions.AddChild(testAnki);
        var state = Wrap(""); page.AddChild(state);
        testAnki.Pressed += async () =>
        {
            SaveMining();
            testAnki.Disabled = true;
            try
            {
                var profile = EnhancedAnki.LoadMementoDefaults(EnhancedLookupSettings.AnkiConfig);
                using var client = new EnhancedAnki.Client(profile);
                var draft = EnhancedAnki.Prepare(profile, new EnhancedAnki.Term { Expression = "日本語", Reading = "にほんご" },
                    new EnhancedAnki.Context { Sentence = "日本語", SelectionLength = 3, Recursive = true },
                    string.IsNullOrWhiteSpace(EnhancedLookupSettings.GameDeck) ? profile.Deck : EnhancedLookupSettings.GameDeck);
                var result = await client.CheckAsync(draft);
                if (GodotObject.IsInstanceValid(state)) state.Text = JapaneseAnkiStatus(result, profile, draft);
            }
            catch (Exception) { if (GodotObject.IsInstanceValid(state)) state.Text = "接続できません。AnkiConnect が入った Anki を起動し、Memento の接続設定を確認してください。"; }
            finally { if (GodotObject.IsInstanceValid(testAnki)) testAnki.Disabled = false; }
        };
    }
    private static string JapaneseAnkiStatus(EnhancedAnki.CheckResult result, EnhancedAnki.Profile profile, EnhancedAnki.Draft draft)
    {
        if (result.Version < 6) return "AnkiConnect 6 以降が必要です。";
        if (!System.Linq.Enumerable.Contains(result.Decks, draft.Deck, StringComparer.Ordinal))
            return "Anki に接続できました。指定されたデッキが見つかりません。既存のデッキ名を設定してください。";
        if (!System.Linq.Enumerable.Contains(result.Models, draft.Model, StringComparer.Ordinal))
            return "Anki に接続できました。Memento で指定されたノートタイプが見つかりません。";
        if (result.Duplicate) return "Anki に接続できました。この確認用の語は重複判定により登録できません。";
        if (!result.Ready) return "Anki に接続できました。ノートの項目設定または必要な添付データを確認してください。";
        return "接続を確認しました · " + profile.Model;
    }
    private static Label Wrap(string text) => new() { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private static void Fonts(VBoxContainer page, string title, string window, bool japanese, string family, int size)
    {
        if (title.Length > 0) page.AddChild(new Label { Text = title });
        var row = new HBoxContainer(); page.AddChild(row);
        row.AddChild(new Label { Text = japanese ? "日本語" : "翻訳", CustomMinimumSize = new Vector2(100, 0) });
        var font = new LineEdit { Text = family, PlaceholderText = EnhancedCompanionFont.DefaultJapaneseFamily + "（標準）", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; row.AddChild(font);
        var value = new SpinBox { MinValue = 12, MaxValue = 72, Step = 1, Value = size, Suffix = "px" }; row.AddChild(value);
        font.TextSubmitted += name => EnhancedRuntime.SetFont(window, japanese, name, (int)value.Value);
        font.FocusExited += () => EnhancedRuntime.SetFont(window, japanese, font.Text, (int)value.Value);
        value.ValueChanged += number => EnhancedRuntime.SetFont(window, japanese, font.Text, (int)number);
    }
    private static string StorageSize(long bytes) => bytes >= (1L << 30)
        ? $"{bytes / (double)(1L << 30):0.##} GiB" : bytes >= (1L << 20)
        ? $"{bytes / (double)(1L << 20):0.##} MiB" : bytes > 0
        ? $"{bytes / 1024.0:0.##} KiB" : "0 B";
    private async Task RefreshStoreUsage()
    {
        if (refreshingStore) return;
        refreshingStore = true;
        if (GodotObject.IsInstanceValid(refreshStoreButton)) refreshStoreButton.Disabled = true;
        try
        {
            var usage = await EnhancedArtwork.ArtworkStoreStatusAsync();
            pinnedCount = usage.PinnedCount; pinnedBytes = usage.PinnedBytes; storeUsageKnown = true;
            if (GodotObject.IsInstanceValid(storeUsage))
                storeUsage.Text = $"一時：{usage.TemporaryCount:N0} 枚 · {StorageSize(usage.TemporaryBytes)}　保持済み：{pinnedCount:N0} 枚 · {StorageSize(pinnedBytes)}";
        }
        catch (Exception)
        {
            storeUsageKnown = false;
            if (GodotObject.IsInstanceValid(storeUsage)) storeUsage.Text = "使用量を確認できませんでした。保存先を確認してください。";
        }
        finally
        {
            refreshingStore = false;
            if (GodotObject.IsInstanceValid(refreshStoreButton)) refreshStoreButton.Disabled = EnhancedArtwork.ClearingCache;
        }
    }
    private void ConfirmClearPinned()
    {
        if (EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache) return;
        string amount = storeUsageKnown ? $"\n最後の確認：{pinnedCount:N0} 枚 · {StorageSize(pinnedBytes)}" : "";
        var confirm = new ConfirmationDialog { Title = "", Borderless = true, OkButtonText = "削除する", CancelButtonText = "キャンセル",
            DialogAutowrap = true, DialogText = "すべてのモデル・倍率の保持済み画像を削除します。" + amount +
                "\n元のゲーム画像と一時画像は残ります。\n必要な画像は再生成できます。削除しますか？" };
        EnhancedUiTheme.Attach(confirm); AddChild(confirm);
        confirm.GetLabel().AutowrapMode = TextServer.AutowrapMode.WordSmart;
        confirm.Confirmed += () => { confirm.QueueFree(); ClearArtworkCache(true); };
        confirm.Canceled += confirm.QueueFree;
        confirm.PopupCentered(new Vector2I(640, 280));
    }
    private Task RefreshGlyphUsage()
    {
        if (glyphRefresh is { IsCompleted: false }) return glyphRefresh;
        return glyphRefresh = ReadGlyphUsage();
    }
    private async Task ReadGlyphUsage()
    {
        try
        {
            var usage = await EnhancedGlyphStore.GetUsageAsync(EnhancedGlyphStore.DirectoryPath);
            if (GodotObject.IsInstanceValid(glyphUsage)) glyphUsage.Text = $"{usage.Files:N0} 項目 · {StorageSize(usage.Bytes)}";
        }
        catch (Exception)
        { if (GodotObject.IsInstanceValid(glyphUsage)) glyphUsage.Text = "文字キャッシュの使用量を確認できませんでした。"; }
    }
    private async void ClearGlyphCache()
    {
        if (clearingGlyphs || EnhancedVectorText.ClearingCache || EnhancedRuntime.OfflineRunning) return;
        clearingGlyphs = true;
        clearGlyphsButton.Disabled = startButton.Disabled = true;
        try
        {
            await EnhancedVectorText.ClearPersistentCacheAsync();
            // A census begun before removal cannot supply its final status.
            if (glyphRefresh != null) await glyphRefresh;
            if (GodotObject.IsInstanceValid(glyphUsage)) await RefreshGlyphUsage();
        }
        catch (Exception)
        { if (GodotObject.IsInstanceValid(glyphUsage)) glyphUsage.Text = "文字キャッシュを消去できませんでした。生成が終わってから再試行してください。"; }
        finally { clearingGlyphs = false; }
    }
    private async void ClearArtworkCache(bool pinned)
    {
        if (EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache) return;
        clearCacheButton.Disabled = clearPinnedButton.Disabled = startButton.Disabled = true;
        cacheStatus.Text = pinned ? "保持済み画像を削除しています…" : "一時画像を消去しています…";
        try
        {
            string message = await EnhancedArtwork.ClearGeneratedCacheAsync(pinned);
            if (GodotObject.IsInstanceValid(cacheStatus)) cacheStatus.Text = message;
            if (IsInsideTree()) await RefreshStoreUsage();
        }
        catch (Exception)
        { if (GodotObject.IsInstanceValid(cacheStatus)) cacheStatus.Text = "キャッシュを消去できませんでした。処理中の生成がないか確認してください。"; }
        finally
        {
            if (GodotObject.IsInstanceValid(clearCacheButton)) clearCacheButton.Disabled = EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache;
            if (GodotObject.IsInstanceValid(clearPinnedButton)) clearPinnedButton.Disabled = EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache;
            if (GodotObject.IsInstanceValid(startButton)) RefreshGenerationControls();
        }
    }
    public override void _Process(double delta)
    {
        if (!Visible) return;
        updateTime += delta; if (updateTime < 0.5 || progressLabel == null) return; updateTime = 0;
        RefreshStatus();
    }
    private void RefreshStatus()
    {
        preferencesWarning.Text = EnhancedRuntime.PreferencesWarning ?? "";
        preferencesWarning.Visible = preferencesWarning.Text.Length != 0;
        UpdateRenderResolution();
        UpdatePresentationStatus();
        RefreshGenerationControls(); cancelButton.Disabled = !EnhancedRuntime.OfflineRunning;
        clearCacheButton.Disabled = EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache;
        clearPinnedButton.Disabled = EnhancedRuntime.OfflineRunning || EnhancedArtwork.ClearingCache;
        refreshStoreButton.Disabled = refreshingStore || EnhancedArtwork.ClearingCache;
        artworkFormat.Disabled = EnhancedRuntime.OfflineRunning;
        clearGlyphsButton.Disabled = EnhancedRuntime.OfflineRunning || EnhancedVectorText.ClearingCache || clearingGlyphs;
        RefreshSessionControls();
        var status = EnhancedOfflineJob.Status();
        progress.MaxValue = Math.Max(1, status.Total); progress.Value = status.Completed;
        progressLabel.Text = status.Text;
    }
    private void RefreshSessionControls()
    {
        contentsButton.Disabled = !IsTitle(engine);
        transcriptButton.Disabled = !GodotObject.IsInstanceValid(engine) || engine.State != Wa2EngineMain.GameState.GAME;
        translationsPreference.SetPressedNoSignal(EnhancedRuntime.ParallelEnglish);
        modePreference.SetPressedNoSignal(EnhancedRuntime.Enabled);
        frameLimitPreference.Disabled = vsyncPreference.Disabled = !EnhancedRuntime.Enabled;
        frameLimitPreference.Selected = frameLimitPreference.GetItemIndex(EnhancedRuntime.RenderFrameLimit);
        vsyncPreference.SetPressedNoSignal(EnhancedRuntime.RenderVsync);
    }
    private void UpdateRenderResolution()
    {
        if (renderResolution == null) return;
        Vector2I size = EnhancedArtwork.SceneRenderSize;
        renderResolution.Text = !EnhancedRuntime.Enabled ? "拡張機能が無効です。" : size == Vector2I.Zero
            ? "ゲームの起動後に適用されます。"
            : FormattableString.Invariant($"現在：{size.X} × {size.Y}（{size.X / 1280.0:0.##}倍）");
    }
    private void UpdatePresentationStatus()
    {
        if (presentationStatus == null) return;
        string source = EnhancedDisplayPacing.ScreenMaximumSource;
        string screen = source == "fallback" ? "画面情報なし（60 fpsを使用）"
            : $"画面の{(source == "NSScreen" ? "最大" : "公称")}レート：{EnhancedDisplayPacing.ScreenMaximum} Hz";
        string limit = Engine.MaxFps == 0 ? "同期に追従" : $"{Engine.MaxFps} fps 上限";
        string sync = EnhancedDisplayPacing.ActiveVsync ? "有効" : "無効";
        presentationStatus.Text = $"{screen} · {limit}\n現在の垂直同期：{sync}" +
            (EnhancedDisplayPacing.RestartRequired ? "\n垂直同期の変更は、ゲームを起動し直すと反映されます。" : "");
    }
    public static void ConfirmSwitch(Node parent, Wa2EngineMain owner)
    {
        if (!IsTitle(owner)) return;
        var confirm = new ConfirmationDialog { Title = "ゲームの切り替え", OkButtonText = "切り替える", CancelButtonText = "キャンセル", DialogAutowrap = true,
            DialogText = "もう一方のゲームを起動し直します。\n保存していない進行は失われます。切り替えますか？" };
        EnhancedUiTheme.Attach(confirm);
        parent.AddChild(confirm); confirm.Confirmed += () =>
        {
            confirm.QueueFree();
            // The title can lose ownership while the native dialog is open.
            if (!ReferenceEquals(owner, Wa2EngineMain.Engine) || !IsTitle(owner)) return;
            EnhancedOfflineJob.Cancel();
            EnhancedBacklogWindow.CloseForSession(owner); EnhancedEnglishPanel.CloseForSession(owner);
            string next = OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" ? "special" : "base";
            OS.SetRestartOnExit(true, EnhancedRuntime.RestartArguments(next));
            // The ordinary coordinator flushes once, drains audio and lets the
            // native fullscreen transition finish before the process restarts.
            TrialQuit.Request(parent, "enhanced_component_switch");
        };
        confirm.Canceled += confirm.QueueFree; confirm.PopupCentered(new Vector2I(560, 180));
    }
    public static bool IsTitle(Wa2EngineMain owner) => GodotObject.IsInstanceValid(owner) &&
        owner.State == Wa2EngineMain.GameState.TITLE && owner.UiMgr?.TitleMenu?.Visible == true &&
        !owner.UiMgr.TitleMenu.HasPendingTransition &&
        owner.UiMgr.UiQueue.Count > 0 && owner.UiMgr.UiQueue.Peek() == owner.UiMgr.TitleMenu &&
        (owner.UiMgr.TitleMenu.SpecialPages == null || owner.UiMgr.TitleMenu.SpecialPages.CurrentPage == NativeSpecialTitle.Page.Main);
    public override void _ExitTree()
    {
        EnhancedUiTheme.Changed -= RefreshActionIcons;
        if (ReferenceEquals(current, this)) current = null;
    }
    private void RefreshActionIcons()
    {
        if (GodotObject.IsInstanceValid(transcriptButton)) transcriptButton.Icon = EnhancedUiTheme.ActionIcon("history");
        if (GodotObject.IsInstanceValid(contentsButton)) contentsButton.Icon = EnhancedUiTheme.ActionIcon("switch");
    }
}

// Native application menu owns the accelerator across the game, dictionary,
// backlog and Settings windows. The guarded input fallback also supports the
// engine's ordinary key dispatch without borrowing another window's focus.
internal partial class EnhancedSettingsCommands : Node
{
    private const string Tag = "wa2.enhanced.settings";
    private static EnhancedSettingsCommands current;
    private Rid menu;
    public static void Attach(Node parent)
    {
        if (GodotObject.IsInstanceValid(current) || EnhancedRouteCoordinator.IsPreparation) return;
        string workspace = ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString();
        string uv = ProjectSettings.GetSetting("wa2/enhanced_uv", "uv").AsString();
        EnhancedArtwork.WarmArtworkStoreStatus(workspace, uv, EnhancedRuntime.ArtworkDirectory);
        // Settings can open a manual dictionary from the first-run chooser,
        // before any gameplay session host exists.
        EnhancedAnkiMedia.Warmup(workspace, uv);
        current = new EnhancedSettingsCommands { Name = "EnhancedSettingsCommands" };
        parent.GetTree().Root.CallDeferred(Node.MethodName.AddChild, current);
    }
    public override void _Ready()
    {
        if (!NativeMenu.HasSystemMenu(NativeMenu.SystemMenus.ApplicationMenuId)) return;
        menu = NativeMenu.GetSystemMenu(NativeMenu.SystemMenus.ApplicationMenuId);
        var open = Callable.From<Variant>(_ => Open());
        NativeMenu.AddItem(menu, "拡張設定…", open, open, Tag,
            Key.Comma | (Key)KeyModifierMask.MaskMeta, 1);
    }
    private void Open()
    {
        var owner = Wa2EngineMain.Engine;
        EnhancedSettingsWindow.Open(this, GodotObject.IsInstanceValid(owner) && owner.IsInsideTree() ? owner : null);
    }
    public override void _ExitTree()
    {
        // Final application teardown must finish retirement before the CLR exits;
        // otherwise killing uv can strand its Python child. Interactive status
        // queries and window closing never enter this bounded shutdown wait.
        try
        {
            if (!Task.WhenAll(EnhancedArtwork.StopArtworkStoreStatusAsync(),
                EnhancedAnkiMedia.Shutdown(), EnhancedLookup.ShutdownDictionaryAsync()).Wait(TimeSpan.FromSeconds(15)))
                GD.PushWarning("Enhanced helper shutdown exceeded its deadline");
        }
        catch (Exception error) { GD.PushWarning("Artwork status shutdown failed: " + error.Message); }
        if (menu.IsValid)
        {
            int index = NativeMenu.FindItemIndexWithTag(menu, Tag);
            if (index >= 0) NativeMenu.RemoveItem(menu, index);
        }
        if (ReferenceEquals(current, this)) current = null;
    }
}
