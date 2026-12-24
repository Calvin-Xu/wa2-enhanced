// SPDX-License-Identifier: MIT
// Bounded, independent rendering of Yomichan structured glossary data. Dictionary
// strings are literal text; no HTML, script, URL or filesystem action is executed.
using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;

public static class EnhancedLookupGlossary
{
    public sealed record Ruby(int Start, int Length, string Reading);
    public sealed record Document(string RichText, string PlainText, Ruby[] RubySpans, bool Truncated);
    public static Document Render(JsonElement glossary, int fontSize, int maximumCharacters = 16000)
    {
        var writer = new Writer(Math.Clamp(fontSize, 12, 72), Math.Clamp(maximumCharacters, 256, 32000));
        writer.Root(glossary);
        return new Document(writer.Rich.ToString(), writer.Plain.ToString(), writer.RubySpans.ToArray(), writer.Truncated);
    }
    public static Document Plain(string text, int fontSize)
    {
        var writer = new Writer(Math.Clamp(fontSize, 12, 72), 16000); writer.Literal(text);
        return new Document(writer.Rich.ToString(), writer.Plain.ToString(), Array.Empty<Ruby>(), writer.Truncated);
    }
    private sealed class Writer
    {
        public readonly StringBuilder Rich = new(), Plain = new();
        public readonly List<Ruby> RubySpans = new();
        public bool Truncated;
        private readonly int fontSize, maximum;
        private int nodes;
        private readonly Stack<(bool Numbered, int Index)> lists = new();
        public Writer(int size, int limit) { fontSize = size; maximum = limit; }
        public void Root(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Array) { Node(value, 0); return; }
            int i = 0;
            foreach (var entry in value.EnumerateArray())
            { if (i++ > 0) Break(); Node(entry, 0); if (Truncated) break; }
        }
        public void Literal(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (var rune in text.EnumerateRunes())
            {
                if (Plain.Length + rune.Utf16SequenceLength > maximum) { Truncated = true; return; }
                string value = rune.ToString();
                if (rune.Value is 0 or < 0x20 && rune.Value is not 9 and not 10 and not 13) continue;
                if (rune.Value is 10 or 13) { if (rune.Value == 10) { Plain.Append('\n'); Rich.Append('\n'); } continue; }
                int offset = Plain.Length; Plain.Append(value);
                Rich.Append("[url=wa2-lookup:").Append(offset).Append(']');
                foreach (char c in value) Rich.Append(c == '[' ? "[lb]" : c == ']' ? "[rb]" : c.ToString());
                Rich.Append("[/url]");
            }
        }
        private void Break()
        { if (Plain.Length > 0 && Plain[^1] != '\n' && Plain.Length < maximum) { Plain.Append('\n'); Rich.Append('\n'); } }
        private static string String(JsonElement value, string name)
            => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
        private static IEnumerable<JsonElement> Children(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array) return value.EnumerateArray().ToArray();
            return new[] { value };
        }
        private void Node(JsonElement value, int depth)
        {
            if (Truncated || depth > 32 || ++nodes > 8192) { Truncated = true; return; }
            if (value.ValueKind == JsonValueKind.String) { Literal(value.GetString()); return; }
            if (value.ValueKind == JsonValueKind.Array)
            { foreach (var child in value.EnumerateArray()) Node(child, depth + 1); return; }
            if (value.ValueKind != JsonValueKind.Object) return;
            string type = String(value, "type"), tag = String(value, "tag").ToLowerInvariant();
            if (type == "text") { Literal(String(value, "text")); return; }
            if (type == "image" || tag == "img")
            { string alt = String(value, "alt"); if (alt.Length == 0) alt = String(value, "title"); if (alt.Length > 0) Literal("〔" + alt + "〕"); return; }
            value.TryGetProperty("content", out var content);
            if (tag == "br") { Break(); return; }
            if (tag == "hr") { Break(); Literal("────────"); Break(); return; }
            if (tag is "script" or "style" or "iframe" or "audio" or "video") return;
            if (tag == "rp") return;
            if (tag == "ruby")
            {
                int first = Plain.Length;
                foreach (var piece in Children(content))
                {
                    string childTag = String(piece, "tag").ToLowerInvariant();
                    if (childTag == "rt")
                    {
                        var reading = new StringBuilder();
                        if (piece.TryGetProperty("content", out var rt)) Extract(rt, reading, 0);
                        // An rt annotates only the preceding base run. Trailing
                        // okurigana, and subsequent base/rt pairs, stay separate.
                        if (Plain.Length > first && reading.Length is > 0 and <= 256)
                            RubySpans.Add(new Ruby(first, Plain.Length - first, reading.ToString()));
                        first = Plain.Length;
                    }
                    else if (childTag != "rp") Node(piece, depth + 1);
                }
                return;
            }
            if (tag is "rt") return;
            bool block = tag is "div" or "p" or "section" or "article" or "blockquote" or "details" or "summary" or "h1" or "h2" or "h3" or "h4";
            if (block) Break();
            if (tag is "ul" or "ol")
            {
                Break(); lists.Push((tag == "ol", 0));
                Node(content, depth + 1); lists.Pop(); Break(); return;
            }
            if (tag == "li")
            {
                Break(); if (lists.Count > 0) { var list = lists.Pop(); list.Index++; lists.Push(list); Literal(new string(' ', Math.Min(lists.Count - 1, 8) * 2) + (list.Numbered ? list.Index + ". " : "• ")); }
                else Literal("• ");
            }
            if (tag == "table") { Table(content, depth + 1); return; }
            if (tag is "thead" or "tbody" or "tfoot" or "tr" or "td" or "th") { Node(content, depth + 1); return; }
            var close = new Stack<string>();
            void Push(string opening, string closing) { Rich.Append(opening); close.Push(closing); }
            if (tag is "b" or "strong" or "summary" or "h1" or "h2" or "h3" or "h4") Push("[b]", "[/b]");
            if (tag is "i" or "em" or "cite") Push("[i]", "[/i]");
            if (tag is "u" or "a") Push("[u]", "[/u]");
            if (tag is "s" or "del" or "strike") Push("[s]", "[/s]");
            if (tag is "code" or "pre" or "kbd") Push("[code]", "[/code]");
            if (tag is "small" or "sub" or "sup") Push("[font_size=" + Math.Max(10, (int)Math.Round(fontSize * .75)) + "]", "[/font_size]");
            if (value.TryGetProperty("style", out var style) && style.ValueKind == JsonValueKind.Object) Style(style, Push);
            string language = String(value, "lang");
            if (language.Length is > 0 and < 16 && language.All(c => char.IsAsciiLetter(c) || c == '-')) Push("[lang=" + language + "]", "[/lang]");
            Node(content, depth + 1);
            while (close.Count > 0) Rich.Append(close.Pop());
            if (block || tag == "li") Break();
        }
        private void Style(JsonElement style, Action<string, string> push)
        {
            string weight = String(style, "fontWeight");
            if (weight is "bold" or "bolder" || int.TryParse(weight, out int numeric) && numeric >= 600) push("[b]", "[/b]");
            if (String(style, "fontStyle") is "italic" or "oblique") push("[i]", "[/i]");
            string color = String(style, "color");
            if (TryColor(color, out string foreground)) push("[color=" + foreground + "]", "[/color]");
            string background = String(style, "backgroundColor"); if (background.Length == 0) background = String(style, "background");
            if (TryColor(background, out string fill)) push("[bgcolor=" + fill + "]", "[/bgcolor]");
            string size = String(style, "fontSize");
            if (TryFontSize(size, fontSize, out int pixels)) push("[font_size=" + pixels + "]", "[/font_size]");
            string decoration = String(style, "textDecorationLine");
            if (style.TryGetProperty("textDecorationLine", out var lines) && lines.ValueKind == JsonValueKind.Array)
                decoration = string.Join(" ", lines.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()));
            if (decoration.Contains("underline", StringComparison.Ordinal)) push("[u]", "[/u]");
            if (decoration.Contains("line-through", StringComparison.Ordinal)) push("[s]", "[/s]");
            string align = String(style, "textAlign");
            if (align is "center" or "right") push("[" + align + "]", "[/" + align + "]");
        }
        private void Table(JsonElement content, int depth)
        {
            var rows = new List<JsonElement[]>();
            void Gather(JsonElement item, int nesting)
            {
                if (nesting > 8 || rows.Count >= 128) return;
                if (item.ValueKind == JsonValueKind.Array) { foreach (var next in item.EnumerateArray()) Gather(next, nesting + 1); return; }
                if (item.ValueKind != JsonValueKind.Object) return;
                string tag = String(item, "tag");
                if (!item.TryGetProperty("content", out var children)) return;
                if (tag == "tr") rows.Add(Children(children).Where(c => String(c, "tag") is "td" or "th").Take(12).ToArray());
                else if (tag is "thead" or "tbody" or "tfoot") Gather(children, nesting + 1);
            }
            Gather(content, 0); int columns = rows.Count > 0 ? rows.Max(r => r.Length) : 0;
            if (columns == 0) { Node(content, depth); return; }
            Break(); Rich.Append("[table=").Append(columns).Append(']');
            foreach (var row in rows)
            {
                for (int column = 0; column < columns; column++)
                {
                    Rich.Append("[cell border=#").Append(EnhancedUiTheme.Secondary.ToHtml()).Append(" padding=5,3,5,3]");
                    if (column < row.Length)
                    {
                        bool header = String(row[column], "tag") == "th"; if (header) Rich.Append("[b]");
                        if (row[column].TryGetProperty("content", out var children)) Node(children, depth + 1);
                        if (header) Rich.Append("[/b]");
                    }
                    Rich.Append("[/cell]");
                    if (!Truncated && column + 1 < columns && Plain.Length < maximum) Plain.Append('\t');
                }
                if (!Truncated && Plain.Length < maximum) Plain.Append('\n');
            }
            Rich.Append("[/table]");
        }
        private static void Extract(JsonElement value, StringBuilder text, int depth)
        {
            if (depth > 16 || text.Length > 256) return;
            if (value.ValueKind == JsonValueKind.String) text.Append(value.GetString());
            else if (value.ValueKind == JsonValueKind.Array) foreach (var child in value.EnumerateArray()) Extract(child, text, depth + 1);
            else if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty("content", out var content)) Extract(content, text, depth + 1);
        }
    }
    internal static bool TryFontSize(string value, int parent, out int pixels)
    {
        pixels = parent; if (string.IsNullOrWhiteSpace(value) || value.Length > 24) return false;
        value = value.Trim().ToLowerInvariant();
        if (value is "small" or "smaller") pixels = (int)Math.Round(parent * .8);
        else if (value is "large" or "larger") pixels = (int)Math.Round(parent * 1.25);
        else
        {
            double factor = 1;
            if (value.EndsWith("em")) { value = value[..^2]; factor = parent; }
            else if (value.EndsWith('%')) { value = value[..^1]; factor = parent / 100.0; }
            else if (value.EndsWith("px")) value = value[..^2];
            else if (value.EndsWith("pt")) { value = value[..^2]; factor = 4.0 / 3; }
            if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double size) || !double.IsFinite(size)) return false;
            pixels = (int)Math.Round(Math.Clamp(size * factor, 8, 96));
        }
        pixels = Math.Clamp(pixels, 8, 96); return true;
    }
    internal static bool TryColor(string value, out string html)
    {
        html = ""; if (string.IsNullOrWhiteSpace(value) || value.Length > 48) return false;
        value = value.Trim();
        if (value.StartsWith('#') && value.Length is 4 or 5 or 7 or 9 && value[1..].All(Uri.IsHexDigit))
        { html = "#" + Color.FromHtml(value).ToHtml(); return true; }
        string[] names = { "black", "white", "red", "green", "blue", "gray", "grey", "yellow", "orange", "purple", "brown", "pink", "teal", "navy", "maroon", "transparent" };
        if (names.Contains(value.ToLowerInvariant())) { html = "#" + Color.FromString(value, Colors.Transparent).ToHtml(); return true; }
        return false;
    }
}
