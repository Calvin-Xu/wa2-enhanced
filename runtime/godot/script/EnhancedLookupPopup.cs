// SPDX-License-Identifier: MIT
// Memento-style recursive dictionary popup and explicit, contextual note mining.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public partial class EnhancedLookupPopup : PanelContainer
{
    private Wa2EngineMain engine;
    private BacklogEntry origin;
    private string sentence, translation;
    private int start, matchLength;
    private string expectedFingerprint;
    private bool recursive, closed;
    private EnhancedMiningContext.Snapshot snapshot;
    private VBoxContainer cards;
    private Label status;
    private LineEdit query;
    private CancellationTokenSource cancellation = new();
    private CancellationTokenSource activeSearch;
    private readonly List<EnhancedLookupPopup> children = new();
    private readonly EnhancedCompanionFont font = new();
    private readonly EnhancedCompanionFont tooltipFont = new();
    private Theme tooltipTheme;
    private EnhancedAnki.Profile profile;
    private EnhancedAnki.Client anki;
    private AudioStreamPlayer audio;
    private long request, audioRequest;
    private sealed record Selection(long Request, string Sentence, int Start, int Length, bool Recursive,
        string Translation, EnhancedMiningContext.Snapshot Snapshot);
    internal sealed record MatchedEntry(EnhancedDictionaryEntry Entry, string Surface, int Length);
    internal sealed record LemmaGroup(string Expression, string Reading, MatchedEntry[] Matches, MatchedEntry Primary);
    internal sealed record PitchAccent(string Reading, int Downstep);
    private readonly Queue<EnhancedMiningContext.VoiceClip> replayQueue = new();
    private readonly List<Resource> appearanceResources = new();
    private readonly Dictionary<EnhancedRubyText, EnhancedDictionaryEntry> definitionsByLabel = new();
    private readonly Dictionary<string, StyleBoxFlat> buttonStyles = new();
    private readonly Dictionary<string, Texture2D> icons = new();
    private StyleBoxFlat fieldStyle, fieldReadOnlyStyle, fieldFocusStyle;
    private readonly StyleBoxFlat[] dictionaryStyles = new StyleBoxFlat[6];
    private readonly Color[] dictionaryInks = new Color[6];
    private int appliedFontSize;
    private float rasterScale = 1;
    private bool applyingFont;
    internal float FontRasterScale => rasterScale;
    private FontVariation boldFont, italicFont, boldItalicFont;
    public void Configure(Wa2EngineMain owner, BacklogEntry entry, string text, int index, bool nested, string fingerprint)
    { engine = owner; origin = entry; sentence = text; start = index; recursive = nested; expectedFingerprint = fingerprint; }
    public void ChildPopup(EnhancedLookupPopup child)
    { children.Add(child); child.TreeExiting += () => children.Remove(child); }
    public override void _Ready()
    {
        FocusMode = FocusModeEnum.All;
        MouseFilter = MouseFilterEnum.Stop;
        EnhancedUiTheme.Attach(this);
        ApplyFont();
        EnhancedLookupSettings.Changed += ApplyFont;
        EnhancedUiTheme.Changed += ApplyFont;
        audio = new AudioStreamPlayer { Bus = "VOICE" }; AddChild(audio);
        audio.Finished += PlayNextEntry;
        var margin = new MarginContainer(); AddChild(margin);
        foreach (string side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, Pixels(.5f));
        var root = new VBoxContainer(); root.AddThemeConstantOverride("separation", Pixels(.4f)); margin.AddChild(root);
        var bar = new HBoxContainer(); root.AddChild(bar);
        query = new LineEdit { Text = QuerySlice(sentence, start), PlaceholderText = "語句を検索",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; bar.AddChild(query);
        var search = ActionButton("search", "検索"); bar.AddChild(search);
        search.Pressed += ManualSearch; query.TextSubmitted += _ => ManualSearch();
        var settings = ActionButton("settings", "辞書・Anki の設定"); bar.AddChild(settings); settings.Pressed += () => EnhancedSettingsWindow.Open(this, engine);
        var close = ActionButton("close", "閉じる（Esc）"); bar.AddChild(close); close.Pressed += () => Close();
        status = new Label { Text = "検索中…", AutowrapMode = TextServer.AutowrapMode.WordSmart }; root.AddChild(status);
        status.SetMeta("lookup_font_scale", .82f);
        var scroll = new ScrollContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; root.AddChild(scroll);
        cards = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; cards.AddThemeConstantOverride("separation", Pixels(.5f)); scroll.AddChild(cards);
        try { profile = EnhancedAnki.LoadMementoDefaults(EnhancedLookupSettings.AnkiConfig); anki = new EnhancedAnki.Client(profile); }
        catch (Exception) { /* Lookup remains usable; the disabled Anki action explains its missing configuration. */ }
        ApplyDescendantFonts(this);
        _ = SearchAsync(true);
    }
    private static int Pixels(float units) => Math.Max(1, (int)MathF.Round(EnhancedLookupSettings.FontSize * units));
    private static int TextSize(float scale = 1) => Math.Max(8, (int)MathF.Round(EnhancedLookupSettings.FontSize * scale));
    private static int ActionIconSize() => Math.Min(TextSize() + Pixels(.16f) * 2,
        Math.Max(8, (int)MathF.Round(TextSize() * 1.3f)));
    private T OwnAppearance<T>(T resource) where T : Resource { appearanceResources.Add(resource); return resource; }
    private StyleBoxFlat Box(Color fill, Color border, float x, float y, int stroke = 1)
        => OwnAppearance(new StyleBoxFlat { BgColor = fill, BorderColor = border,
            BorderWidthLeft = stroke, BorderWidthRight = stroke, BorderWidthTop = stroke, BorderWidthBottom = stroke,
            CornerRadiusTopLeft = Pixels(.25f), CornerRadiusTopRight = Pixels(.25f),
            CornerRadiusBottomLeft = Pixels(.25f), CornerRadiusBottomRight = Pixels(.25f),
            ContentMarginLeft = Pixels(x), ContentMarginRight = Pixels(x),
            ContentMarginTop = Pixels(y), ContentMarginBottom = Pixels(y) });
    private ImageTexture Icon(string name)
    {
        using var image = new Image();
        // Raster pixels follow the final on-screen scale, while Button's
        // icon_max_width below retains the configured logical icon extent.
        int size = Math.Clamp((int)MathF.Ceiling(ActionIconSize() * rasterScale), 1, 576);
        string svg = EnhancedFeatureIcons.Svg(name, size);
        if (image.LoadSvgFromString(svg) != Error.Ok) return null;
        return OwnAppearance(ImageTexture.CreateFromImage(image));
    }
    private float RequiredRasterScale()
    {
        if (!IsInsideTree()) return 1;
        Transform2D physical = GetWindow().GetFinalTransform() * GetGlobalTransformWithCanvas();
        float scale = Math.Max(physical.X.Length(), physical.Y.Length());
        return float.IsFinite(scale) && scale > 0 ? Math.Clamp(scale, .5f, 8f) : 1;
    }
    private void RefreshRasterScale()
    {
        if (closed || applyingFont || !IsInsideTree()) return;
        if (Math.Abs(RequiredRasterScale() - rasterScale) > .01f) ApplyFont();
    }
    public override void _Process(double delta) => RefreshRasterScale();
    private void ApplyFont()
    {
        if (closed || applyingFont) return;
        applyingFont = true;
        try { ApplyAppearance(); }
        finally { applyingFont = false; }
    }
    private void ApplyAppearance()
    {
        float nextRasterScale = RequiredRasterScale();
        bool rasterChanged = Math.Abs(nextRasterScale - rasterScale) > .001f;
        rasterScale = nextRasterScale;
        Font body = font.Get(EnhancedLookupSettings.FontFamily, true);
        // EnhancedCompanionFont is this popup's private cache. Its loaded
        // SystemFont/FontFile is never the shared EnhancedUiTheme font; only
        // this owner and its own FontVariations use the explicit raster scale.
        if (body is SystemFont systemFont) systemFont.Oversampling = rasterScale;
        else if (body is FontFile fontFile) fontFile.Oversampling = rasterScale;
        AddThemeFontOverride("font", body); AddThemeFontSizeOverride("font_size", EnhancedLookupSettings.FontSize);
        boldFont ??= new FontVariation { BaseFont = body, VariationEmbolden = .7f };
        italicFont ??= new FontVariation { BaseFont = body, VariationTransform = new Transform2D(new Vector2(1, 0), new Vector2(-.18f, 1), Vector2.Zero) };
        boldItalicFont ??= new FontVariation { BaseFont = body, VariationEmbolden = .7f,
            VariationTransform = new Transform2D(new Vector2(1, 0), new Vector2(-.18f, 1), Vector2.Zero) };
        boldFont.BaseFont = italicFont.BaseFont = boldItalicFont.BaseFont = body;
        // Theme overrides on this PanelContainer do not cascade to child
        // controls. Every button, label and field gets its own actual size.
        Resource[] retired = appearanceResources.ToArray(); appearanceResources.Clear();
        Color panel = EnhancedUiTheme.Panel, border = EnhancedUiTheme.Border, accent = EnhancedUiTheme.Accent;
        bool dark = EnhancedUiTheme.IsDark;
        AddThemeStyleboxOverride("panel", Box(panel, border, 0, 0));
        buttonStyles.Clear();
        buttonStyles["normal"] = Box(panel, border, .25f, .16f);
        buttonStyles["hover"] = Box(panel.Lerp(accent, dark ? .19f : .09f), accent, .25f, .16f);
        buttonStyles["pressed"] = Box(panel.Lerp(accent, dark ? .31f : .17f), accent, .25f, .16f);
        buttonStyles["disabled"] = Box(panel.Lerp(EnhancedUiTheme.Background, .6f), border.Lerp(panel, .5f), .25f, .16f);
        buttonStyles["focus"] = Box(Colors.Transparent, accent, .25f, .16f);
        fieldStyle = Box(panel, border, .3f, .2f);
        fieldReadOnlyStyle = Box(EnhancedUiTheme.Background, border, .3f, .2f);
        fieldFocusStyle = Box(Colors.Transparent, accent, .3f, .2f);
        string[] fills = dark
            ? new[] { "273e55", "4a3a23", "254638", "40314f", "4d2c38", "24434a" }
            : new[] { "d7eaff", "ffe7c2", "d5eee2", "ecdef9", "f8dce2", "d2eef1" };
        string[] inks = dark
            ? new[] { "c5e2ff", "ffe2b4", "c3eedb", "ead6ff", "ffd6e2", "c2edf3" }
            : new[] { "153d65", "694200", "174f3d", "533575", "742c40", "14525a" };
        for (int n = 0; n < dictionaryStyles.Length; n++)
        {
            var fill = new Color(fills[n]); dictionaryInks[n] = new Color(inks[n]);
            dictionaryStyles[n] = Box(fill, dictionaryInks[n].Lerp(fill, .65f), .4f, .12f);
        }
        // TooltipPanel is made by Godot outside this CanvasLayer. A local
        // theme suppresses only its extra default frame; custom content below
        // supplies the correctly scaled font/padding. All other UI styles stay
        // the current shared theme's values, without mutating that shared theme.
        tooltipTheme = OwnAppearance(Theme.Duplicate() as Theme);
        tooltipTheme.SetStylebox("panel", "TooltipPanel", OwnAppearance(new StyleBoxEmpty()));
        icons.Clear();
        foreach (string name in new[] { "word", "entry", "search", "settings", "close", "add", "done", "error" })
            icons[name] = Icon(name);
        if (appliedFontSize != EnhancedLookupSettings.FontSize || rasterChanged)
        {
            foreach (var pair in definitionsByLabel)
                if (GodotObject.IsInstanceValid(pair.Key) && !pair.Key.IsQueuedForDeletion()) SetDefinitions(pair.Key, pair.Value);
            appliedFontSize = EnhancedLookupSettings.FontSize;
        }
        ApplyDescendantFonts(this);
        foreach (var old in retired) old.Dispose();
        if (IsInsideTree() && GetParent() is Control shield) FitWithin(shield.Size);
    }
    private void ApplyDescendantFonts(Node node)
    {
        Font body = font.Get(EnhancedLookupSettings.FontFamily, true);
        if (node is Label plain)
        {
            float scale = plain.HasMeta("lookup_font_scale") ? (float)plain.GetMeta("lookup_font_scale").AsDouble() : 1;
            plain.AddThemeFontOverride("font", body); plain.AddThemeFontSizeOverride("font_size", TextSize(scale));
        }
        if (node is Button button)
        {
            button.Theme = tooltipTheme;
            button.AddThemeFontOverride("font", body); button.AddThemeFontSizeOverride("font_size", TextSize());
            button.AddThemeConstantOverride("h_separation", Pixels(.25f));
            if (button.HasMeta("lookup_icon"))
            {
                button.Icon = icons[button.GetMeta("lookup_icon").AsString()];
                button.AddThemeConstantOverride("icon_max_width", ActionIconSize());
                button.CustomMinimumSize = new Vector2(TextSize() + Pixels(.25f) * 2, TextSize() + Pixels(.16f) * 2);
                EnhancedFeatureIcons.ApplyIconButton(button, 0, 0);
            }
            else foreach (var style in buttonStyles) button.AddThemeStyleboxOverride(style.Key, style.Value);
        }
        if (node is LineEdit field)
        {
            field.AddThemeFontOverride("font", body); field.AddThemeFontSizeOverride("font_size", TextSize());
            field.AddThemeStyleboxOverride("normal", fieldStyle); field.AddThemeStyleboxOverride("read_only", fieldReadOnlyStyle);
            field.AddThemeStyleboxOverride("focus", fieldFocusStyle);
        }
        if (node is MarginContainer margin)
            foreach (string side in new[] { "left", "right", "top", "bottom" }) margin.AddThemeConstantOverride("margin_" + side, Pixels(.5f));
        if (node is BoxContainer box) box.AddThemeConstantOverride("separation", Pixels(.33f));
        if (node is FlowContainer flow)
        { flow.AddThemeConstantOverride("h_separation", Pixels(.5f)); flow.AddThemeConstantOverride("v_separation", Pixels(.25f)); }
        if (node is PanelContainer tag && tag.HasMeta("lookup_dictionary")) ApplyDictionaryTag(tag);
        if (node is RichTextLabel label)
        {
            font.Apply(label, EnhancedLookupSettings.FontFamily, EnhancedLookupSettings.FontSize, true);
            label.AddThemeFontOverride("bold_font", boldFont); label.AddThemeFontOverride("italics_font", italicFont);
            label.AddThemeFontOverride("bold_italics_font", boldItalicFont);
            label.AddThemeConstantOverride("line_separation", Pixels(.25f));
            label.AddThemeConstantOverride("paragraph_separation", Pixels(.25f));
            label.AddThemeConstantOverride("table_v_separation", Pixels(.25f));
        }
        if (node is EnhancedLookupPitch pitch) pitch.ApplyFont(body, TextSize());
        foreach (Node child in node.GetChildren()) ApplyDescendantFonts(child);
        if (node is EnhancedRubyText ruby && ruby.IsInsideTree()) ruby.PrepareRubyLayout();
    }
    private PanelContainer DictionaryTag(string name)
    {
        var tag = new EnhancedLookupDictionaryBadge { LookupOwner = this, TooltipText = name, SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
            SizeFlagsVertical = SizeFlags.ShrinkBegin };
        tag.SetMeta("lookup_dictionary", name);
        // A wrapping Label has a near-zero minimum width in HFlowContainer.
        // Reserve one measured line instead of letting the flow wrap each kana.
        var text = new Label { AutowrapMode = TextServer.AutowrapMode.Off, ClipText = true,
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin, SizeFlagsVertical = SizeFlags.ShrinkCenter };
        text.SetMeta("lookup_font_scale", .82f); tag.AddChild(text);
        ApplyDictionaryTag(tag);
        return tag;
    }
    private void ApplyDictionaryTag(PanelContainer tag, float popupWidth = -1)
    {
        // FNV-1a is stable across processes, unlike string.GetHashCode(). Names
        // remain visible, so dictionary identity does not rely on color alone.
        uint hash = 2166136261;
        foreach (char value in tag.GetMeta("lookup_dictionary").AsString()) hash = unchecked((hash ^ value) * 16777619);
        int slot = (int)(hash % (uint)dictionaryStyles.Length);
        tag.Theme = tooltipTheme;
        var style = dictionaryStyles[slot]; tag.AddThemeStyleboxOverride("panel", style);
        Font body = font.Get(EnhancedLookupSettings.FontFamily, true); int size = TextSize(.82f);
        float width = Math.Max(1, (popupWidth > 0 ? popupWidth : Size.X) - Pixels(3));
        Vector2 margins = style.GetMinimumSize();
        float available = Math.Max(1, width - margins.X);
        foreach (Node child in tag.GetChildren()) if (child is Label label)
        {
            label.AddThemeFontOverride("font", body); label.AddThemeFontSizeOverride("font_size", size);
            label.AddThemeColorOverride("font_color", dictionaryInks[slot]);
            string identity = body.GetInstanceId() + ":" + size + ":" + MathF.Floor(available) + ":" + BitConverter.SingleToInt32Bits(rasterScale);
            if (label.HasMeta("lookup_badge_geometry") && label.GetMeta("lookup_badge_geometry").AsString() == identity) continue;
            // Database names are display-only. Bound shaping work and replace
            // embedded line breaks, while the tooltip retains the full name.
            string original = tag.GetMeta("lookup_dictionary").AsString();
            var cells = original.EnumerateRunes().Take(128).Select(r => r.Value is 10 or 13 or 9 ? " " : r.ToString()).ToArray();
            string displayed = string.Concat(cells);
            bool truncated = original.EnumerateRunes().Skip(128).Any() ||
                body.GetStringSize(displayed, HorizontalAlignment.Left, -1, size).X > available;
            if (truncated)
            {
                var visible = new StringBuilder();
                foreach (string cell in cells)
                {
                    string candidate = visible.ToString() + cell;
                    if (body.GetStringSize(candidate + "…", HorizontalAlignment.Left, -1, size).X > available) break;
                    visible.Append(cell);
                }
                displayed = visible + "…";
            }
            label.Text = displayed;
            float textWidth = Math.Min(available, body.GetStringSize(displayed, HorizontalAlignment.Left, -1, size).X);
            float textHeight = (float)body.GetHeight(size);
            label.CustomMinimumSize = new Vector2(textWidth, textHeight);
            tag.CustomMinimumSize = new Vector2(textWidth + margins.X, textHeight + margins.Y);
            label.SetMeta("lookup_badge_geometry", identity);
        }
    }
    private void RefreshDictionaryTags(float popupWidth)
    {
        if (cards == null) return;
        Visit(cards);
        void Visit(Node node)
        {
            if (node is PanelContainer tag && tag.HasMeta("lookup_dictionary")) ApplyDictionaryTag(tag, popupWidth);
            foreach (Node child in node.GetChildren()) Visit(child);
        }
    }
    private void SetDefinitions(EnhancedRubyText label, EnhancedDictionaryEntry entry)
    {
        var document = EnhancedLookupGlossary.Render(entry.Glossary, EnhancedLookupSettings.FontSize);
        if (document.PlainText.Length == 0) document = EnhancedLookupGlossary.Plain(string.Join("\n", entry.GlossaryText), EnhancedLookupSettings.FontSize);
        label.SetRubyText(document.PlainText, document.RubySpans.Select(r => new EnhancedRubySpan(r.Start, r.Length, r.Reading)).ToArray(), document.RichText);
    }
    public void FitWithin(Vector2 area)
    {
        RefreshRasterScale();
        float margin = EnhancedLookup.PopupMargin(area);
        var available = new Vector2(Math.Max(1, area.X - margin * 2), Math.Max(1, area.Y - margin * 2));
        var fitted = new Vector2(Math.Clamp(Size.X, Math.Min(240, available.X), available.X),
            Math.Clamp(Size.Y, Math.Min(240, available.Y), available.Y));
        RefreshDictionaryTags(fitted.X);
        Size = fitted;
        Position = new Vector2(Math.Clamp(Position.X, margin, Math.Max(margin, area.X - Size.X - margin)),
            Math.Clamp(Position.Y, margin, Math.Max(margin, area.Y - Size.Y - margin)));
    }
    public void Close(bool dismiss = true)
    { if (closed) return; if (dismiss) EnhancedLookup.Dismiss(this); closed = true; cancellation.Cancel(); CloseChildren(); Hide(); QueueFree(); }
    private void ManualSearch()
    {
        CloseChildren();
        sentence = query.Text; start = 0; recursive = true; snapshot = null; translation = ""; origin = null;
        _ = SearchAsync(false);
    }
    private async Task SearchAsync(bool context)
    {
        if (closed) return;
        activeSearch?.Cancel();
        using var search = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        activeSearch = search;
        long serial = ++request;
        string text = sentence; int index = start; bool nested = recursive;
        BacklogEntry row = origin; string fingerprint = expectedFingerprint;
        EnhancedMiningContext.Snapshot captured = null; string translated = "";
        try
        {
            CloseChildren();
            replayQueue.Clear();
            audio.Stop();
            audio.Stream = null;
            SetStatus("検索中…");
            definitionsByLabel.Clear();
            foreach (Node child in cards.GetChildren()) { cards.RemoveChild(child); child.QueueFree(); }
            matchLength = 0;
            if (context && !nested && row != null && GodotObject.IsInstanceValid(engine) &&
                fingerprint == EnhancedMiningContext.RowFingerprint(row))
            {
                captured = await EnhancedMiningContext.CaptureForEntryAsync(engine, row);
                if (closed || serial != request) return;
                if (captured?.RowFingerprint != fingerprint || EnhancedMiningContext.RowFingerprint(row) != fingerprint) captured = null;
                else translated = EnhancedEnglishPanel.GetTranslation(row) ?? "";
            }
            var result = await EnhancedLookup.Dictionary().LookupAsync(QuerySlice(text, index), search.Token);
            if (closed || serial != request) return;
            snapshot = captured; translation = translated;
            matchLength = Math.Min(result.MatchedLength, text.Length - index);
            var groups = GroupEntries(result.Entries, text, index, matchLength);
            SetStatus(result.Error?.Length > 0 ? "辞書を読み込めません。設定をご確認ください。" :
                groups.Length == 0 ? (result.Entries.Length == 0 ? "該当する語句がありません" : "検索結果を表示できません。もう一度お試しください。") : "");
            var selection = new Selection(serial, text, index, matchLength, nested, translated, captured);
            foreach (var group in groups) AddGroup(group, selection with { Length = group.Primary.Length });
        }
        catch (OperationCanceledException) { }
        catch (Exception) { if (!closed && serial == request) SetStatus("検索できません。設定で辞書の保存場所をご確認ください。"); }
        finally { if (ReferenceEquals(activeSearch, search)) activeSearch = null; }
    }
    internal static bool TryEntrySurface(EnhancedDictionaryEntry entry, string text, int index, int legacyLength,
        out string surface, out int length)
    {
        surface = ""; length = 0;
        if (text == null || index < 0 || index >= text.Length) return false;
        bool legacy = entry.MatchedText == null && !entry.MatchedLength.HasValue;
        if (!legacy && (entry.MatchedText == null || !entry.MatchedLength.HasValue)) return false;
        int candidate = legacy ? legacyLength : entry.MatchedLength.Value;
        if (candidate <= 0 || candidate > text.Length - index) return false;
        int end = index + candidate;
        if (index > 0 && char.IsLowSurrogate(text[index]) && char.IsHighSurrogate(text[index - 1]) ||
            end < text.Length && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end])) return false;
        string original = text.Substring(index, candidate);
        if (!legacy && !string.Equals(original, entry.MatchedText, StringComparison.Ordinal)) return false;
        surface = original; length = candidate; return true;
    }
    internal static LemmaGroup[] GroupEntries(IEnumerable<EnhancedDictionaryEntry> entries, string text, int index, int legacyLength)
    {
        var valid = new List<MatchedEntry>();
        foreach (var entry in (entries ?? Array.Empty<EnhancedDictionaryEntry>()).Take(48))
            if (entry != null && !string.IsNullOrEmpty(entry.Expression) &&
                TryEntrySurface(entry, text, index, legacyLength, out string surface, out int length))
                valid.Add(new MatchedEntry(entry, surface, length));
        // LINQ GroupBy preserves first occurrence; the primary is selected
        // explicitly by longest validated surface, independent of wire order.
        return valid.GroupBy(m => (Expression: m.Entry.Expression, Reading: m.Entry.Reading ?? ""))
            .Select(group => new LemmaGroup(group.Key.Expression, group.Key.Reading, group.ToArray(),
                group.OrderByDescending(m => m.Length).First())).ToArray();
    }
    internal static PitchAccent[] PitchForGroup(LemmaGroup group)
    {
        var result = new List<PitchAccent>(); var seen = new HashSet<(string, int)>();
        foreach (var match in group.Matches)
            foreach (var pitch in (match.Entry.Pitch ?? Array.Empty<EnhancedDictionaryPitch>()).Take(6))
            {
                if (pitch == null) continue;
                string reading = pitch.Reading ?? ""; int morae = EnhancedLookupPitch.Morae(reading).Length;
                if (morae is < 1 or > 40) continue;
                foreach (int position in (pitch.Positions ?? Array.Empty<int>()).Distinct().Take(8))
                    if (position >= 0 && position <= morae && seen.Add((reading, position)))
                        result.Add(new PitchAccent(reading, position));
            }
        return result.ToArray();
    }
    private void SetStatus(string value)
    {
        if (!GodotObject.IsInstanceValid(status)) return;
        status.Text = value ?? ""; status.Visible = status.Text.Length > 0;
    }
    private EnhancedLookupActionButton ActionButton(string icon, string tooltip, bool disabled = false)
    {
        var button = new EnhancedLookupActionButton { LookupOwner = this, Disabled = disabled };
        SetAction(button, icon, tooltip); return button;
    }
    private void SetAction(Button button, string icon, string tooltip)
    {
        // Every action/state has the same logical icon and control extent.
        // Feedback changes this existing button, never inserts text into layout.
        button.Text = ""; button.SetMeta("lookup_icon", icon); button.Icon = icons[icon];
        button.TooltipText = tooltip; button.AccessibilityName = tooltip;
        button.AddThemeConstantOverride("icon_max_width", ActionIconSize());
        button.CustomMinimumSize = new Vector2(TextSize() + Pixels(.25f) * 2, TextSize() + Pixels(.16f) * 2);
        EnhancedFeatureIcons.ApplyIconButton(button, 0, 0);
    }
    internal Control MakeTooltip(string value)
    {
        if (closed || !IsInsideTree() || string.IsNullOrEmpty(value)) return null;
        Transform2D canvas = GetGlobalTransformWithCanvas(), final = GetWindow().GetFinalTransform();
        float ratio = Math.Clamp(Math.Max(canvas.X.Length(), canvas.Y.Length()), .5f, 8f);
        float sourceRaster = Math.Clamp(Math.Max(final.X.Length(), final.Y.Length()), .5f, 8f);
        Font face = tooltipFont.Get(EnhancedLookupSettings.FontFamily, true);
        if (face is SystemFont system) system.Oversampling = sourceRaster;
        else if (face is FontFile file) file.Oversampling = sourceRaster;
        int size = Math.Clamp((int)MathF.Round(TextSize(.9f) * ratio), 8, 576);
        string text = string.Concat((value ?? "").EnumerateRunes().Take(512).Select(r => r.ToString()));
        float limit = Math.Max(1, Math.Min(350 * ratio, GetWindow().GetVisibleRect().Size.X - 24 * ratio));
        float width = Math.Min(limit, Math.Max(1, text.Split('\n').Select(line => face.GetStringSize(line, HorizontalAlignment.Left, -1, size).X).DefaultIfEmpty(1).Max()));
        int padding = Math.Max(1, (int)MathF.Round(Pixels(.25f) * ratio));
        int border = Math.Max(1, (int)MathF.Round(ratio));
        var style = new StyleBoxFlat { BgColor = EnhancedUiTheme.Panel, BorderColor = EnhancedUiTheme.Border,
            BorderWidthLeft = border, BorderWidthRight = border, BorderWidthTop = border, BorderWidthBottom = border,
            CornerRadiusTopLeft = padding, CornerRadiusTopRight = padding, CornerRadiusBottomLeft = padding, CornerRadiusBottomRight = padding,
            ContentMarginLeft = padding, ContentMarginRight = padding, ContentMarginTop = padding, ContentMarginBottom = padding };
        var panel = new PanelContainer { Theme = tooltipTheme, MouseFilter = MouseFilterEnum.Ignore };
        panel.AddThemeStyleboxOverride("panel", style); panel.TreeExiting += style.Dispose;
        var label = new Label { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(width, 0), MouseFilter = MouseFilterEnum.Ignore };
        label.AddThemeFontOverride("font", face); label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", EnhancedUiTheme.Text); panel.AddChild(label);
        return panel;
    }
    private void CloseChildren()
    {
        foreach (var child in children.ToArray()) if (GodotObject.IsInstanceValid(child)) child.Close(false);
        children.Clear();
    }
    internal static string QuerySlice(string text, int index)
    {
        int end = Math.Min(text.Length, index + 40);
        if (end < text.Length && end > index && char.IsHighSurrogate(text[end - 1]) && char.IsLowSurrogate(text[end])) end--;
        return text[index..end];
    }
    private Label Wrap(string value, float scale = 1)
    {
        var label = new Label { Text = value, AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        label.SetMeta("lookup_font_scale", scale);
        label.AddThemeFontOverride("font", font.Get(EnhancedLookupSettings.FontFamily, true));
        label.AddThemeFontSizeOverride("font_size", TextSize(scale)); return label;
    }
    private void AddGroup(LemmaGroup group, Selection selection)
    {
        var box = new VBoxContainer(); cards.AddChild(box);
        if (group.Reading.Length > 0 && group.Reading != group.Expression) box.AddChild(Wrap(group.Reading, .82f));
        var heading = new HBoxContainer(); box.AddChild(heading);
        var headword = Wrap(group.Expression, 1.2f); headword.SizeFlagsHorizontal = SizeFlags.ExpandFill; heading.AddChild(headword);
        var pitchAccents = PitchForGroup(group);
        if (pitchAccents.Length > 0)
        {
            var pitchRow = new HFlowContainer(); box.AddChild(pitchRow);
            foreach (var pitch in pitchAccents)
                pitchRow.AddChild(new EnhancedLookupPitch { Reading = pitch.Reading, Downstep = pitch.Downstep,
                    DisplayFont = font.Get(EnhancedLookupSettings.FontFamily, true), FontSize = TextSize() });
        }
        // Freeze the combined term and longest actual surface before wiring any
        // async action. Exclusions are applied to each real dictionary, below.
        var term = TermForGroup(group, profile?.ExcludedGlossaries);
        var buttons = new HBoxContainer(); heading.AddChild(buttons);
        var wordAudio = ActionButton("word", anki == null ? "発音の設定を確認してください" : "単語の発音を再生（JapanesePod101）", anki == null);
        buttons.AddChild(wordAudio);
        wordAudio.Pressed += async () => await PlayWord(term, selection, wordAudio);
        if (!selection.Recursive && selection.Snapshot?.Voices.Count > 0)
        {
            var voice = ActionButton("entry", "ゲームの台詞を再生"); buttons.AddChild(voice);
            voice.Pressed += () => PlayEntry(selection);
        }
        string addTip = anki == null ? "Anki の登録設定を確認してください" : "Anki に追加";
        if (!selection.Recursive && selection.Snapshot?.ScreenshotAvailable != true) addTip += "（この履歴の場面画像はありません）";
        var add = ActionButton("add", addTip, anki == null || selection.Length <= 0); buttons.AddChild(add);
        add.Pressed += async () => await Mine(term, selection, add);
        foreach (var dictionary in group.Matches.GroupBy(match => (match.Entry.DictionaryId, Name: match.Entry.Dictionary ?? "")))
        {
            var section = new VBoxContainer(); box.AddChild(section);
            var dictionaryRow = new HFlowContainer(); section.AddChild(dictionaryRow); dictionaryRow.AddChild(DictionaryTag(dictionary.Key.Name));
            var entries = dictionary.Select(match => match.Entry).ToArray();
            var metadata = entries.Select(entry => string.Join(" → ", entry.Deinflections ?? Array.Empty<string>()))
                .Concat(entries.SelectMany(entry => entry.Tags ?? Array.Empty<string>()))
                .Concat(entries.SelectMany(entry => entry.Frequencies ?? Array.Empty<EnhancedDictionaryFrequency>())
                    .Where(frequency => frequency != null).Select(frequency => frequency.Dictionary + ": " + frequency.Display))
                .Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.Ordinal).ToArray();
            if (metadata.Length > 0) section.AddChild(Wrap(string.Join("  ·  ", metadata), .82f));
            foreach (var entry in entries)
            {
                var definitions = new EnhancedRubyText { LookupEngine = engine, Recursive = true,
                    BbcodeEnabled = true, FitContent = true, ScrollActive = false, SelectionEnabled = true,
                    AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    MouseFilter = Control.MouseFilterEnum.Pass };
                definitions.UseNativeMetadata = true; definitionsByLabel[definitions] = entry;
                SetDefinitions(definitions, entry); ApplyDescendantFonts(definitions); section.AddChild(definitions);
            }
        }
        box.AddChild(new HSeparator()); ApplyDescendantFonts(box);
    }
    internal static EnhancedAnki.Term TermForGroup(LemmaGroup group, IEnumerable<string> excludedGlossaries)
    {
        var excluded = new HashSet<string>(excludedGlossaries ?? Array.Empty<string>(), StringComparer.Ordinal);
        var sections = new List<string>();
        foreach (var dictionary in group.Matches.GroupBy(match => (match.Entry.DictionaryId, Name: match.Entry.Dictionary ?? "")))
        {
            // Never replace a dictionary identity with a joined group title
            // before applying Memento's per-dictionary exclusion policy.
            if (excluded.Contains(dictionary.Key.Name)) continue;
            string glossary = string.Join("\n", dictionary.SelectMany(match => match.Entry.GlossaryText ?? Array.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal));
            if (glossary.Length > 0) sections.Add("【" + dictionary.Key.Name + "】\n" + glossary);
        }
        string pitch = string.Join(" · ", PitchForGroup(group).Select(item => item.Reading + " [" + item.Downstep + "]"));
        return new EnhancedAnki.Term { Expression = group.Expression, Reading = group.Reading,
            GlossaryText = string.Join("\n\n", sections), PitchHtml = WebUtility.HtmlEncode(pitch),
            DictionaryTags = string.Join(" ", group.Matches.SelectMany(match => match.Entry.Tags ?? Array.Empty<string>())
                .Where(value => !string.IsNullOrEmpty(value)).Distinct(StringComparer.Ordinal)),
            FuriganaHtml = group.Reading.Length > 0 && group.Reading != group.Expression
                ? "<ruby>" + WebUtility.HtmlEncode(group.Expression) + "<rt>" + WebUtility.HtmlEncode(group.Reading) + "</rt></ruby>"
                : WebUtility.HtmlEncode(group.Expression) };
    }
    private async Task PlayWord(EnhancedAnki.Term term, Selection selection, Button button)
    {
        if (closed || selection.Request != request) return;
        long playback = ++audioRequest;
        bool OwnsButton() => !closed && selection.Request == request && GodotObject.IsInstanceValid(button);
        bool IsLatest() => playback == audioRequest && OwnsButton();
        button.Disabled = true;
        SetAction(button, "word", "単語の発音を再生（JapanesePod101）");
        try
        {
            byte[] data = await anki.FetchWordAudioAsync(term, cancellation.Token);
            if (!IsLatest()) return;
            if (data.Length == 0) { SetAction(button, "error", "この語句の発音は見つかりませんでした。クリックすると再試行します。"); return; }
            replayQueue.Clear();
            audio.Stop(); audio.VolumeDb = 0; audio.Stream = new AudioStreamMP3 { Data = data }; audio.Play();
        }
        catch (OperationCanceledException)
        {
            if (IsLatest() && !cancellation.IsCancellationRequested)
                SetAction(button, "error", "発音の取得がタイムアウトしました。クリックすると再試行します。");
        }
        catch (Exception)
        {
            if (IsLatest())
                SetAction(button, "error", "発音を読み込めませんでした。クリックすると再試行します。");
        }
        finally { if (OwnsButton()) button.Disabled = false; }
    }
    private void PlayEntry(Selection selection)
    {
        if (closed || !GodotObject.IsInstanceValid(engine) || selection.Request != request || selection.Snapshot == null) return;
        ++audioRequest;
        audio.Stop(); replayQueue.Clear();
        foreach (var clip in selection.Snapshot.Voices) replayQueue.Enqueue(clip);
        PlayNextEntry();
    }
    private void PlayNextEntry()
    {
        if (closed || !GodotObject.IsInstanceValid(engine)) return;
        while (replayQueue.Count > 0)
        {
        var voice = replayQueue.Dequeue();
        if (engine.Prefs == null || !engine.Prefs.CanPlayCharVoice(voice.Character)) continue;
        var stream = Wa2Resource.GetVoiceStream(voice.Label, voice.Id, voice.Character);
        if (stream != null) { audio.Stop(); audio.Stream = stream;
            audio.VolumeDb = voice.Volume <= 0 ? -100 : Mathf.LinearToDb(voice.Volume / 256.0f); audio.Play(); return; }
        }
    }
    private static string AnkiCheckTooltip(EnhancedAnki.CheckResult check, EnhancedAnki.Draft draft)
    {
        if (check.Version < 6) return "AnkiConnect 6 以降が必要です。";
        if (!check.Decks.Contains(draft.Deck, StringComparer.Ordinal)) return "指定した Anki デッキが見つかりません。登録設定を確認してください。";
        if (!check.Models.Contains(draft.Model, StringComparer.Ordinal)) return "Memento で指定したノートタイプが見つかりません。";
        if (draft.Fields.Keys.Any(field => !check.ModelFields.Contains(field, StringComparer.Ordinal))) return "ノートタイプの項目と Memento のテンプレートが一致していません。";
        if (check.Duplicate) return "重複または無効なノートのため追加できませんでした。";
        if (draft.MissingMedia.Count > 0) return "この履歴の場面画像がないため追加できません。";
        return "Anki に追加できませんでした。登録設定を確認してください。";
    }
    private static string AnkiErrorTooltip(string message)
    {
        if (message.Contains("unsupported", StringComparison.OrdinalIgnoreCase)) return "Anki のテンプレートに未対応の項目があります。";
        if (message.Contains("defaults changed", StringComparison.OrdinalIgnoreCase)) return "Anki の設定が変わりました。辞書を開き直してください。";
        if (message.Contains("screenshot", StringComparison.OrdinalIgnoreCase)) return "この履歴の場面画像を用意できないため追加できません。";
        if (message.Contains("dictionary-lookup deck", StringComparison.OrdinalIgnoreCase)) return "辞書内検索用のデッキを登録設定で指定してください。";
        if (message.Contains("encoder", StringComparison.OrdinalIgnoreCase)) return "音声・画像の変換を準備できませんでした。アプリを開き直してください。";
        return "Anki に追加できませんでした。AnkiConnect と登録設定を確認してください。";
    }
    private async Task Mine(EnhancedAnki.Term term, Selection selection, Button button)
    {
        if (closed || selection.Request != request || button.Disabled) return;
        button.Disabled = true;
        bool canRetry = true;
        try
        {
            EnhancedFlowTrace.Mark("anki.mine.begin");
            SetAction(button, "add", "Anki を確認中…");
            CancellationToken token = cancellation.Token;
            string recursiveDeck = EnhancedLookupSettings.RecursiveDeck, gameDeck = EnhancedLookupSettings.GameDeck;
            EnhancedAnki.Profile frozenProfile = profile;
            // Freeze only resource identities on main. Archive reads, PNG
            // copies and draft hashing must not execute in the click callback.
            EnhancedFlowTrace.Mark("anki.prepare.identities.begin");
            var voices = selection.Recursive || selection.Snapshot == null ? Array.Empty<EnhancedOriginalResources.Descriptor>() :
                selection.Snapshot.Voices.Select(voice => {
                    if (voice.Label is < 0 or > 9999 || voice.Id is < 0 or > 9999 || voice.Character is < 0 or > 99)
                        throw new InvalidDataException("mining_voice_identity");
                    return EnhancedOriginalResources.Describe(voice.ResourceName) ?? throw new InvalidDataException("mining_voice_unavailable");
                }).ToArray();
            EnhancedFlowTrace.Mark("anki.prepare.identities.end");
            var draft = await Task.Run(() => {
                token.ThrowIfCancellationRequested();
                EnhancedFlowTrace.Mark("anki.prepare.snapshot.begin");
                var context = new EnhancedAnki.Context { Sentence = selection.Sentence, SelectionStart = selection.Start, SelectionLength = selection.Length,
                    Translation = selection.Translation ?? "", Title = selection.Recursive ? "" : "WHITE ALBUM2", Recursive = selection.Recursive,
                    ContextText = selection.Sentence, ScreenshotPng = selection.Recursive ? null : selection.Snapshot?.ScreenshotPng,
                    EntryAudioExtension = "ogg" };
                EnhancedFlowTrace.Mark("anki.prepare.snapshot.end");
                EnhancedFlowTrace.Mark("anki.prepare.voices.begin");
                context.EntryAudioClips = voices.Select(voice => ReadMiningVoice(voice, token)).ToArray();
                EnhancedFlowTrace.Mark("anki.prepare.voices.end");
                token.ThrowIfCancellationRequested();
                EnhancedFlowTrace.Mark("anki.prepare.draft.begin");
                var prepared = EnhancedAnki.PrepareOwned(frozenProfile, term, context, recursiveDeck, gameDeck);
                EnhancedFlowTrace.Mark("anki.prepare.draft.end");
                return prepared;
            }, token);
            if (closed || selection.Request != request || !GodotObject.IsInstanceValid(button)) return;
            EnhancedFlowTrace.Mark("anki.check.begin");
            var check = await Task.Run(() => anki.CheckAsync(draft, token), token);
            EnhancedFlowTrace.Mark("anki.check.end");
            if (closed || selection.Request != request || !GodotObject.IsInstanceValid(button)) return;
            if (!check.Ready) { SetAction(button, "error", AnkiCheckTooltip(check, draft)); return; }
            SetAction(button, "add", "Anki に追加中…");
            EnhancedFlowTrace.Mark("anki.add.begin");
            await Task.Run(() => anki.AddAsync(draft, token), token);
            EnhancedFlowTrace.Mark("anki.add.end");
            if (!closed && selection.Request == request && GodotObject.IsInstanceValid(button))
            {
                canRetry = false;
                button.SetMeta("lookup_added", true);
                SetAction(button, "done", "追加済み · " + draft.Deck);
            }
        }
        catch (EnhancedAnki.AddOutcomeUnknownException)
        {
            canRetry = false;
            if (!closed && selection.Request == request && GodotObject.IsInstanceValid(button))
                SetAction(button, "error", "Anki の登録結果を確認できませんでした。Anki で登録状態を確認してから辞書を開き直してください。");
        }
        catch (OperationCanceledException)
        {
            if (!closed && selection.Request == request && !cancellation.IsCancellationRequested && GodotObject.IsInstanceValid(button))
                SetAction(button, "error", "Anki の確認がタイムアウトしました。AnkiConnect の接続をご確認ください。");
        }
        catch (Exception ex)
        {
            if (!closed && selection.Request == request && GodotObject.IsInstanceValid(button))
                SetAction(button, "error", AnkiErrorTooltip(ex.Message));
        }
        finally
        {
            EnhancedFlowTrace.Mark("anki.mine.end");
            if (canRetry && !closed && selection.Request == request && GodotObject.IsInstanceValid(button))
                button.Disabled = false;
        }
    }

    private static byte[] ReadMiningVoice(EnhancedOriginalResources.Descriptor voice, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!EnhancedOriginalResources.ArchiveUnchanged(voice)) throw new InvalidDataException("mining_voice_archive_changed");
        byte[] bytes = Wa2Resource.ReadFrozenFileBuffer(voice, 24 << 20);
        if (bytes.Length < 4 || bytes[0] != 'O' || bytes[1] != 'g' || bytes[2] != 'g' || bytes[3] != 'S' ||
            !EnhancedOriginalResources.ArchiveUnchanged(voice)) throw new InvalidDataException("mining_voice_format");
        return bytes;
    }
    // Kept for the overlay hit-policy interface; scene capture is Anki-only.
    public bool SceneShowing => false;
    public override void _Input(InputEvent input)
    {
        EnhancedLookup.Track(GetWindow(), input);
        if (input is InputEventKey key && key.WindowId == GetWindow().GetWindowId() && key.Pressed && key.Keycode == Key.Escape && EnhancedLookup.IsTopmost(this))
        { GetViewport().SetInputAsHandled(); Close(); }
    }
    public override void _ExitTree()
    {
        closed = true; cancellation.Cancel(); anki?.Dispose(); font.Dispose(); tooltipFont.Dispose();
        // Lookup/media continuations can still use this token after TreeExiting.
        // No WaitHandle is used; retain the canceled source until they unwind.
        EnhancedLookupSettings.Changed -= ApplyFont;
        EnhancedUiTheme.Changed -= ApplyFont;
        foreach (var resource in appearanceResources) resource.Dispose(); appearanceResources.Clear();
        boldFont?.Dispose(); italicFont?.Dispose(); boldItalicFont?.Dispose();
        CloseChildren();
    }
}

// Godot's generated tooltip is outside the popup's scaled canvas. These two
// controls delegate only tooltip presentation; their input/action behavior is
// still the native Button/PanelContainer implementation.
internal partial class EnhancedLookupActionButton : Button
{
    internal EnhancedLookupPopup LookupOwner;
    public override Control _MakeCustomTooltip(string forText)
        => GodotObject.IsInstanceValid(LookupOwner) ? LookupOwner.MakeTooltip(forText) : null;
}
internal partial class EnhancedLookupDictionaryBadge : PanelContainer
{
    internal EnhancedLookupPopup LookupOwner;
    public override Control _MakeCustomTooltip(string forText)
        => GodotObject.IsInstanceValid(LookupOwner) ? LookupOwner.MakeTooltip(forText) : null;
}
