// SPDX-License-Identifier: MIT
// Enhanced companion presentation only; never changes the original label/parser.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;

public sealed class EnhancedCompanionFont : IDisposable
{
    // The supplied Pro M face is the close body-font match. ProN has different
    // historical kanji forms, so it is not silently substituted for Pro here.
    // Font programs remain private user data, outside the app and repository.
    public const string DefaultJapaneseFamily = "FOT-Seurat Pro M";
    public const string DefaultJapaneseFontSha256 = "3315d9424f3da3f942f6b752aa3b0882af5aacccd7c5e598ea60f4d8617839a4";
    public static string DefaultFontPath => Path.Combine(EnhancedPaths.DataRoot, "fonts", "FOT-SeuratPro-M.otf");
    public static string[] DefaultFontFamilies(bool isJapanese) => isJapanese
        ? new[] { DefaultJapaneseFamily, "FOT-スーラ Pro M", "FOT-Seurat Pro", "FOT-スーラ Pro", "Hiragino Sans", "Yu Gothic", "Noto Sans CJK JP", "Helvetica", "sans-serif" }
        : new[] { DefaultJapaneseFamily, "FOT-スーラ Pro M", "FOT-Seurat Pro", "FOT-スーラ Pro", "Helvetica", "Arial", "Hiragino Sans", "sans-serif" };

    // A file avoids SystemFont's best-effort face/style matching. The canonical
    // private copy can be staged independently; the user's installed original
    // remains a read-only fallback. Callers own the returned Font resource.
    public static Font CreateDefaultFont(bool isJapanese = true)
    {
        string installed = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
            "Library", "Fonts", "FOT-SeuratPro-M.otf");
        foreach (string path in new[] { DefaultFontPath, installed })
        {
            FontFile font = LoadFontFile(path);
            if (font == null) continue;
            string family = font.GetFontName();
            if ((family is "FOT-Seurat Pro" or "FOT-スーラ Pro" or "FOT-Seurat Pro M" or
                "FOT-スーラ Pro M" or "SeuratPro-M") &&
                Convert.ToHexString(SHA256.HashData(font.Data)).Equals(DefaultJapaneseFontSha256, StringComparison.OrdinalIgnoreCase))
            {
                // Godot derives weight metadata from the style name, so this
                // exact M face reports 400 despite its OS/2 weight class 500.
                // This setter updates metadata; it does not embolden outlines.
                font.FontWeight = 500;
                return font;
            }
            font.Dispose();
        }
        return new SystemFont { FontNames = DefaultFontFamilies(isJapanese), FontWeight = 500 };
    }

    private static FontFile LoadFontFile(string path)
    {
        try
        {
            var file = new FileInfo(path);
            string extension = file.Extension.ToLowerInvariant();
            if (!file.Exists || file.Length is <= 0 or > (32 << 20) ||
                extension is not (".ttf" or ".otf" or ".ttc")) return null;
            var font = new FontFile();
            if (font.LoadDynamicFont(path) == Error.Ok) return font;
            font.Dispose();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { GD.PushWarning("指定されたフォントを読み込めないため、標準フォントを使用します。"); }
        return null;
    }

    private Font owned;
    private readonly List<Font> retired = new();
    private string configured;
    private bool japanese;

    public Font Get(string value, bool isJapanese)
    {
        value = (value ?? "").Trim();
        if (owned != null && configured == value && japanese == isJapanese) return owned;
        Font next = null;
        if (Path.IsPathFullyQualified(value)) next = LoadFontFile(value);
        if (next == null && (value.Length == 0 || Path.IsPathFullyQualified(value)))
            next = CreateDefaultFont(isJapanese);
        if (next == null)
        {
            string[] fallback = DefaultFontFamilies(isJapanese);
            var names = new List<string>();
            if (value.Length > 0 && !Path.IsPathFullyQualified(value)) names.Add(value);
            names.AddRange(fallback);
            next = new SystemFont { FontNames = names.ToArray() };
        }
        // Existing controls hold a RefCounted reference until their override is
        // replaced. Do not dispose that resource while it may still be in use.
        if (owned != null) retired.Add(owned);
        owned = next; configured = value; japanese = isJapanese;
        return owned;
    }

    public void Apply(RichTextLabel label, string familyOrPath, int size, bool isJapanese)
    {
        Font font = Get(familyOrPath, isJapanese);
        foreach (string role in new[] { "normal_font", "bold_font", "italics_font", "bold_italics_font", "mono_font" })
            label.AddThemeFontOverride(role, font);
        foreach (string role in new[] { "normal_font_size", "bold_font_size", "italics_font_size", "bold_italics_font_size", "mono_font_size" })
            label.AddThemeFontSizeOverride(role, Math.Clamp(size, 12, 72));
    }

    public void Dispose()
    {
        owned?.Dispose(); owned = null;
        foreach (var font in retired) font.Dispose();
        retired.Clear();
    }
}

public static class EnhancedCompanionText
{
    // Plain companion typography: preserve semantic Japanese and explicit
    // breaks, omit presentation wrappers and show ruby readings in parentheses.
    // Stop at the same completed/active segment boundary as the source label.
    public static string Japanese(string value, int segment = -1)
    {
        value ??= "";
        var result = new StringBuilder(value.Length);
        var tags = new Stack<char>();
        int currentSegment = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                if (next == 'k')
                {
                    if (segment >= 0 && currentSegment >= segment) break;
                    currentSegment++; result.Append('\n');
                }
                else if (next == 'n') result.Append('\n');
                else if ("<>\\^|~".Contains(next)) result.Append(next);
                // Other source escapes are presentation controls, not text.
                continue;
            }
            if (c == '<' && i + 1 < value.Length)
            {
                char tag = char.ToUpperInvariant(value[i + 1]);
                if ("ABCDFKRSW".Contains(tag) && tags.Count < 16)
                {
                    tags.Push(tag); i++;
                    if (tag is 'F' or 'S' or 'W')
                    {
                        while (i + 1 < value.Length && char.IsAsciiDigit(value[i + 1])) i++;
                        if (i + 1 < value.Length && value[i + 1] == ':') i++;
                    }
                    continue;
                }
            }
            if (c == '>' && tags.Count > 0) { tags.Pop(); continue; }
            if (c == '|' && tags.Count > 0 && tags.Peek() == 'R')
            {
                int end = value.IndexOf('>', i + 1);
                if (end >= 0)
                {
                    result.Append('（').Append(value, i + 1, end - i - 1).Append('）');
                    i = end - 1; continue;
                }
            }
            if (c is '\r' or '\0' or '^' or '`' or '~') continue;
            result.Append(c);
        }
        return result.ToString();
    }
}
