// SPDX-License-Identifier: MIT
// Enhanced route graph presentation. Catalog identities remain authoritative;
// this control never executes scripts, selects answers, or touches saves.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public partial class EnhancedRouteChartCanvas : Control
{
    public sealed class Branch
    {
        public string Key, Source, Text;
        public int? Answer;
        public readonly List<Reference> References = new();
        public readonly List<string> Destinations = new();
    }
    public sealed record Reference(EnhancedRouteCatalog.Route Route,
        EnhancedRouteCatalog.Segment Segment, string Destination);
    private sealed record GraphNode(string Id, string Script, int Ordinal,
        string Kind, float X, float Y, float Width, float Height);
    private sealed record Stroke(Branch Branch, string Destination, Vector2[] Points, bool Active);
    private readonly Dictionary<string, GraphNode> nodes = new();
    private readonly List<Branch> branches = new();
    private readonly List<Stroke> strokes = new();
    private readonly Dictionary<string, Button> nodeButtons = new(), branchButtons = new();
    private static readonly HashSet<string> labelWarnings = new();
    private Control content, lines;
    private EnhancedRouteCatalog.Catalog catalog;
    private EnhancedRouteReadCoverage.Index.Snapshot history;
    private string chapter, selectedRoute;
    private float zoom = 1;
    private Stroke hovered;
    private Vector2? currentFocus;
    public Vector2? CurrentFocusPoint => currentFocus * zoom;
    public Vector2 ChartSize { get; private set; } = new(1400, 2980);
    public event Action<string> ChoiceActivated;
    public event Action<string> EndingActivated;
    public event Action<Branch, string> BranchActivated;
    public IReadOnlyList<Branch> Branches => branches;

    public override void _Ready() => MouseExited += ClearHoverOnce;

    public static string RouteName(string id) => id switch {
        "cc-ending-2025" => "ノーマル", "cc-ending-2033" => "雪菜",
        "cc-ending-2322" => "小春", "cc-ending-2412" => "千晶 トゥルー",
        "cc-ending-2413" => "千晶 ノーマル", "cc-ending-2517" => "麻理",
        "coda-ending-3024" => "ノーマル", "coda-ending-3111" => "かずさ トゥルー",
        "coda-ending-3211" => "雪菜 トゥルー", "coda-ending-3909" => "かずさ ノーマル",
        _ => id
    };
    public int ChoiceOrdinal(string id) => nodes.TryGetValue(id, out var n) ? n.Ordinal : 1;

    public void ShowChapter(EnhancedRouteCatalog.Catalog source, string value, string highlight,
        EnhancedRouteReadCoverage.Index.Snapshot readHistory = null,
        EnhancedRouteGuidePosition.Snapshot location = null)
    {
        catalog = source ?? throw new ArgumentNullException(nameof(source));
        history = readHistory;
        chapter = value; selectedRoute = highlight; hovered = null;
        if (content != null) { RemoveChild(content); content.QueueFree(); }
        content = new Control { Name = "RouteGraphContent", MouseFilter = MouseFilterEnum.Ignore };
        AddChild(content);
        lines = new Control { Name = "RouteConnections", MouseFilter = MouseFilterEnum.Ignore };
        content.AddChild(lines); lines.Draw += DrawConnections;
        MouseFilter = MouseFilterEnum.Stop;
        BuildLayout();
        content.Size = lines.Size = ChartSize;
        foreach (var branch in branches) BuildBranch(branch);
        foreach (var node in nodes.Values) BuildNode(node);
        MarkCurrentPosition(location);
        SetZoom(zoom);
        lines.QueueRedraw();
    }

    private void ClearHoverOnce() { if (hovered != null) { hovered = null; lines?.QueueRedraw(); } }
    public void SetZoom(float value)
    {
        zoom = Math.Clamp(value, .1f, 1.5f);
        CustomMinimumSize = ChartSize * zoom; Size = CustomMinimumSize;
        if (content != null) content.Scale = Vector2.One * zoom;
        lines?.QueueRedraw();
    }
    private void BuildLayout()
    {
        nodes.Clear(); branches.Clear(); strokes.Clear(); nodeButtons.Clear(); branchButtons.Clear(); currentFocus = null;
        var routes = catalog.Routes.Where(r => r.Chapter == chapter).ToArray();
        var ids = routes.SelectMany(r => r.Choices).Select(c => c.SiteId).Distinct()
            .OrderBy(k => int.Parse(k.Split(':')[0])).ThenBy(k => uint.Parse(k.Split(':')[1])).ToArray();
        bool cc = chapter == "CC";
        string sideScript = cc ? "2503" : "3904";
        var ordinals = new Dictionary<string, int>();
        nodes["start"] = new("start", "", 0, "root", 700, 25, 260, 52);
        int row = 0;
        foreach (string id in ids)
        {
            var site = catalog.GetChoiceSite(id);
            if (site.Script == sideScript) continue;
            ordinals.TryGetValue(site.Script, out int ordinal); ordinals[site.Script] = ++ordinal;
            nodes[id] = new(id, site.Script, ordinal, "choice", 700, 155 + row++ * 150, 200, 44);
        }
        if (cc)
        {
            if (nodes.TryGetValue("2024:12612", out var last)) nodes[last.Id] = last with { X = 930, Y = 2540 };
            nodes["2503:14536"] = new("2503:14536", "2503", 1, "choice", 1220, 2320, 200, 44);
            string[] ends = { "cc-ending-2412", "cc-ending-2413", "cc-ending-2322", "cc-ending-2025", "cc-ending-2033", "cc-ending-2517" };
            for (int i = 0; i < ends.Length; i++) nodes[ends[i]] = new(ends[i], "", 0, "ending", 125 + i * 230, 2840, 200, 82);
            ChartSize = new(1400, 2980);
        }
        else
        {
            nodes["3904:53036"] = new("3904:53036", "3904", 1, "choice", 1190, 2200, 200, 44);
            string[] ends = { "coda-ending-3024", "coda-ending-3211", "coda-ending-3111", "coda-ending-3909" };
            for (int i = 0; i < ends.Length; i++) nodes[ends[i]] = new(ends[i], "", 0, "ending", 200 + i * 335, 2500, 200, 82);
            ChartSize = new(1400, 2650);
        }
        var grouped = new Dictionary<string, Branch>();
        foreach (var route in routes)
        foreach (var segment in route.Segments)
        {
            string from = segment.SourceSiteId ?? "start", to = segment.TargetSiteId ?? route.Id;
            string key = from + "/" + segment.SelectedIndex;
            if (!grouped.TryGetValue(key, out var branch))
            {
                branch = new Branch { Key = key, Source = from, Answer = segment.SelectedIndex,
                    Text = from == "start" ? string.Join(" · ", segment.Scripts) :
                        Clean(ReadLabel(catalog, from, segment.SelectedIndex.Value)) };
                grouped.Add(key, branch);
            }
            branch.References.Add(new(route, segment, to));
            if (!branch.Destinations.Contains(to)) branch.Destinations.Add(to);
        }
        foreach (var node in nodes.Values.Where(n => n.Kind == "choice"))
        foreach (var item in catalog.GetChoiceSite(node.Id).Items)
        {
            string key = node.Id + "/" + item.Index;
            if (!grouped.ContainsKey(key)) grouped.Add(key, new Branch { Key = key, Source = node.Id,
                Answer = item.Index, Text = Clean(ReadLabel(catalog, node.Id, item.Index)) });
        }
        branches.AddRange(grouped.Values);
    }

    private (float X, float Y, int Side, float Max) LabelGeometry(Branch branch)
    {
        var node = nodes[branch.Source];
        if (branch.Source == "start") return (700, 116, 0, 440);
        int option = branch.Answer.Value, count = catalog.GetChoiceSite(branch.Source).Items.Length;
        int side = option == 0 ? -1 : 1;
        float x = node.X + side * 252, y = node.Y + 82, max = 455;
        if (count == 3) { side = option - 1; x = node.X + side * 420; max = 380; y = node.Y + 85; }
        switch (node.Id)
        {
            case "2019:193284": side = new[] { -1, 1, 0 }[option]; x = new[] { 260, 1170, 700 }[option]; max = new[] { 370, 350, 360 }[option]; y = node.Y + 83; break;
            case "2019:198036": x = option == 0 ? 480 : 850; max = 340; y = node.Y + 108; break;
            case "2024:12612": x = option == 0 ? 710 : 1030; max = 300; y = node.Y + 92; break;
            case "2503:14536": x = option == 0 ? 1100 : 1220; max = 300; y = node.Y + (option == 0 ? 85 : 155); break;
            case "3016:104100": x = option == 0 ? 460 : 850; max = 400; y = node.Y + 96; break;
            // Keep both answers on one row. The uncharted answer leaves to
            // the left, rather than crossing the other answer's stem.
            case "3904:53036": side = option == 0 ? 0 : -1; x = option == 0 ? 1190 : 925; max = 330; y = node.Y + 90; break;
        }
        return (x, y, side, max);
    }
    private void BuildBranch(Branch branch)
    {
        var g = LabelGeometry(branch);
        bool active = selectedRoute == null || branch.References.Any(r => r.Route.Id == selectedRoute);
        foreach (string destination in branch.Destinations)
            strokes.Add(new(branch, destination, Path(branch, destination, g), selectedRoute == null ||
                branch.References.Any(r => r.Destination == destination && r.Route.Id == selectedRoute)));
        if (branch.Destinations.Count == 0)
        {
            var from = nodes[branch.Source];
            var points = new List<Vector2> { new(from.X, from.Y + from.Height) };
            Cubic(points, new(from.X, from.Y + from.Height + 22), new(g.X, g.Y - 32), new(g.X, g.Y));
            strokes.Add(new(branch, null, points.ToArray(), false));
        }
        string text = branch.Text;
        const int fontSize = 21;
        Font font = GetThemeDefaultFont();
        string wrapped = Wrap(text, font, fontSize, g.Max - 26);
        float width = Math.Min(g.Max, wrapped.Split('\n').Max(s => font.GetStringSize(s, HorizontalAlignment.Left, -1, fontSize).X) + 26);
        float height = Math.Max(38, wrapped.Split('\n').Length * font.GetHeight(fontSize) + 10);
        var button = MakeButton(wrapped, new(g.X - width / 2, g.Y - height / 2, width, height), fontSize);
        button.Name = "Answer_" + branch.Key.Replace(':', '_').Replace('/', '_');
        button.AccessibilityName = branch.Text + " 経路";
        var readState = BranchState(branch, null);
        button.TooltipText = readState switch {
            EnhancedRouteReadCoverage.State.Read => "既読",
            EnhancedRouteReadCoverage.State.Unread => "未読",
            EnhancedRouteReadCoverage.State.Partial => "未読の文章があります",
            _ => "既読状況を確認できません"
        };
        button.Modulate = new Color(1, 1, 1, active ? 1 : .25f);
        if (readState == EnhancedRouteReadCoverage.State.Read)
            button.AddThemeStyleboxOverride("normal", EnhancedRouteChartOverlay.Box("204a51", "8be1d8", 18));
        else if (readState is EnhancedRouteReadCoverage.State.Unread or EnhancedRouteReadCoverage.State.Partial)
        {
            button.AddThemeStyleboxOverride("normal", EnhancedRouteChartOverlay.Box("132d38", "78939c", 18));
            button.AddThemeColorOverride("font_color", new Color("8fa7ae"));
        }
        if (branch.Destinations.Count == 0) button.AddThemeColorOverride("font_color", new Color("b4a995"));
        button.Pressed += () => BranchActivated?.Invoke(branch, null);
        content.AddChild(button); branchButtons[branch.Key] = button;
    }
    private void BuildNode(GraphNode node)
    {
        bool active = selectedRoute == null || node.Id == "start" || node.Id == selectedRoute ||
            catalog.GetRoute(selectedRoute).Choices.Any(c => c.SiteId == node.Id);
        string text = node.Kind == "root" ? (chapter == "CC" ? "Closing Chapter" : "Coda") :
            node.Kind == "ending" ? RouteName(node.Id) + "\n" + catalog.GetRoute(node.Id).EndingScript + (node.Id == "cc-ending-2033" ? " → Coda" : " END") :
            node.Script + "   選択肢 " + node.Ordinal;
        var button = MakeButton(text, new(node.X - node.Width / 2, node.Y, node.Width, node.Height), node.Kind == "root" ? 23 : 18);
        button.Name = "RouteNode_" + node.Id.Replace(':', '_'); button.AccessibilityName = text.Replace('\n', ' ');
        button.Modulate = new Color(1, 1, 1, active ? 1 : .25f);
        button.AddThemeStyleboxOverride("normal", EnhancedRouteChartOverlay.Box(
            selectedRoute != null && active ? "245b5b" : "163c49", selectedRoute != null && active ? "aff2e7" : "72aeb9", 12));
        button.Pressed += () => {
            if (node.Kind == "root") BranchActivated?.Invoke(branches.First(b => b.Source == "start"), null);
            else if (node.Kind == "ending") EndingActivated?.Invoke(node.Id);
            else ChoiceActivated?.Invoke(node.Id);
        };
        content.AddChild(button); nodeButtons[node.Id] = button;
    }
    private void MarkCurrentPosition(EnhancedRouteGuidePosition.Snapshot location)
    {
        if (location == null || location.Component != "base" || location.Chapter != chapter) return;
        Button target = null;
        string text = "現在 · " + location.Script;
        if (location.CurrentChoiceSiteId != null && nodeButtons.TryGetValue(location.CurrentChoiceSiteId, out target))
            text = "現在";
        else if (!location.Ambiguous && location.Segments.Length > 0)
        {
            var segment = location.Segments[0];
            string key = (segment.SourceSiteId ?? "start") + "/" + segment.SelectedIndex;
            branchButtons.TryGetValue(key, out target);
        }
        // The live numbered script remains visible in the overlay header even
        // when several histories share it. Never pick one branch from read bits.
        if (target == null)
        {
            if (location.NearbyChoiceSiteId != null && nodes.TryGetValue(location.NearbyChoiceSiteId, out var nearby))
                currentFocus = new Vector2(nearby.X, nearby.Y + nearby.Height / 2);
            else
            {
                var anchors = location.Segments.Select(s => s.TargetSiteId ?? s.SourceSiteId)
                    .Where(id => id != null && nodes.ContainsKey(id)).Distinct().Select(id => nodes[id]).ToArray();
                if (anchors.Length > 0)
                    currentFocus = new Vector2(anchors.Average(n => n.X), anchors.Average(n => n.Y));
            }
            return;
        }
        currentFocus = target.Position + target.Size / 2;
        var ring = new Panel { Name = "RouteCurrentMarker", Position = target.Position - Vector2.One * 4,
            Size = target.Size + Vector2.One * 8, MouseFilter = MouseFilterEnum.Ignore };
        var style = EnhancedRouteChartOverlay.Box("00000000", "f3d49c", 18);
        style.BorderWidthLeft = style.BorderWidthTop = style.BorderWidthRight = style.BorderWidthBottom = 2;
        ring.AddThemeStyleboxOverride("panel", style); content.AddChild(ring);
        float badgeWidth = GetThemeDefaultFont().GetStringSize(text, HorizontalAlignment.Left, -1, 16).X;
        float badgeX = target.GetRect().End.X + 12;
        if (badgeX + badgeWidth > ChartSize.X - 8) badgeX = target.Position.X - badgeWidth - 12;
        var badge = new Label { Name = "RouteCurrentCaption", Text = text,
            Position = new Vector2(badgeX, target.Position.Y + (target.Size.Y - GetThemeDefaultFont().GetHeight(16)) / 2),
            MouseFilter = MouseFilterEnum.Ignore };
        badge.AddThemeFontSizeOverride("font_size", 16);
        badge.AddThemeColorOverride("font_color", new Color("f3d49c"));
        badge.AddThemeColorOverride("font_outline_color", new Color("102d39"));
        badge.AddThemeConstantOverride("outline_size", 6);
        content.AddChild(badge);
    }
    private static Button MakeButton(string text, Rect2 rect, int fontSize)
    {
        var button = new Button { Text = text, Position = rect.Position, Size = rect.Size,
            MouseFilter = MouseFilterEnum.Stop, FocusMode = FocusModeEnum.All };
        button.AddThemeFontSizeOverride("font_size", fontSize);
        return button;
    }
    public static string Clean(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        int n = 0;
        while (n < value.Length && (char.IsDigit(value[n]) || value[n] is '．' or '.' or '、')) n++;
        return value[n..].TrimStart();
    }
    public static string ReadLabel(EnhancedRouteCatalog.Catalog source, string site, int item)
    {
        try { return source.GetChoiceLabel(site, item); }
        catch (Exception error)
        {
            if (labelWarnings.Count < 128 && labelWarnings.Add(site))
                GD.PushWarning("Route guide text unavailable: " + site + " " + error.GetType().Name);
            // A source identity is a fallback, never invented original prose.
            return "[" + site + "] 回答 " + (item + 1);
        }
    }
    private static string Wrap(string text, Font font, int size, float width)
    {
        var result = new StringBuilder(); string line = "";
        foreach (char c in text)
        {
            if (c == '\n') { result.Append(line).Append('\n'); line = ""; continue; }
            if (line.Length > 0 && font.GetStringSize(line + c, HorizontalAlignment.Left, -1, size).X > width)
            { result.Append(line).Append('\n'); line = ""; }
            line += c;
        }
        return result.Append(line).ToString();
    }
    private Vector2[] Path(Branch branch, string destination, (float X, float Y, int Side, float Max) g)
    {
        var a = nodes[branch.Source]; var b = nodes[destination];
        var points = new List<Vector2> { new(a.X, a.Y + a.Height) };
        if (branch.Source == "start") { points.Add(new(b.X, b.Y)); return points.ToArray(); }
        Cubic(points, new(a.X, a.Y + a.Height + 38), new(g.X, g.Y - 36), new(g.X, g.Y));
        if (b.Kind == "ending" || Math.Abs(b.X - a.X) > 50)
            Cubic(points, new(g.X, g.Y + 65), new(b.X, b.Y - 70), new(b.X, b.Y));
        else if (b.Y - a.Y > 175)
        {
            float lane = g.Side < 0 ? 35 + a.Y % 3 * 15 : 1365 - a.Y % 3 * 15;
            Cubic(points, new(lane, g.Y), new(lane, g.Y + 32), new(lane, g.Y + 65));
            points.Add(new(lane, b.Y - 65));
            Cubic(points, new(lane, b.Y - 28), new(b.X, b.Y - 14), new(b.X, b.Y));
        }
        else Cubic(points, new(g.X, g.Y + 32), new(b.X, b.Y - 22), new(b.X, b.Y));
        return points.ToArray();
    }
    private static void Cubic(List<Vector2> points, Vector2 c1, Vector2 c2, Vector2 end)
    {
        Vector2 start = points[^1];
        for (int i = 1; i <= 20; i++)
        { float t = i / 20f, q = 1 - t; points.Add(q * q * q * start + 3 * q * q * t * c1 + 3 * q * t * t * c2 + t * t * t * end); }
    }
    private void DrawConnections()
    {
        foreach (var stroke in strokes)
        {
            bool hot = ReferenceEquals(stroke, hovered);
            var state = BranchState(stroke.Branch, stroke.Destination);
            Color color = new(stroke.Destination == null ? "b6a18a" : hot ? "e0ffff" :
                state is EnhancedRouteReadCoverage.State.Unread or EnhancedRouteReadCoverage.State.Partial ? "78939c" :
                state == EnhancedRouteReadCoverage.State.Read ? "8be1d8" : "8c8d86");
            if (selectedRoute != null && !stroke.Active) color.A = .2f;
            float width = hot ? 4 : selectedRoute != null && stroke.Active ? 3.5f : 2;
            if (stroke.Destination == null)
                DrawDashes(stroke.Points, color, width);
            else lines.DrawPolyline(stroke.Points, color, width, true);
        }
    }
    private void DrawDashes(Vector2[] points, Color color, float width)
    {
        // Accumulate real path length, not tessellation indices: cubic samples
        // are unevenly spaced. Keep a regular 7px dash / 5px gap at every zoom.
        float dash = 7 / zoom, gap = 5 / zoom, remaining = dash;
        bool ink = true;
        for (int i = 1; i < points.Length; i++)
        {
            Vector2 start = points[i - 1], delta = points[i] - start;
            float length = delta.Length();
            if (length < .001f) continue;
            Vector2 direction = delta / length;
            float offset = 0;
            while (offset < length)
            {
                float step = Math.Min(remaining, length - offset);
                if (ink) lines.DrawLine(start + direction * offset, start + direction * (offset + step), color, Math.Max(width, 1.4f / zoom), true);
                offset += step; remaining -= step;
                if (remaining <= .001f) { ink = !ink; remaining = ink ? dash : gap; }
            }
        }
    }
    private EnhancedRouteReadCoverage.State BranchState(Branch branch, string destination)
    {
        if (history == null) return EnhancedRouteReadCoverage.State.Unknown;
        var refs = branch.References.Where(r => destination == null || r.Destination == destination);
        if (selectedRoute != null && refs.Any(r => r.Route.Id == selectedRoute)) refs = refs.Where(r => r.Route.Id == selectedRoute);
        var states = refs.Select(r => history.Segment(r.Route.Id, r.Segment.Index).State).ToArray();
        if (states.Length == 0) return EnhancedRouteReadCoverage.State.Unknown;
        if (states.Any(s => s is EnhancedRouteReadCoverage.State.Unread or EnhancedRouteReadCoverage.State.Partial))
            return states.All(s => s == EnhancedRouteReadCoverage.State.Unread) ? EnhancedRouteReadCoverage.State.Unread : EnhancedRouteReadCoverage.State.Partial;
        return states.All(s => s == EnhancedRouteReadCoverage.State.Read) ? EnhancedRouteReadCoverage.State.Read : EnhancedRouteReadCoverage.State.Unknown;
    }
    public override void _GuiInput(InputEvent input)
    {
        if (input is not InputEventMouse mouse) return;
        Vector2 point = mouse.Position / zoom;
        Stroke nearest = null; float distance = 11 / zoom;
        // At shared portions prefer the highlighted route; after divergence
        // retain the actual clicked destination instead of a default route.
        foreach (var stroke in strokes.OrderBy(s => s.Active ? 0 : 1))
        for (int i = 1; i < stroke.Points.Length; i++)
        {
            Vector2 a = stroke.Points[i - 1], delta = stroke.Points[i] - a;
            float t = delta.LengthSquared() == 0 ? 0 : Math.Clamp((point - a).Dot(delta) / delta.LengthSquared(), 0, 1);
            float d = point.DistanceTo(a + delta * t);
            if (d < distance) { distance = d; nearest = stroke; }
        }
        if (!ReferenceEquals(nearest, hovered)) { hovered = nearest; lines.QueueRedraw(); }
        if (input is InputEventMouseButton button && button.ButtonIndex == MouseButton.Left && button.Pressed && nearest != null)
        { AcceptEvent(); BranchActivated?.Invoke(nearest.Branch, nearest.Destination); }
    }
}
