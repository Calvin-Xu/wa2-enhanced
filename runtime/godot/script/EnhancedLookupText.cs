// SPDX-License-Identifier: MIT
// Companion/popup lookup uses the same TextServer shaping as its plain label.
using Godot;
using System;
using System.Text;
using System.Collections.Generic;
using System.Linq;

public partial class EnhancedLookupText : RichTextLabel
{
    public Wa2EngineMain LookupEngine;
    public BacklogEntry LookupEntry;
    public string ExpectedRowFingerprint;
    public bool Recursive;
    // Transcript translations remain selectable, but are not Japanese lookup
    // targets. Other existing gameplay/dictionary callers keep their policy.
    public bool LookupEnabled = true;
    // Rich glossary spans use native RichTextLabel metadata hit regions, so
    // bold, variable font sizes, tables and ruby do not guess a plain-text X.
    public bool UseNativeMetadata;
    public string SemanticText;
    private int metadataIndex = -1;
    public override void _Ready()
    {
        MetaUnderlined = false;
        MetaHoverStarted += value =>
        {
            string tag = value.AsString();
            metadataIndex = tag.StartsWith("wa2-lookup:", StringComparison.Ordinal) && int.TryParse(tag[11..], out int offset) ? offset : -1;
        };
        MetaHoverEnded += _ => metadataIndex = -1;
        MouseExited += () => metadataIndex = -1;
    }
    private sealed record HitLine(TextLine Shape, int Start, int Length, float Top, float Height, float Width);
    private readonly List<HitLine> lines = new();
    private string shapedText;
    private float shapedWidth;
    private Font shapedFont;
    private int shapedSize, lastIndex = -1;
    private int shapedHeight;
    private double held;
    private string diagnosticHit;
    public override void _Input(InputEvent input) => EnhancedLookup.Track(GetWindow(), input);
    public override void _Process(double delta)
    {
        if (!LookupEnabled || !EnhancedLookupSettings.Active || !IsVisibleInTree() ||
            !EnhancedLookup.TryLocalPointer(GetWindow(), out Vector2 pointer, out Vector2 screen) || Recursive && !EnhancedLookupSettings.RecursiveLookups)
        { lastIndex = -1; held = 0; return; }
        // Both coordinates belong to this viewport. Native Transcript content
        // has a Node2D parent; mixing its screen transform with the Window's
        // transform can apply the desktop origin twice on macOS.
        Vector2 local = GetGlobalTransformWithCanvas().AffineInverse() * pointer;
        if (GetWindow() is EnhancedBacklogWindow transcript && EnhancedLookup.ParentPopup(this) == null &&
            !transcript.AllowsTextLookupAt(pointer))
        { lastIndex = -1; held = 0; return; }
        if (!EnhancedLookup.CanHover(this, pointer)) { lastIndex = -1; held = 0; return; }
        if (EnhancedRuntime.QaDiagnostics && GetWindow() is EnhancedBacklogWindow && local.Y >= -8 && local.Y < Math.Max(Size.Y, 100) + 8)
        {
            string key = $"{(int)local.X}:{(int)local.Y}:{(int)Size.Y}";
            if (key != diagnosticHit)
            {
                diagnosticHit = key;
                GD.Print(System.Text.Json.JsonSerializer.Serialize(new { kind = "enhanced_lookup_transcript_hit", label_id = GetInstanceId(),
                    geometry = LookupGeometryKind, x = local.X, y = local.Y,
                    width = Size.X, height = Size.Y, lines = GetLineCount(), index = CharacterAt(local) }));
            }
        }
        if (!new Rect2(Vector2.Zero, Size).HasPoint(local)) { lastIndex = -1; held = 0; return; }
        for (Node ancestor = GetParent(); ancestor is CanvasItem; ancestor = ancestor.GetParent())
            if (ancestor is Control clip && clip.ClipContents && !new Rect2(Vector2.Zero, clip.Size).HasPoint(clip.GetGlobalTransformWithCanvas().AffineInverse() * pointer))
            { lastIndex = -1; held = 0; return; }
        string semantic = SemanticText ?? (BbcodeEnabled ? GetParsedText() : Text);
        // A root popup's click shield suppresses native metadata enter/exit
        // signals on the original Transcript. Its plain/ruby source labels can
        // still be hit-tested with their measured native line geometry. Rich
        // dictionary children keep metadata regions and foreground priority.
        int index = UseNativeMetadata && EnhancedLookup.ParentPopup(this) != null ? metadataIndex : CharacterAt(local);
        if (index < 0 || index >= semantic.Length || char.IsWhiteSpace(semantic[index])) return;
        if (lastIndex != index) { lastIndex = index; held = 0; }
        held += delta;
        if (held < 0.15) return;
        held = -100000;
        EnhancedLookup.Open(this, LookupEngine, LookupEntry, semantic, index, screen, Recursive, false, ExpectedRowFingerprint);
    }
    protected virtual string LookupGeometryKind => "plain-line-shape";
    public virtual int CharacterAt(Vector2 local)
    {
        string value = SemanticText ?? (BbcodeEnabled ? GetParsedText() : Text);
        Font font = GetThemeFont("normal_font"); int size = GetThemeFontSize("normal_font_size");
        if (value != shapedText || Math.Abs(Size.X - shapedWidth) > 0.1 || font != shapedFont || size != shapedSize || shapedHeight != GetContentHeight())
        {
            foreach (var old in lines) old.Shape.Dispose(); lines.Clear();
            for (int line = 0; line < GetLineCount(); line++)
            {
                var span = GetLineRange(line); int first = ScalarOffset(value, span.X), end = ScalarOffset(value, span.Y);
                while (end > first && value[end - 1] is '\n' or '\r') end--;
                if ((AutowrapTrimFlags & TextServer.LineBreakFlag.TrimStartEdgeSpaces) != 0)
                    while (first < end && value[first] is ' ' or '\t') first++;
                if ((AutowrapTrimFlags & TextServer.LineBreakFlag.TrimEndEdgeSpaces) != 0)
                    while (end > first && value[end - 1] is ' ' or '\t') end--;
                var shaped = new TextLine(); shaped.AddString(value[first..end], font, size);
                lines.Add(new HitLine(shaped, first, value[first..end].EnumerateRunes().Count(), GetLineOffset(line), GetLineHeight(line), GetLineWidth(line)));
            }
            shapedText = value; shapedWidth = Size.X; shapedFont = font; shapedSize = size;
            shapedHeight = GetContentHeight();
        }
        foreach (var line in lines)
        {
            if (local.Y >= line.Top && local.Y < line.Top + line.Height && local.X >= 0 && local.X < line.Width)
            {
                var server = TextServerManager.GetPrimaryInterface();
                var rid = line.Shape.GetRid();
                if (Math.Abs(line.Shape.GetSize().X - line.Width) > 1) return -1;
                for (int scalar = 0; scalar < line.Length; scalar++)
                    foreach (var cell in server.ShapedTextGetSelection(rid, scalar, scalar + 1))
                        if (local.X >= Math.Min(cell.X, cell.Y) && local.X < Math.Max(cell.X, cell.Y))
                            return line.Start + ScalarOffset(value[line.Start..], scalar);
                return -1;
            }
        }
        return -1;
    }
    private static int ScalarOffset(string value, int scalar)
    { int offset = 0; foreach (var rune in value.EnumerateRunes()) { if (scalar-- <= 0) break; offset += rune.Utf16SequenceLength; } return offset; }
    public override void _ExitTree() { foreach (var line in lines) line.Shape.Dispose(); lines.Clear(); }
}
