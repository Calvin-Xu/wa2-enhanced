// SPDX-License-Identifier: MIT
// An observation of the current VM frames, not a reconstruction of the path
// taken to them. In particular, global read bits are never route evidence.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public static class EnhancedRouteGuidePosition
{
    public sealed record SegmentRef(string RouteId, int SegmentIndex,
        string SourceSiteId, string TargetSiteId, int? SelectedIndex);

    public sealed record Snapshot(string Component, string Chapter, string Script,
        uint Cursor, string CurrentChoiceSiteId, string NearbyChoiceSiteId,
        SegmentRef[] Segments, bool InCalledScript, string ActiveScript)
    {
        public bool HasUnchartedAlternative { get; init; }
        // Several registered endings can share the same physical edge. That
        // does not make the ending known, but the current edge can still be
        // unique. Different answers that reconverge remain distinct here.
        public bool Ambiguous => Chapter is "CC" or "Coda" &&
            (InCalledScript || HasUnchartedAlternative || Segments.Length == 0 || Segments.Select(s =>
                (s.SourceSiteId, s.TargetSiteId ?? s.RouteId, s.SelectedIndex)).Distinct().Count() != 1);
        public bool MatchesScript(string component, string script) =>
            Component == component && Script == script;
    }

    public static Snapshot Capture(Wa2EngineMain engine, EnhancedRouteCatalog.Catalog catalog)
    {
        if (!GodotObject.IsInstanceValid(engine) || catalog == null ||
            engine.State != Wa2EngineMain.GameState.GAME || engine.Script == null ||
            engine.ScriptStack.Count == 0 || !ReferenceEquals(engine.ScriptStack.Peek(), engine.Script)) return null;

        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special" ? "special" : "base";
        // Stack enumerates the active callee first. Prefer its exact numbered
        // script (including IC sub-scripts); otherwise retain its nearest
        // recognized caller without presenting the caller as an active choice.
        var frame = engine.ScriptStack.FirstOrDefault(s => s != null &&
            catalog.Scripts.Any(item => item.Component == component && item.Script == s.ScriptName));
        if (frame == null) return null;
        bool called = !ReferenceEquals(frame, engine.Script);
        string script = frame.ScriptName;
        string chapter = catalog.IcScripts.Any(s => component == "base" && s.Script == script) ? "IC" :
            catalog.ExtraGroups.Any(g => g.Component == component && g.Scripts.Any(s => s.Script == script)) ? "EE" :
            catalog.Routes.FirstOrDefault(r => r.Component == component && r.NumberedScriptOrder.Contains(script))?.Chapter;
        if (chapter == null) return null;

        uint cursor = frame.ScriptPos;
        var sites = catalog.ChoiceSites.Where(s => s.Component == component && s.Script == script).ToArray();
        string activeChoice = !called && frame.Command?.Function == 209 && frame.Command.Wait == "choice" &&
            frame.Command.Result == null && cursor >= 8
            ? sites.FirstOrDefault(s => s.Offset == cursor - 8)?.Id : null;
        string nearbyChoice = sites.OrderBy(s => Math.Abs((long)s.Offset + 8 - cursor)).FirstOrDefault()?.Id;
        var candidates = new List<SegmentRef>();
        if (chapter is "CC" or "Coda")
        {
            foreach (var route in catalog.Routes.Where(r => r.Component == component && r.Chapter == chapter))
            foreach (var segment in route.Segments)
            {
                if (!segment.Scripts.Contains(script)) continue;
                var source = segment.SourceSiteId == null ? null : catalog.GetChoiceSite(segment.SourceSiteId);
                var target = segment.TargetSiteId == null ? null : catalog.GetChoiceSite(segment.TargetSiteId);
                // A consumed instruction cursor is eight bytes beyond its
                // function record. A still-open choice belongs to the node,
                // never to the branch that has not yet been selected.
                if (source?.Script == script && (cursor < (ulong)source.Offset + 8 || activeChoice == source.Id)) continue;
                if (target?.Script == script && (cursor > (ulong)target.Offset + 8 ||
                    cursor == (ulong)target.Offset + 8 && activeChoice != target.Id)) continue;
                candidates.Add(new(route.Id, segment.Index, segment.SourceSiteId, segment.TargetSiteId, segment.SelectedIndex));
            }
        }
        return new(component, chapter, script, cursor, activeChoice, nearbyChoice,
            candidates.ToArray(), called, engine.Script.ScriptName) {
            // A missing alternative may reconverge into this very script. The
            // one represented edge is not evidence that its answer was chosen.
            HasUnchartedAlternative = candidates.Any(s => catalog.UncoveredChoiceItems.Any(u => u.SiteId == s.SourceSiteId))
        };
    }
}
