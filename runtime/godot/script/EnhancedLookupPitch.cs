// SPDX-License-Identifier: MIT
// One-line Japanese pitch contour. Kana and its high/low edge share one row.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class EnhancedLookupPitch : Control
{
    public string Reading = "";
    public int Downstep;
    public Font DisplayFont;
    public int FontSize = 20;
    private string[] mora = Array.Empty<string>();
    public override void _Ready()
    {
        mora = Morae(Reading); UpdateSize();
        string kind = Downstep == 0 ? "平板" : Downstep == 1 ? "頭高" : Downstep == mora.Length ? "尾高" : "中高";
        TooltipText = Reading + "  [" + Downstep + "]  " + kind;
        MouseFilter = MouseFilterEnum.Pass;
        EnhancedUiTheme.Changed += Refresh;
    }
    private void Refresh() => QueueRedraw();
    public void ApplyFont(Font font, int size)
    { DisplayFont = font; FontSize = Math.Clamp(size, 8, 72); UpdateSize(); QueueRedraw(); }
    private float Padding => Math.Max(1, FontSize * .12f);
    private float CellWidth(string value) => DisplayFont.GetStringSize(value, HorizontalAlignment.Left, -1, FontSize).X + Math.Max(1, FontSize * .08f);
    private void UpdateSize()
    {
        if (DisplayFont == null) return;
        mora = Morae(Reading);
        float width = mora.Sum(CellWidth) + Padding * 2;
        CustomMinimumSize = new Vector2(Math.Min(560, width), (float)DisplayFont.GetHeight(FontSize) + Padding * 2);
    }
    public override void _ExitTree() => EnhancedUiTheme.Changed -= Refresh;
    public static string[] Morae(string reading)
    {
        var result = new List<string>();
        const string contracted = "ゃゅょぁぃぅぇぉゎャュョァィゥェォヮ";
        foreach (var rune in (reading ?? "").EnumerateRunes())
        {
            string text = rune.ToString();
            if (result.Count > 0 && (contracted.Contains(text, StringComparison.Ordinal) || rune.Value is 0x3099 or 0x309a)) result[^1] += text;
            else result.Add(text);
        }
        return result.ToArray();
    }
    public static bool High(int moraIndex, int downstep)
        => downstep == 1 ? moraIndex == 0 : moraIndex > 0 && (downstep == 0 || moraIndex < downstep);
    public override void _Draw()
    {
        if (DisplayFont == null || mora.Length == 0 || mora.Length > 40 || Downstep < 0 || Downstep > mora.Length) return;
        float padding = Padding, baseline = padding + (float)DisplayFont.GetAscent(FontSize);
        float naturalWidth = mora.Sum(CellWidth) + padding * 2;
        // A clipped contour would misrepresent the final drop. Long labels
        // keep an ellipsized reading and the full reading/accent in the tooltip.
        if (naturalWidth > Size.X + .5f)
        {
            string visible = "";
            foreach (string cell in mora)
            {
                string next = visible + cell;
                if (DisplayFont.GetStringSize(next + "…", HorizontalAlignment.Left, -1, FontSize).X > Size.X - padding * 2) break;
                visible = next;
            }
            DrawString(DisplayFont, new Vector2(padding, baseline), visible + "…", HorizontalAlignment.Left, -1, FontSize, EnhancedUiTheme.Secondary);
            return;
        }
        Color color = EnhancedUiTheme.Accent;
        float high = padding * .5f, low = Size.Y - padding * .5f;
        float lineWidth = Math.Max(1, FontSize / 16f), x = padding;
        for (int n = 0; n < mora.Length; n++)
        {
            float width = CellWidth(mora[n]);
            DrawString(DisplayFont, new Vector2(x, baseline), mora[n], HorizontalAlignment.Left, -1, FontSize, EnhancedUiTheme.Text);
            float y = High(n, Downstep) ? high : low;
            DrawLine(new Vector2(x, y), new Vector2(x + width, y), color, lineWidth, true);
            bool nextHigh = n + 1 < mora.Length ? High(n + 1, Downstep) : Downstep == 0;
            if (High(n, Downstep) != nextHigh)
                DrawLine(new Vector2(x + width, high), new Vector2(x + width, low), color, lineWidth, true);
            x += width;
        }
    }
}
