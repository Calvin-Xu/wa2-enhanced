// SPDX-License-Identifier: MIT
// Companion ruby and optional Transcript lookup cells from the native drawing.
// The short-lived observer never changes glyph visibility or transforms.
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

public sealed record EnhancedRubySpan(int Start, int Length, string Reading);

public partial class EnhancedRubyObserver : RichTextEffect
{
    [Export] public string bbcode { get; set; } = "wa2_ruby_geometry";
    internal Action<CharFXTransform> Observe;
    public override bool _ProcessCustomFX(CharFXTransform glyph)
    { if (!glyph.Outline && glyph.Visible) Observe?.Invoke(glyph); return true; }
}

public partial class EnhancedRubyText : EnhancedLookupText
{
    private sealed record Glyph(int Start, int End, Rect2 Cell, float Baseline, int FontSize);
    private sealed record Annotation(string Reading, Rect2 Base, int FontSize);
    private sealed record Frame(char Tag, int Start);
    private readonly List<Glyph> glyphs = new();
    private readonly HashSet<(int Start, int End, Vector2 Position)> glyphKeys = new();
    private readonly List<Annotation> annotations = new();
    private readonly List<EnhancedRubySpan> ruby = new();
    private readonly Dictionary<int, int> styledSizes = new();
    private EnhancedRubyObserver observer;
    private StyleBox normalStyle, rubyStyle;
    private string richBody = "", layoutIdentity;
    private bool observing;
    private ulong observationFrame;
    private int observedFrames;
    private int[] nativeToSemantic = Array.Empty<int>();
    private int baseLineGap = 6, appliedLineGap = -1;
    private int baseParagraphGap, appliedParagraphGap = -1;
    private int baseTableGap, appliedTableGap = -1, reserve;
    // Transcript JP labels opt in. Dictionary/glossary rich labels keep their
    // native metadata policy, and translated Transcript labels do not opt in.
    public bool CaptureLookupGeometry;
    private string lookupLayoutIdentity;
    private Glyph[] lookupGlyphs = Array.Empty<Glyph>();
    private bool lookupGeometryReady, lookupLayoutDirty = true;
    public bool LookupGeometryReady => CaptureLookupGeometry && lookupGeometryReady;
    public int LookupGlyphCellCount => lookupGlyphs.Length;
    public Rect2[] LookupGlyphRects => lookupGlyphs.Select(g => g.Cell).ToArray();
    public int[] LookupGlyphStarts => lookupGlyphs.Select(g => g.Start).ToArray();
    protected override string LookupGeometryKind => CaptureLookupGeometry ? "native-rendered-glyph-cells" : base.LookupGeometryKind;
    public int RubyDrawnSpanCount => annotations.Count;
    public Rect2[] RubyBaseRects => annotations.Select(a => a.Base).ToArray();
    public IReadOnlyList<EnhancedRubySpan> RubySpans => ruby;

    public static (string Plain, EnhancedRubySpan[] Ruby) ParseOriginal(string value, int segment = -1)
    {
        value ??= "";
        var plain = new StringBuilder(value.Length); var spans = new List<EnhancedRubySpan>();
        var tags = new Stack<Frame>(); int currentSegment = 0;
        for (int index = 0; index < value.Length; index++)
        {
            char c = value[index];
            if (c == '\\' && index + 1 < value.Length)
            {
                char next = value[++index];
                if (next == 'k') { if (segment >= 0 && currentSegment >= segment) break; currentSegment++; plain.Append('\n'); }
                else if (next == 'n') plain.Append('\n');
                else if ("<>\\^|~".Contains(next)) plain.Append(next);
                continue;
            }
            if (c == '<' && index + 1 < value.Length)
            {
                char tag = char.ToUpperInvariant(value[index + 1]);
                if ("ABCDFKRSW".Contains(tag) && tags.Count < 16)
                {
                    tags.Push(new Frame(tag, plain.Length)); index++;
                    if (tag is 'F' or 'S' or 'W')
                    { while (index + 1 < value.Length && char.IsAsciiDigit(value[index + 1])) index++; if (index + 1 < value.Length && value[index + 1] == ':') index++; }
                    continue;
                }
            }
            if (c == '>' && tags.Count > 0) { tags.Pop(); continue; }
            if (c == '|' && tags.Count > 0 && tags.Peek().Tag == 'R')
            {
                int end = index + 1; bool escaped = false;
                for (; end < value.Length; end++)
                { if (value[end] == '>' && !escaped) break; if (value[end] == '\\' && !escaped) escaped = true; else escaped = false; }
                if (end < value.Length)
                {
                    Frame frame = tags.Peek(); string reading = DecodeReading(value[(index + 1)..end]);
                    if (plain.Length > frame.Start && reading.Length is > 0 and <= 256)
                        spans.Add(new EnhancedRubySpan(frame.Start, plain.Length - frame.Start, reading));
                    index = end - 1; continue;
                }
            }
            if (c is '\r' or '\0' or '^' or '`' or '~') continue;
            plain.Append(c);
        }
        return (plain.ToString(), spans.ToArray());
    }
    private static string DecodeReading(string reading)
    {
        var text = new StringBuilder(reading.Length);
        for (int n = 0; n < reading.Length; n++)
        {
            char c = reading[n];
            if (c == '\\' && n + 1 < reading.Length && "<>\\^|~".Contains(reading[n + 1])) c = reading[++n];
            if (!char.IsControl(c)) text.Append(c);
        }
        return text.ToString();
    }
    public void SetOriginalText(string value, int segment = -1)
    { var document = ParseOriginal(value, segment); SetRubyText(document.Plain, document.Ruby); }
    public void SetRubyText(string plain, IReadOnlyList<EnhancedRubySpan> spans, string richText = null)
    {
        SemanticText = plain ?? ""; ruby.Clear();
        if (spans != null) foreach (var item in spans.Take(256))
            if (item != null && item.Start >= 0 && item.Length > 0 && item.Start <= SemanticText.Length - item.Length &&
                item.Reading?.Length is > 0 and <= 256 && Boundary(SemanticText, item.Start) && Boundary(SemanticText, item.Start + item.Length)) ruby.Add(item);
        richBody = richText ?? (LookupEnabled ? Searchable(SemanticText) : Escape(SemanticText));
        UseNativeMetadata = LookupEnabled;
        BbcodeEnabled = true; Threaded = false; layoutIdentity = null; annotations.Clear(); glyphs.Clear();
        lookupLayoutIdentity = null; InvalidateLookupGeometry();
        styledSizes.Clear(); ParseStyledSizes(richBody);
        if (ruby.Count == 0)
        {
            Text = richBody; observing = false;
            if (rubyStyle != null) { RemoveThemeStyleboxOverride("normal"); rubyStyle.Dispose(); rubyStyle = null; }
            if (appliedLineGap >= 0) AddThemeConstantOverride("line_separation", baseLineGap);
            if (appliedParagraphGap >= 0) AddThemeConstantOverride("paragraph_separation", baseParagraphGap);
            if (appliedTableGap >= 0) AddThemeConstantOverride("table_v_separation", baseTableGap);
            appliedLineGap = appliedParagraphGap = appliedTableGap = -1; reserve = 0;
            if (CaptureLookupGeometry) EnsureObserver();
            return;
        }
        EnsureObserver(); Text = richBody;
    }
    private static bool Boundary(string text, int at)
        => at <= 0 || at >= text.Length || !char.IsHighSurrogate(text[at - 1]) || !char.IsLowSurrogate(text[at]);
    private static string Escape(string text)
    { var result = new StringBuilder(text.Length); foreach (char c in text) result.Append(c == '[' ? "[lb]" : c == ']' ? "[rb]" : c.ToString()); return result.ToString(); }
    private static string Searchable(string text)
    {
        var result = new StringBuilder(text.Length * 25); int offset = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune)) result.Append(rune.ToString());
            else result.Append("[url=wa2-lookup:").Append(offset).Append(']').Append(Escape(rune.ToString())).Append("[/url]");
            offset += rune.Utf16SequenceLength;
        }
        return result.ToString();
    }
    private void EnsureObserver()
    {
        if (observer != null) return;
        observer = new EnhancedRubyObserver { Observe = ObserveGlyph }; InstallEffect(observer);
    }
    public override void _Ready()
    {
        base._Ready();
        SnapshotNormalStyle();
        EnhancedUiTheme.Changed += RefreshTheme;
        Resized += InvalidateLookupGeometry;
        ThemeChanged += InvalidateLookupGeometry;
        if (ruby.Count > 0 || CaptureLookupGeometry) EnsureObserver();
    }
    public override void _Process(double delta)
    {
        // Invalidate a stale hit map before base._Process can use it after a
        // font/style/width change. Moving/scrolled parents need no regeneration:
        // both recorded cells and the inverse-transformed pointer are local.
        if (CaptureLookupGeometry && lookupLayoutDirty && IsVisibleInTree() && IsInsideTree()) PrepareRubyLayout();
        base._Process(delta);
        if ((ruby.Count == 0 && !CaptureLookupGeometry) || !IsVisibleInTree() || !IsInsideTree()) return;
        if (ruby.Count > 0 || lookupLayoutDirty) PrepareRubyLayout();
        if (observing && observedFrames >= 2 && observationFrame < Engine.GetProcessFrames())
        {
            if (CaptureLookupGeometry) CompleteLookupGeometry();
            BuildAnnotations(); observing = false; Text = richBody; QueueRedraw();
        }
    }
    // Manual Transcript layout must reserve ruby space synchronously, before
    // measuring content height or placing the following history entry.
    public void PrepareRubyLayout()
    {
        if ((ruby.Count == 0 && !CaptureLookupGeometry) || Size.X <= 0) return;
        Font font = GetThemeFont("normal_font"); int size = GetThemeFontSize("normal_font_size");
        bool changed = false;
        if (ruby.Count > 0)
        {
            int largest = ruby.Select(span => StyledSizeAt(span.Start, size)).DefaultIfEmpty(size).Max();
            int nextReserve = (int)Math.Ceiling(font.GetHeight(Math.Clamp((int)Math.Round(largest * .52), 9, 40))) + 4;
            int actualGap = GetThemeConstant("line_separation");
            int actualParagraphGap = GetThemeConstant("paragraph_separation");
            bool tables = richBody.Contains("[table", StringComparison.Ordinal);
            int actualTableGap = GetThemeConstant("table_v_separation");
            bool changedTable = tables ? actualTableGap != appliedTableGap : appliedTableGap >= 0;
            bool changedGap = actualGap != appliedLineGap || actualParagraphGap != appliedParagraphGap || changedTable;
            if (actualGap != appliedLineGap) baseLineGap = Math.Max(0, actualGap);
            if (actualParagraphGap != appliedParagraphGap) baseParagraphGap = Math.Max(0, actualParagraphGap);
            if (tables && actualTableGap != appliedTableGap) baseTableGap = Math.Max(0, actualTableGap);
            string identity = Size.X.ToString("R", CultureInfo.InvariantCulture) + ":" + font.GetInstanceId() + ":" + size + ":" + nextReserve;
            if (layoutIdentity != identity || changedGap)
            { layoutIdentity = identity; reserve = nextReserve; ApplySpacing(); changed = true; }
        }
        if (CaptureLookupGeometry && (changed || lookupLayoutDirty))
        {
            StyleBox style = GetThemeStylebox("normal");
            Vector2 offset = style.GetOffset(), minimum = style.GetMinimumSize();
            string identity = FormattableString.Invariant($"{Size.X:R}:{Size.Y:R}:{font.GetInstanceId()}:{size}:{offset.X:R}:{offset.Y:R}:{minimum.X:R}:{minimum.Y:R}:{GetContentHeight()}:{GetLineCount()}:{GetThemeConstant("line_separation")}:{GetThemeConstant("paragraph_separation")}");
            if (lookupLayoutIdentity != identity)
            {
                lookupLayoutIdentity = identity; lookupGeometryReady = false; lookupGlyphs = Array.Empty<Glyph>(); changed = true;
            }
            lookupLayoutDirty = false;
        }
        if (changed) BeginObservation();
    }
    private void SnapshotNormalStyle()
    {
        if (rubyStyle != null) RemoveThemeStyleboxOverride("normal");
        var snapshot = GetThemeStylebox("normal").Duplicate() as StyleBox;
        normalStyle?.Dispose(); normalStyle = snapshot;
    }
    private void RefreshTheme()
    {
        if (!IsInsideTree()) return;
        SnapshotNormalStyle(); layoutIdentity = lookupLayoutIdentity = null;
        InvalidateLookupGeometry(); PrepareRubyLayout(); QueueRedraw();
    }
    private void ApplySpacing()
    {
        if (normalStyle == null) SnapshotNormalStyle();
        rubyStyle?.Dispose(); rubyStyle = normalStyle.Duplicate() as StyleBox;
        rubyStyle.ContentMarginTop = normalStyle.GetContentMargin(Side.Top) + reserve;
        AddThemeStyleboxOverride("normal", rubyStyle);
        appliedLineGap = baseLineGap + reserve; AddThemeConstantOverride("line_separation", appliedLineGap);
        // Explicit newlines create native paragraphs, not wrapped lines.
        // Each boundary needs the same annotation band as an automatic wrap.
        appliedParagraphGap = baseParagraphGap + reserve;
        AddThemeConstantOverride("paragraph_separation", appliedParagraphGap);
        if (richBody.Contains("[table", StringComparison.Ordinal))
        {
            appliedTableGap = baseTableGap + reserve;
            AddThemeConstantOverride("table_v_separation", appliedTableGap);
        }
        else if (appliedTableGap >= 0)
        { AddThemeConstantOverride("table_v_separation", baseTableGap); appliedTableGap = -1; }
    }
    private void BeginObservation()
    {
        EnsureObserver(); observing = true; observedFrames = 0; observationFrame = 0; glyphs.Clear(); glyphKeys.Clear(); annotations.Clear();
        if (CaptureLookupGeometry) { lookupGeometryReady = false; lookupGlyphs = Array.Empty<Glyph>(); }
        Text = "[wa2_ruby_geometry]" + richBody + "[/wa2_ruby_geometry]";
        nativeToSemantic = Align(GetParsedText(), SemanticText);
        QueueRedraw();
    }
    private static int[] Align(string rendered, string semantic)
    {
        var result = new List<int>(); int source = 0;
        foreach (var rune in rendered.EnumerateRunes())
        {
            while (source < semantic.Length && char.IsWhiteSpace(semantic[source]) && !semantic.AsSpan(source).StartsWith(rune.ToString(), StringComparison.Ordinal)) source++;
            if (source < semantic.Length && semantic.AsSpan(source).StartsWith(rune.ToString(), StringComparison.Ordinal))
            { result.Add(source); source += rune.Utf16SequenceLength; }
            else if (Rune.IsWhiteSpace(rune)) result.Add(-1);
            else return Array.Empty<int>();
        }
        result.Add(semantic.Length); return result.ToArray();
    }
    private void ObserveGlyph(CharFXTransform glyph)
    {
        if (!observing || nativeToSemantic.Length == 0) return;
        ulong frame = Engine.GetProcessFrames();
        if (observationFrame != frame) { observationFrame = frame; observedFrames++; glyphs.Clear(); glyphKeys.Clear(); }
        int first = glyph.Range.X, end = glyph.Range.Y;
        if (glyphs.Count >= 65536 || first < 0 || end <= first || end >= nativeToSemantic.Length || nativeToSemantic[first] < 0) return;
        int start = nativeToSemantic[first], finish = nativeToSemantic[end];
        if (finish <= start || (!CaptureLookupGeometry && !ruby.Any(span => finish > span.Start && start < span.Start + span.Length))) return;
        int size = StyledSizeAt(start, GetThemeFontSize("normal_font_size"));
        var server = TextServerManager.GetPrimaryInterface();
        float advance = server.FontGetGlyphAdvance(glyph.Font, size, glyph.GlyphIndex).X;
        float ascent = (float)server.FontGetAscent(glyph.Font, size), descent = (float)server.FontGetDescent(glyph.Font, size);
        Vector2 position = glyph.Transform.Origin + glyph.Offset;
        if (!position.IsFinite() || !float.IsFinite(advance) || advance <= 0) return;
        var cell = new Rect2(position.X, position.Y - ascent, advance, ascent + descent);
        if (glyphKeys.Add((start, finish, cell.Position)))
            glyphs.Add(new Glyph(start, finish, cell, position.Y, size));
    }
    private void CompleteLookupGeometry()
    {
        // Origins include RichTextLabel's actual style/ruby offsets and line
        // placement. Adjacent native glyph origins supply shaped advances;
        // the final cell on each baseline uses that glyph's native font advance.
        var completed = new List<Glyph>(glyphs.Count);
        foreach (var line in glyphs.GroupBy(g => g.Baseline).OrderBy(g => g.Key))
        {
            Glyph[] ordered = line.OrderBy(g => g.Cell.Position.X).ToArray();
            for (int n = 0; n < ordered.Length; n++)
            {
                Glyph glyph = ordered[n]; Rect2 cell = glyph.Cell;
                if (n + 1 < ordered.Length && ordered[n + 1].Cell.Position.X > cell.Position.X)
                    cell.Size = new Vector2(ordered[n + 1].Cell.Position.X - cell.Position.X, cell.Size.Y);
                completed.Add(glyph with { Cell = cell });
            }
        }
        lookupGlyphs = completed.ToArray(); lookupGeometryReady = true;
    }
    private void InvalidateLookupGeometry()
    {
        if (!CaptureLookupGeometry) return;
        lookupLayoutDirty = true; lookupLayoutIdentity = null;
        lookupGeometryReady = false; lookupGlyphs = Array.Empty<Glyph>();
    }
    public override int CharacterAt(Vector2 local)
    {
        if (!CaptureLookupGeometry) return base.CharacterAt(local);
        // No independent re-shaping or permissive width fallback for Transcript
        // Japanese. The same rendered cells work with or without a popup shield.
        if (!IsInsideTree() || !LookupEnabled) return -1;
        if (lookupLayoutDirty) PrepareRubyLayout();
        if (!lookupGeometryReady) return -1;
        foreach (var glyph in lookupGlyphs)
            if (glyph.Cell.HasPoint(local)) return glyph.Start;
        return -1;
    }
    private void BuildAnnotations()
    {
        annotations.Clear();
        foreach (var span in ruby)
        {
            var groups = glyphs.Where(g => g.End > span.Start && g.Start < span.Start + span.Length)
                .GroupBy(g => (int)Math.Round(g.Baseline)).OrderBy(g => g.Key).ToArray();
            string[] reading = span.Reading.EnumerateRunes().Select(r => r.ToString()).ToArray(); int consumed = 0;
            for (int n = 0; n < groups.Length; n++)
            {
                Glyph[] parts = groups[n].OrderBy(g => g.Cell.Position.X).ToArray(); if (parts.Length == 0) continue;
                Rect2 box = parts[0].Cell; foreach (var part in parts.Skip(1)) box = box.Merge(part.Cell);
                int covered = Math.Max(0, Math.Min(span.Start + span.Length, parts.Max(g => g.End)) - span.Start);
                int last = n + 1 == groups.Length ? reading.Length : Math.Clamp((int)Math.Round(reading.Length * covered / (double)span.Length), consumed, reading.Length);
                if (last > consumed) annotations.Add(new Annotation(string.Concat(reading[consumed..last]), box, parts.Max(g => g.FontSize)));
                consumed = last;
            }
        }
    }
    public override void _Draw()
    {
        if (annotations.Count == 0) return;
        Font font = GetThemeFont("normal_font"); Color color = GetThemeColor("default_color");
        foreach (var annotation in annotations)
        {
            // A fixed-height rich label clips its own native glyphs; do not
            // leave an annotation floating beyond the clipped base text.
            if (annotation.Base.Position.Y < 0 || annotation.Base.End.Y > Size.Y) continue;
            int size = Math.Clamp((int)Math.Round(annotation.FontSize * .52), 9, 40);
            float width = font.GetStringSize(annotation.Reading, HorizontalAlignment.Left, -1, size).X;
            while (size > 9 && width > annotation.Base.Size.X + size)
            { size--; width = font.GetStringSize(annotation.Reading, HorizontalAlignment.Left, -1, size).X; }
            float x = Math.Clamp(annotation.Base.GetCenter().X - width / 2, 0, Math.Max(0, Size.X - width));
            DrawString(font, new Vector2(x, annotation.Base.Position.Y - 3), annotation.Reading,
                HorizontalAlignment.Left, -1, size, color);
        }
    }
    private void ParseStyledSizes(string value)
    {
        var stack = new Stack<int>(); int current = 0;
        for (int n = 0; n < value.Length; n++)
        {
            if (value[n] != '[') continue; int end = value.IndexOf(']', n + 1); if (end < 0 || end - n > 128) continue;
            string token = value[(n + 1)..end];
            if (token.StartsWith("font_size=", StringComparison.Ordinal) && int.TryParse(token[10..], out int size))
            { stack.Push(current); current = Math.Clamp(size, 8, 96); }
            else if (token == "/font_size") current = stack.Count > 0 ? stack.Pop() : 0;
            else if (token.StartsWith("url=wa2-lookup:", StringComparison.Ordinal) && int.TryParse(token[15..], out int at)) styledSizes[at] = current;
            n = end;
        }
    }
    private int StyledSizeAt(int offset, int fallback)
        => styledSizes.TryGetValue(offset, out int value) && value > 0 ? value : fallback;
    public override void _ExitTree()
    {
        EnhancedUiTheme.Changed -= RefreshTheme;
        Resized -= InvalidateLookupGeometry; ThemeChanged -= InvalidateLookupGeometry;
        base._ExitTree(); if (observer != null) { observer.Observe = null; observer.Dispose(); observer = null; }
        rubyStyle?.Dispose(); rubyStyle = null;
        normalStyle?.Dispose(); normalStyle = null;
    }
}
