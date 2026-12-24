// SPDX-License-Identifier: MIT
// Enhanced-only history reader. No scenario, save, read-flag or backlog writes.
using Godot;
using System;
using System.Collections.Generic;
using System.Text.Json;

public partial class EnhancedBacklogWindow : Window
{
    private sealed class Entry
    {
        public readonly BacklogEntry Origin;
        public readonly string Name, Text;
        public readonly JapaneseTextSource NameSource, TextSource;
        private readonly JapaneseTextSource originalNameSource, originalTextSource;
        public readonly int Segment;
        public readonly string LookupFingerprint;
        public readonly Voice[] Voices;
        public IReadOnlyList<EnhancedEnglishPanel.Translation> Translations { get; private set; }
        public Entry(BacklogEntry source)
        {
            Origin = source; Name = source.Name ?? ""; Text = source.Text ?? "";
            originalNameSource = source.NameSource; originalTextSource = source.TextSource;
            NameSource = CopySource(originalNameSource); TextSource = CopySource(originalTextSource);
            Segment = source.Segment;
            LookupFingerprint = EnhancedMiningContext.RowFingerprint(source);
            var voices = new List<Voice>();
            if (source.VoiceInfos != null)
                foreach (var voice in source.VoiceInfos)
                    if (voice != null) voices.Add(new Voice(voice.Label, voice.Id, voice.Chr, voice.Volume));
            Voices = voices.ToArray();
            RefreshTranslations();
        }
        public void RefreshTranslations()
        {
            // A paused transcript keeps its own immutable row. A later inline
            // append on the origin must not attach a translation for new text.
            if (Text != (Origin.Text ?? "") || !ReferenceEquals(originalTextSource, Origin.TextSource)) return;
            var translated = EnhancedEnglishPanel.GetTranslations(Origin);
            var copy = new EnhancedEnglishPanel.Translation[translated.Count];
            for (int i = 0; i < copy.Length; i++) copy[i] = translated[i];
            Translations = copy;
        }
        public bool Matches(BacklogEntry source)
        {
            if (!ReferenceEquals(Origin, source) || Segment != source.Segment ||
                Name != (source.Name ?? "") || Text != (source.Text ?? "") ||
                !ReferenceEquals(originalNameSource, source.NameSource) ||
                !ReferenceEquals(originalTextSource, source.TextSource)) return false;
            int i = 0;
            if (source.VoiceInfos != null)
                foreach (var voice in source.VoiceInfos)
                    if (voice != null)
                    {
                        if (i >= Voices.Length || Voices[i++] != new Voice(voice.Label, voice.Id, voice.Chr, voice.Volume))
                            return false;
                    }
            return i == Voices.Length;
        }
    }
    private readonly record struct Voice(int Label, int Id, int Character, int Volume);
    private readonly record struct Row(BacklogEntry Origin, float Top, float Bottom);
    private sealed record VoiceButton(Button Control, BacklogEntry Origin, Voice Voice, string IdleText);
    private static EnhancedBacklogWindow current;
    private Wa2EngineMain engine;
    private List<BacklogEntry> history;
    private readonly List<Entry> entries = new();
    private readonly List<Row> rows = new();
    private Control clip;
    private Node2D content;
    private VScrollBar scroll;
    private CheckButton liveFollow;
    private CheckButton translationsToggle;
    private Button settingsButton, newestButton;
    private TabContainer tabs;
    private RichTextLabel novelText;
    private string novelId;
    private AudioStreamPlayer replay;
    private BacklogEntry activeVoiceOrigin;
    private Voice? activeVoice;
    private readonly List<VoiceButton> voiceButtons = new();
    private readonly List<PopupMenu> voiceMenus = new();
    private int replayDiagnostics;
    private readonly EnhancedCompanionFont japaneseFont = new(), englishFont = new();
    private ulong translationRevision;
    private BacklogEntry anchorOrigin;
    private double anchorWithin;
    private bool closing, subscribed, layoutDirty, scrollToNewest = true, updatingScrollRange;
    private double pixelOffset;
    private int japaneseColumns = 28;
    private float voiceButtonSide = 32, voiceButtonStep = 38;

    /// <summary>Main-thread toolbar entry; does not open the original modal backlog.</summary>
    public static void Toggle(Wa2EngineMain owner)
    {
        if (GodotObject.IsInstanceValid(current))
        {
            bool same = ReferenceEquals(current.engine, owner);
            current.CloseReader();
            if (same) return;
        }
        ShowForSession(owner);
    }

    public static void ShowForSession(Wa2EngineMain owner)
    {
        if (!EnhancedRuntime.Available || !EnhancedRuntime.Enabled ||
            !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
            !ReferenceEquals(Wa2EngineMain.Engine, owner) || owner.State != Wa2EngineMain.GameState.GAME)
            return;
        if (GodotObject.IsInstanceValid(current))
        {
            if (ReferenceEquals(current.engine, owner)) { current.Show(); current.GrabFocus(); return; }
            current.CloseReader();
        }
        EnhancedEnglishPanel.ObserveForSession(owner);
        var window = new EnhancedBacklogWindow { Visible = false, engine = owner, history = owner.Backlogs,
            ForceNative = true, GuiEmbedSubwindows = false,
            Unfocusable = false, Transient = false, Exclusive = false };
        current = window;
        try
        {
            owner.AddChild(window);
            window.Position = owner.GetWindow().Position + new Vector2I(64, 64);
            window.Show();
            window.GrabFocus();
        }
        catch
        {
            window.CloseReader();
            throw;
        }
    }

    /// <summary>Call before reset/load/component handoff; no shared-file hook is installed here.</summary>
    public static void CloseForSession(Wa2EngineMain owner = null)
    {
        if (GodotObject.IsInstanceValid(current) &&
            (owner == null || ReferenceEquals(current.engine, owner))) current.CloseReader();
    }

    public override void _Ready()
    {
        Title = "バックログ"; Size = new Vector2I(960, 720); MinSize = new Vector2I(600, 320);
        // Freeze the current authenticated JP descriptor capacity for this
        // Transcript session. Historical entries do not retain their own mode;
        // unknown/legacy descriptors use the ordinary28-column fallback.
        var liveLabel = engine.AdvMain?.TextLabel;
        if (engine.Lang == Wa2EngineMain.Language.JP && liveLabel != null &&
            liveLabel.FontSize == 28 && liveLabel.DescriptorFontSize == 28 &&
            liveLabel.MaxChars == (engine.NovelMode ? 40 : 28)) japaneseColumns = liveLabel.MaxChars;
        ForceNative = true; GuiEmbedSubwindows = false;
        Unfocusable = false; Transient = false; Exclusive = false;
        ContentScaleMode = ContentScaleModeEnum.Disabled;
        CloseRequested += CloseReader;
        SizeChanged += QueueRelayout;
        EnhancedRuntime.Changed += OnEnhancedChanged;
        engine.TreeExiting += CloseReader;
        subscribed = true;
        // A companion replay is its own presentation owner. Scenario channel
        // zero is skip-gated and may be stopped by the next normal advance.
        replay = new AudioStreamPlayer { Name = "CompanionVoice", Bus = "VOICE", MaxPolyphony = 1 };
        AddChild(replay);
        replay.Finished += () => { activeVoiceOrigin = null; activeVoice = null; RefreshVoiceButtons(); };

        EnhancedUiTheme.Attach(this);
        EnhancedUiTheme.Changed += QueueRelayout;
        var margin = new MarginContainer(); AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        foreach (string side in new[] { "left", "top", "right", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, 12);
        EnhancedUiTheme.AttachTitlebar(this, margin, 12);
        var root = new VBoxContainer(); margin.AddChild(root);
        root.AddThemeConstantOverride("separation", 8);
        var toolbar = new HBoxContainer(); root.AddChild(toolbar);
        toolbar.AddThemeConstantOverride("separation", 10);
        liveFollow = new CheckButton { Text = "追従", ButtonPressed = true,
            TooltipText = "新しい履歴を自動で取り込みます", ClipText = false,
            CustomMinimumSize = new Vector2(112, 44) };
        toolbar.AddChild(liveFollow);
        liveFollow.Toggled += enabled => { if (enabled) Capture(false); };
        translationsToggle = new CheckButton { Text = "翻訳", ButtonPressed = EnhancedRuntime.ParallelEnglish,
            TooltipText = "各項目の翻訳を表示します", ClipText = false,
            CustomMinimumSize = new Vector2(112, 44) };
        toolbar.AddChild(translationsToggle); translationsToggle.Toggled += EnhancedRuntime.SetParallelEnglish;
        toolbar.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
        settingsButton = MakeActionButton("文字と表示の設定"); toolbar.AddChild(settingsButton);
        settingsButton.Pressed += () => EnhancedSettingsWindow.Open(this, engine);
        tabs = new TabContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill, TabsVisible = false };
        root.AddChild(tabs);
        var body = new HBoxContainer { Name = "履歴", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        tabs.AddChild(body);
        clip = new Control { ClipContents = true, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        body.AddChild(clip); clip.Resized += QueueRelayout;
        content = new Node2D(); clip.AddChild(content);
        newestButton = MakeActionButton("最新の履歴へ");
        newestButton.Name = "NewestHistory"; newestButton.Visible = false; newestButton.ZIndex = 10;
        clip.AddChild(newestButton); newestButton.Pressed += ScrollToNewest;
        RefreshActionIcons();
        scroll = new VScrollBar { Step = 0, Rounded = false, CustomStep = 32,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(8, 0) };
        body.AddChild(scroll);
        scroll.ValueChanged += value =>
        {
            pixelOffset = value; PositionContent();
            if (!updatingScrollRange)
            {
                // A scrollbar drag is user navigation. Range clamps caused by
                // our own layout must never overwrite the desired bottom edge.
                scrollToNewest = MaximumOffset() - pixelOffset <= 1;
                anchorOrigin = null; anchorWithin = 0;
            }
        };
        var novelPage = new VBoxContainer { Name = "翻訳小説" }; tabs.AddChild(novelPage);
        novelText = new RichTextLabel { BbcodeEnabled = false, ScrollActive = true, SelectionEnabled = true,
            AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        novelPage.AddChild(novelText);
        tabs.SetTabHidden(1, true);
        tabs.SetTabTooltip(1, "翻訳の全文（独立してスクロールできます）");
        englishFont.Apply(novelText, EnhancedRuntime.BacklogEnglishFont, EnhancedRuntime.BacklogEnglishFontSize, false);
        RefreshNovel();
        Capture(true);
    }

    private static JapaneseTextSource CopySource(JapaneseTextSource source) =>
        source == null ? null : JapaneseTextSource.FromBytes(source.CopyBytes());

    private bool OwnsSession() => !closing && EnhancedRuntime.Available && EnhancedRuntime.Enabled &&
        GodotObject.IsInstanceValid(engine) && engine.IsInsideTree() &&
        ReferenceEquals(Wa2EngineMain.Engine, engine) && ReferenceEquals(engine.Backlogs, history) &&
        engine.State == Wa2EngineMain.GameState.GAME;

    public override void _Process(double delta)
    {
        if (!OwnsSession()) { CloseReader(); return; }
        // Keep the selected immutable row and its menu owner alive until the
        // native menu closes. Follow/theme changes are applied on the next frame.
        if (voiceMenus.Exists(menu => GodotObject.IsInstanceValid(menu) && menu.Visible)) return;
        if (translationRevision != EnhancedEnglishPanel.Revision)
        {
            PrepareRelayout();
            translationRevision = EnhancedEnglishPanel.Revision;
            foreach (var entry in entries) entry.RefreshTranslations();
            layoutDirty = true;
            RefreshNovel();
        }
        // The game rolls its history at roughly 51 rows. That is not a new
        // session: retain the reader and move an evicted anchor to a survivor.
        if (liveFollow.ButtonPressed && HistoryChanged()) Capture(false);
        if (layoutDirty) LayoutEntries();
        RefreshVoiceButtons();
        UpdateNewestButton();
    }

    private bool HistoryChanged()
    {
        int i = 0;
        foreach (var source in history)
            if (source != null && (i >= entries.Count || !entries[i++].Matches(source))) return true;
        return i != entries.Count;
    }

    private void RememberAnchor()
    {
        if (anchorOrigin != null || rows.Count == 0) return;
        Row selected = rows[^1];
        foreach (var row in rows)
            if (pixelOffset < row.Bottom) { selected = row; break; }
        anchorOrigin = selected.Origin; anchorWithin = pixelOffset - selected.Top;
    }

    private void PrepareRelayout()
    {
        if (scrollToNewest) { anchorOrigin = null; anchorWithin = 0; }
        else RememberAnchor();
    }

    private void QueueRelayout() { PrepareRelayout(); RefreshActionIcons(); layoutDirty = true; }

    private static Button MakeActionButton(string tooltip)
    {
        var button = new Button {
            TooltipText = tooltip, AccessibilityName = tooltip,
            CustomMinimumSize = new Vector2(44, 44), Size = new Vector2(44, 44),
            IconAlignment = HorizontalAlignment.Center, MouseFilter = Control.MouseFilterEnum.Stop
        };
        button.AddThemeConstantOverride("icon_max_width", 32);
        EnhancedFeatureIcons.ApplyIconButton(button);
        return button;
    }

    private void RefreshActionIcons()
    {
        if (GodotObject.IsInstanceValid(settingsButton)) settingsButton.Icon = EnhancedUiTheme.ActionIcon("settings");
        if (GodotObject.IsInstanceValid(newestButton)) newestButton.Icon = EnhancedUiTheme.ActionIcon("down");
    }

    private void UpdateNewestButton()
    {
        if (!GodotObject.IsInstanceValid(newestButton) || clip == null || scroll == null) return;
        newestButton.Visible = tabs?.CurrentTab == 0 &&
            MaximumOffset() - pixelOffset > Math.Max(96, clip.Size.Y * .25);
        newestButton.Position = new Vector2(Math.Max(0, clip.Size.X - 60), Math.Max(0, clip.Size.Y - 60));
    }

    internal bool AllowsTextLookupAt(Vector2 pointer)
    {
        // The floating action visually covers the entry below it. Polled text
        // lookup must respect that same foreground area, even while a popup's
        // click shield suppresses the normal native metadata hover signals.
        return !GodotObject.IsInstanceValid(newestButton) || !newestButton.IsVisibleInTree() ||
            !new Rect2(Vector2.Zero, newestButton.Size).HasPoint(newestButton.GetGlobalTransformWithCanvas().AffineInverse() * pointer);
    }

    private void Capture(bool newest)
    {
        if (!OwnsSession()) { CloseReader(); return; }
        if (!newest && !scrollToNewest) RememberAnchor();
        // Serialized on Godot's main thread; all mutable voice records and
        // encoded byte arrays are copied. The Origin reference is identity-only.
        var copy = new List<Entry>();
        foreach (var entry in history) if (entry != null) copy.Add(new Entry(entry));
        if (anchorOrigin != null && !copy.Exists(entry => ReferenceEquals(entry.Origin, anchorOrigin)))
        {
            // The viewed oldest row was evicted. Prefer the first surviving
            // old row; if none survives, show the new oldest rather than jump.
            BacklogEntry survivor = null;
            foreach (var row in rows)
                if (copy.Exists(entry => ReferenceEquals(entry.Origin, row.Origin))) { survivor = row.Origin; break; }
            anchorOrigin = survivor ?? (copy.Count > 0 ? copy[0].Origin : null);
            anchorWithin = 0;
        }
        entries.Clear(); entries.AddRange(copy);
        scrollToNewest |= newest;
        if (scrollToNewest) { anchorOrigin = null; anchorWithin = 0; }
        layoutDirty = true;
    }

    private RichTextLabel MakeLabel(string text, int segment, float width, bool japanese = true)
    {
        var label = new EnhancedRubyText { LookupEngine = engine,
            LookupEnabled = japanese, CaptureLookupGeometry = japanese,
            BbcodeEnabled = false, FitContent = true, ScrollActive = false,
            SelectionEnabled = true, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Size = new Vector2(width, 0), MouseFilter = Control.MouseFilterEnum.Pass };
        if (japanese) japaneseFont.Apply(label, EnhancedRuntime.BacklogJapaneseFont, EnhancedRuntime.BacklogJapaneseFontSize, true);
        else englishFont.Apply(label, EnhancedRuntime.BacklogEnglishFont, EnhancedRuntime.BacklogEnglishFontSize, false);
        label.SetOriginalText(japanese ? text : "", segment);
        if (!japanese) label.SetRubyText(text, Array.Empty<EnhancedRubySpan>());
        label.AddThemeColorOverride("default_color", EnhancedUiTheme.Text);
        label.AddThemeConstantOverride("line_separation", 8);
        content.AddChild(label);
        label.PrepareRubyLayout();
        return label;
    }

    private static float LayoutHeight(RichTextLabel label) => Math.Max(32, label.GetContentHeight());

    internal readonly record struct TextColumns(bool SideBySide, float VoiceLeft,
        float JapaneseLeft, float JapaneseWidth, float TranslationLeft, float TranslationWidth);

    internal static TextColumns ChooseTextColumns(float width, int japaneseSize, int translationSize, int voiceCount, bool translated,
        int originalColumns = 28, float voiceStep = 38)
    {
        const float margin = 24;
        float gutter = Math.Clamp(voiceCount, 0, 3) * voiceStep;
        float japanese = Math.Clamp(japaneseSize, 12, 72), translation = Math.Clamp(translationSize, 12, 72);
        // Only explicit font settings change this width. Resizing or toggling
        // translations must not rewrap the Japanese source text.
        float japaneseWidth = japanese * (originalColumns == 40 ? 40 : 28);
        float fullWidth = Math.Max(1, width - 2 * margin - gutter);
        float translationMaximum = Math.Max(300, translation * 44);
        var stacked = new TextColumns(false, margin, margin + gutter, japaneseWidth,
            margin + gutter, Math.Min(fullWidth, translationMaximum));
        if (!translated) return stacked;
        float gap = Math.Max(24, Math.Max(japanese, translation) * 1.25f);
        float minimumTranslation = Math.Max(300, translation * 22);
        float translationRoom = fullWidth - japaneseWidth - gap;
        if (translationRoom < minimumTranslation) return stacked;
        return new TextColumns(true, margin, margin + gutter, japaneseWidth,
            margin + gutter + japaneseWidth + gap, Math.Min(translationRoom, translationMaximum));
    }

    private void ConfigureReadingMetrics(int voices)
    {
        int size = EnhancedRuntime.BacklogJapaneseFontSize;
        Font font = japaneseFont.Get(EnhancedRuntime.BacklogJapaneseFont, true);
        voiceButtonSide = Math.Max(12, (float)Math.Ceiling(font.GetHeight(size)));
        voiceButtonStep = voiceButtonSide + Math.Max(4, size * .25f);
        float gutter = Math.Clamp(voices, 0, 3) * voiceButtonStep;
        float chrome = 24 + tabs.GetThemeStylebox("panel").GetMinimumSize().X + scroll.GetCombinedMinimumSize().X + 8;
        int minimumWidth = Math.Max(600, (int)Math.Ceiling(size * japaneseColumns + gutter + 48 + chrome));
        if (MinSize.X != minimumWidth) MinSize = new Vector2I(minimumWidth, 320);
        if (Size.X < minimumWidth) Size = new Vector2I(minimumWidth, Size.Y);
    }

    private void LayoutEntries()
    {
        layoutDirty = false;
        if (!scrollToNewest) RememberAnchor();
        rows.Clear();
        voiceButtons.Clear();
        voiceMenus.Clear();
        foreach (Node child in content.GetChildren()) { content.RemoveChild(child); child.QueueFree(); }
        float width = Math.Max(240, clip.Size.X), y = 24;
        bool hasTranslations = EnhancedRuntime.ParallelEnglish &&
            entries.Exists(entry => entry.Translations != null && entry.Translations.Count > 0);
        int maximumVoices = 0;
        foreach (var entry in entries) maximumVoices = Math.Max(maximumVoices, Math.Min(entry.Voices.Length, 3));
        ConfigureReadingMetrics(maximumVoices);
        TextColumns parallel = ChooseTextColumns(width, EnhancedRuntime.BacklogJapaneseFontSize,
            EnhancedRuntime.BacklogEnglishFontSize, maximumVoices, hasTranslations, japaneseColumns, voiceButtonStep);
        foreach (var entry in entries)
        {
            float top = y;
            float nameHeight = 0;
            TextColumns columns = parallel;
            if (entry.Voices.Length > 0) AddVoiceButtons(entry, y, columns.VoiceLeft);
            if (entry.Name.Length > 0)
            {
                var name = MakeLabel(entry.Name, -1, columns.JapaneseWidth);
                name.AddThemeColorOverride("default_color", EnhancedUiTheme.Accent); name.Position = new Vector2(columns.JapaneseLeft, y);
                nameHeight = LayoutHeight(name);
            }
            y += nameHeight;
            float bodyTop = y;
            var body = MakeLabel(entry.Text, entry.Segment, columns.JapaneseWidth);
            ((EnhancedLookupText)body).LookupEntry = entry.Origin;
            ((EnhancedLookupText)body).ExpectedRowFingerprint = entry.LookupFingerprint;
            body.Position = new Vector2(columns.JapaneseLeft, y);
            y += LayoutHeight(body) + 24;
            float translationBottom = columns.SideBySide ? bodyTop : y;
            if (EnhancedRuntime.ParallelEnglish && entry.Translations != null)
                foreach (var translation in entry.Translations)
                {
                    var translated = MakeLabel(translation.Text, -1, columns.TranslationWidth, false);
                    ((EnhancedLookupText)translated).LookupEntry = entry.Origin;
                    ((EnhancedLookupText)translated).ExpectedRowFingerprint = entry.LookupFingerprint;
                    translated.Position = new Vector2(columns.TranslationLeft, translationBottom);
                    translated.AddThemeColorOverride("default_color", EnhancedUiTheme.Secondary);
                    translationBottom += LayoutHeight(translated) + 24;
                }
            y = Math.Max(y, translationBottom);
            var line = new Line2D { Width = 1, DefaultColor = EnhancedUiTheme.Border };
            line.AddPoint(new Vector2(24, y)); line.AddPoint(new Vector2(width - 24, y));
            content.AddChild(line); y += 32;
            rows.Add(new Row(entry.Origin, top, y));
        }
        double wantedOffset = pixelOffset;
        foreach (var row in rows)
            if (ReferenceEquals(row.Origin, anchorOrigin))
            {
                // A stack-to-columns resize can greatly shorten this entry.
                // Keep its identity visible rather than applying an old pixel
                // offset beyond its new bottom into an unrelated later row.
                wantedOffset = row.Top + Math.Clamp(anchorWithin, 0, Math.Max(0, row.Bottom - row.Top - 1));
                break;
            }
        updatingScrollRange = true;
        try
        {
            scroll.MinValue = 0; scroll.MaxValue = Math.Max(y, clip.Size.Y);
            scroll.Page = Math.Max(0, clip.Size.Y);
            SetOffset(scrollToNewest ? MaximumOffset() : wantedOffset);
        }
        finally { updatingScrollRange = false; }
        // Bottom intent persists through late native-window/container sizing
        // and font shaping. Only actual user navigation can relinquish it.
        anchorOrigin = null;
    }

    private void AddVoiceButtons(Entry entry, float y, float left)
    {
        // Replay shares the entry's leading gutter, never a separate text row.
        // The uncommon fourth+ clip stays available in a compact popup menu.
        for (int i = 0; i < Math.Min(entry.Voices.Length > 3 ? 2 : 3, entry.Voices.Length); i++)
        {
            Voice voice = entry.Voices[i];
            string idle = "entry";
            var button = new Button { Icon = EnhancedUiTheme.ActionIcon(IsPlaying(entry.Origin, voice) ? "stop" : idle),
                IconAlignment = HorizontalAlignment.Center,
                Position = new Vector2(left + i * voiceButtonStep, y), Size = new Vector2(voiceButtonSide, voiceButtonSide),
                TooltipText = entry.Voices.Length == 1 ? "音声を再生／停止" : $"音声 {i + 1} を再生／停止",
                Disabled = engine.Prefs == null || !engine.Prefs.CanPlayCharVoice(voice.Character) };
            content.AddChild(button);
            ConfigureVoiceButton(button);
            voiceButtons.Add(new VoiceButton(button, entry.Origin, voice, idle));
            button.Pressed += () => PlayVoice(entry, voice);
        }
        if (entry.Voices.Length > 3)
        {
            var more = new MenuButton { Icon = EnhancedUiTheme.ActionIcon("more"), IconAlignment = HorizontalAlignment.Center,
                Position = new Vector2(left + 2 * voiceButtonStep, y),
                Size = new Vector2(voiceButtonSide, voiceButtonSide), TooltipText = "その他の音声" };
            content.AddChild(more);
            ConfigureVoiceButton(more);
            var menu = more.GetPopup();
            voiceMenus.Add(menu);
            for (int i = 2; i < entry.Voices.Length; i++)
            { menu.AddItem($"音声 {i + 1}", i); menu.SetItemDisabled(menu.ItemCount - 1, engine.Prefs == null || !engine.Prefs.CanPlayCharVoice(entry.Voices[i].Character)); }
            menu.IdPressed += id => PlayVoice(entry, entry.Voices[(int)id]);
        }
    }

    private void ConfigureVoiceButton(Button button)
    {
        button.CustomMinimumSize = new Vector2(voiceButtonSide, voiceButtonSide);
        int padding = voiceButtonSide < 20 ? 1 : 2;
        int fontSize = Math.Max(4, (int)Math.Floor(voiceButtonSide * .52f));
        Font iconFont = button.GetThemeFont("font");
        while (fontSize > 4 && iconFont.GetHeight(fontSize) + padding * 2 > voiceButtonSide) fontSize--;
        // Keep the native Button font minimum within the line, but size the
        // SVG independently; it must not shrink with a font's glyph metrics.
        button.AddThemeFontSizeOverride("font_size", fontSize);
        int iconSize = Math.Max(4, (int)Math.Floor(Math.Min(voiceButtonSide - padding * 2, voiceButtonSide * .82f)));
        button.AddThemeConstantOverride("icon_max_width", iconSize);
        EnhancedFeatureIcons.ApplyIconButton(button, padding, padding);
        // These are free-positioned controls, not Container children. Restore
        // the requested square after shrinking the inherited theme minimum.
        button.Size = new Vector2(voiceButtonSide, voiceButtonSide);
    }

    private void PlayVoice(Entry entry, Voice voice)
    {
        if (!OwnsSession() || !entries.Contains(entry) || !GodotObject.IsInstanceValid(replay)) return;
        if (IsPlaying(entry.Origin, voice)) { StopReplay(); TraceReplay(); return; }
        if (engine.Prefs == null || !engine.Prefs.CanPlayCharVoice(voice.Character)) return;
        var stream = Wa2Resource.GetVoiceStream(voice.Label, voice.Id, voice.Character);
        if (stream == null) return;
        replay.Stop(); replay.Stream = stream;
        replay.VolumeDb = voice.Volume <= 0 ? -100 : Mathf.LinearToDb(voice.Volume / 256.0f);
        replay.Play();
        activeVoiceOrigin = replay.Playing ? entry.Origin : null;
        activeVoice = replay.Playing ? voice : null;
        RefreshVoiceButtons(); TraceReplay();
    }

    private bool IsPlaying(BacklogEntry origin, Voice voice) =>
        GodotObject.IsInstanceValid(replay) && replay.Playing && activeVoice.HasValue &&
        activeVoice.Value == voice && ReferenceEquals(activeVoiceOrigin, origin);
    private void StopReplay()
    {
        if (GodotObject.IsInstanceValid(replay)) { replay.Stop(); replay.Stream = null; }
        activeVoiceOrigin = null; activeVoice = null; RefreshVoiceButtons();
    }
    private void RefreshVoiceButtons()
    {
        foreach (var item in voiceButtons)
        {
            if (!GodotObject.IsInstanceValid(item.Control)) continue;
            bool playing = IsPlaying(item.Origin, item.Voice);
            Texture2D icon = EnhancedUiTheme.ActionIcon(playing ? "stop" : item.IdleText);
            if (item.Control.Icon != icon) item.Control.Icon = icon;
            item.Control.Disabled = !playing && (engine?.Prefs == null || !engine.Prefs.CanPlayCharVoice(item.Voice.Character));
        }
    }
    private void TraceReplay()
    {
        if (!EnhancedRuntime.QaDiagnostics || replayDiagnostics >= 32) return;
        replayDiagnostics++;
        double length = replay.Stream?.GetLength() ?? 0, position = replay.GetPlaybackPosition();
        GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_voice_replay", sequence = replayDiagnostics,
            playing = replay.Playing, stream_length = double.IsFinite(length) ? length : 0,
            position = double.IsFinite(position) ? position : 0 }));
    }

    private double MaximumOffset() => Math.Max(0, scroll.MaxValue - scroll.Page);
    private void SetOffset(double value)
    {
        if (!double.IsFinite(value)) return;
        bool previous = updatingScrollRange; updatingScrollRange = true;
        try
        {
            pixelOffset = Math.Clamp(value, 0, MaximumOffset());
            scroll.Value = pixelOffset; PositionContent();
        }
        finally { updatingScrollRange = previous; }
    }
    private void UserOffset(double value)
    {
        if (!double.IsFinite(value)) return;
        scrollToNewest = MaximumOffset() - Math.Clamp(value, 0, MaximumOffset()) <= 1;
        anchorOrigin = null; anchorWithin = 0; SetOffset(value);
    }
    private void ScrollToNewest()
    { scrollToNewest = true; anchorOrigin = null; anchorWithin = 0; SetOffset(MaximumOffset()); }
    private void PositionContent()
    { content.Position = new Vector2(0, -(float)pixelOffset); UpdateNewestButton(); }

    private void RefreshNovel()
    {
        if (tabs == null || novelText == null) return;
        var document = EnhancedEnglishPanel.GetNovelDocument(engine);
        bool available = EnhancedRuntime.ParallelEnglish && document != null;
        if (!available && tabs.CurrentTab == 1) tabs.CurrentTab = 0;
        tabs.SetTabHidden(1, !available);
        tabs.TabsVisible = available;
        if (document == null) { novelId = null; novelText.Text = ""; return; }
        if (novelId != document.Id)
        {
            novelId = document.Id; novelText.Text = document.Text; novelText.ScrollToLine(0);
        }
        // The manual document stays in this native window and owns its scroll;
        // no paragraph is attached to a Japanese page or history row by guess.
    }

    public override void _Input(InputEvent input)
    {
        EnhancedLookup.Track(this, input);
        if (EnhancedLookup.InputBlocked(GetWindow())) return;
        if (!OwnsSession() || !HasFocus()) return;
        // The manual novel tab uses RichTextLabel's independent native scroll.
        if (tabs != null && tabs.CurrentTab != 0)
        {
            if (input is InputEventKey close && close.WindowId == GetWindowId() && close.Pressed && close.Keycode == Key.Escape)
            { SetInputAsHandled(); CloseReader(); }
            return;
        }
        double movement = 0;
        // Godot 4.5.1 macOS godot_content_view.mm:840-849 uses mutually
        // exclusive pan OR wheel branches for one native scroll event:
        // https://github.com/godotengine/godot/blob/4.5.1-stable/platform/macos/godot_content_view.mm#L817-L849
        // Wheel events include a release pair; consume pressed only below.
        // Mark handled before GUI dispatch, avoiding scrollbar double delivery.
        if (input is InputEventPanGesture pan && pan.WindowId == GetWindowId() && float.IsFinite(pan.Delta.Y))
            movement = pan.Delta.Y * 32; // Continuous gesture units, never entry indices.
        else if (input is InputEventMouseButton mouse && mouse.WindowId == GetWindowId() && mouse.Pressed &&
            (mouse.ButtonIndex == MouseButton.WheelUp || mouse.ButtonIndex == MouseButton.WheelDown))
        {
            double factor = Math.Abs(mouse.Factor);
            if (!double.IsFinite(factor)) return;
            movement = (mouse.ButtonIndex == MouseButton.WheelUp ? -64 : 64) * (factor == 0 ? 1 : factor);
        }
        else if (input is InputEventKey key && key.WindowId == GetWindowId() && key.Pressed)
        {
            switch (key.Keycode)
            {
                case Key.Escape: SetInputAsHandled(); CloseReader(); return;
                case Key.Home:
                    SetInputAsHandled(); scrollToNewest = false; anchorOrigin = null; anchorWithin = 0; SetOffset(0); return;
                case Key.End: SetInputAsHandled(); ScrollToNewest(); return;
                case Key.Up: movement = -32; break;
                case Key.Down: movement = 32; break;
                case Key.Pageup: movement = -Math.Max(32, clip.Size.Y - 48); break;
                case Key.Pagedown: movement = Math.Max(32, clip.Size.Y - 48); break;
                default: return;
            }
        }
        if (movement == 0) return;
        SetInputAsHandled(); UserOffset(pixelOffset + movement);
    }

    private void OnEnhancedChanged()
    {
        if (!EnhancedRuntime.Available || !EnhancedRuntime.Enabled) CloseReader();
        else
        {
            PrepareRelayout();
            translationsToggle?.SetPressedNoSignal(EnhancedRuntime.ParallelEnglish);
            if (novelText != null) englishFont.Apply(novelText, EnhancedRuntime.BacklogEnglishFont, EnhancedRuntime.BacklogEnglishFontSize, false);
            layoutDirty = true; RefreshNovel();
        }
    }
    private void ReleaseSubscriptions()
    {
        if (!subscribed) return;
        subscribed = false;
        EnhancedRuntime.Changed -= OnEnhancedChanged;
        EnhancedUiTheme.Changed -= QueueRelayout;
        if (GodotObject.IsInstanceValid(engine)) engine.TreeExiting -= CloseReader;
    }
    private void CloseReader()
    {
        if (closing) return;
        closing = true;
        StopReplay();
        if (ReferenceEquals(current, this)) current = null;
        ReleaseSubscriptions();
        Hide();
        if (IsInsideTree()) QueueFree(); else Free();
    }
    public override void _ExitTree()
    {
        closing = true; ReleaseSubscriptions();
        if (ReferenceEquals(current, this)) current = null;
        entries.Clear(); rows.Clear(); anchorOrigin = null; history = null; engine = null;
        voiceButtons.Clear(); activeVoiceOrigin = null; activeVoice = null;
        japaneseFont.Dispose(); englishFont.Dispose();
    }
}
