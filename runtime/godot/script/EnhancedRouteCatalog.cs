// SPDX-License-Identifier: MIT
// Route identities and requests only. This class never changes game or profile state.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

public static class EnhancedRouteCatalog
{
    public const string ResourcePath = "res://data/route_chart.json";
    public const string Schema = "wa2.enhanced-route-catalog.v1";

    // The coordinator can read a second installed component without replacing
    // the live engine's archive index. Every returned source is authenticated.
    public static Func<string, string, byte[]> ResourceReader { get; set; }

    public static Catalog Load()
    {
        byte[] bytes = Godot.FileAccess.GetFileAsBytes(ResourcePath);
        if (bytes == null || bytes.Length == 0 || bytes.Length > 500_000)
            throw new InvalidDataException("Route catalog size");
        var result = JsonSerializer.Deserialize<Catalog>(bytes) ?? throw new InvalidDataException("Route catalog");
        result.Validate();
        return result;
    }

    public sealed class SourceRef
    {
        public string Id { get; set; } = "";
        public string Sha256 { get; set; } = "";
    }
    public sealed class ScriptRef
    {
        public string Script { get; set; } = "";
        public string Component { get; set; } = "";
        public string BinaryHash { get; set; } = "";
        public string TextHash { get; set; } = "";
        public uint LabelZeroOffset { get; set; }
    }
    public sealed class ChoiceExpression
    {
        public string Op { get; set; } = "";
        public int? Index { get; set; }
        public int? Value { get; set; }
        public ChoiceExpression Left { get; set; }
        public ChoiceExpression Right { get; set; }
    }
    public sealed class ChoiceItem
    {
        public int Index { get; set; }
        public int TextId { get; set; }
        public uint TextOperandOffset { get; set; }
        public int FlagIndex { get; set; }
        public int? RequiredFlagValue { get; set; }
        public ChoiceExpression RequiredFlagExpression { get; set; }
        public int Style { get; set; }
    }
    public sealed class ChoiceSite
    {
        public string Id { get; set; } = "";
        public string Component { get; set; } = "";
        public string Script { get; set; } = "";
        public uint Offset { get; set; }
        public int ChoiceSlot { get; set; }
        public string BinaryHash { get; set; } = "";
        public string TextHash { get; set; } = "";
        public ChoiceItem[] Items { get; set; } = Array.Empty<ChoiceItem>();
    }
    public sealed class ChoicePick
    {
        public string SiteId { get; set; } = "";
        public string Script { get; set; } = "";
        public uint Offset { get; set; }
        public int SelectedIndex { get; set; }
    }
    public sealed class Segment
    {
        public int Index { get; set; }
        public string SourceSiteId { get; set; }
        public string TargetSiteId { get; set; }
        public int? SelectedIndex { get; set; }
        public int ChoicePrefixLength { get; set; }
        public string[] Scripts { get; set; } = Array.Empty<string>();
    }
    public sealed class Route
    {
        public string Id { get; set; } = "";
        public string Chapter { get; set; } = "";
        public string Component { get; set; } = "";
        public string EntryScript { get; set; } = "";
        public string EndingScript { get; set; } = "";
        public string[] NumberedScriptOrder { get; set; } = Array.Empty<string>();
        public ChoicePick[] Choices { get; set; } = Array.Empty<ChoicePick>();
        public Segment[] Segments { get; set; } = Array.Empty<Segment>();
        public string HistoryKey { get; set; } = "";
        public Dictionary<int, int> HistoryRequirements { get; set; } = new();
        // Evidence only. Never copied into a jump's initial system bank.
        public Dictionary<int, int> HistoricalSystemFlags { get; set; } = new();
        [JsonIgnore] public string Name => Id switch {
            "cc-ending-2025" => "Normal", "cc-ending-2033" => "Setsuna",
            "cc-ending-2322" => "Koharu", "cc-ending-2412" => "Chiaki True",
            "cc-ending-2413" => "Chiaki Normal", "cc-ending-2517" => "Mari",
            "coda-ending-3024" => "Normal", "coda-ending-3111" => "Kazusa True",
            "coda-ending-3211" => "Setsuna True", "coda-ending-3909" => "Kazusa Normal / Affair",
            _ => Id };
    }
    public sealed class LinearGroup
    {
        public string Id { get; set; } = "";
        public string Chapter { get; set; } = "";
        public string Component { get; set; } = "";
        public string Kind { get; set; } = "";
        public int MenuIndex { get; set; }
        public string EntryScript { get; set; } = "";
        public ScriptRef[] Scripts { get; set; } = Array.Empty<ScriptRef>();
        [JsonIgnore] public string Name => EntryScript switch {
            "4000" => "To My Sworn Enemy", "6001" => "The Road Back to Happiness",
            "6101" => "The Road Forward to Happiness", "1001" => "Introductory Chapter",
            _ => "Novel " + EntryScript };
    }
    public sealed class UncoveredChoiceItem
    {
        public string SiteId { get; set; } = "";
        public int SelectedIndex { get; set; }
    }
    public sealed class JumpRequest
    {
        public string Component { get; set; } = "";
        public string RouteId { get; set; } = "";
        public string GroupId { get; set; } = "";
        public string EntryScript { get; set; } = "";
        public string TargetScript { get; set; } = "";
        public uint? TargetChoiceOffset { get; set; }
        public string TargetBinaryHash { get; set; } = "";
        public string TargetTextHash { get; set; } = "";
        public uint TargetLabelZeroOffset { get; set; }
        public ChoicePick[] ChoicePrefix { get; set; } = Array.Empty<ChoicePick>();
        public string HistoryKey { get; set; } = "";
        public string RequestId { get; set; } = "";
        // Supplied by the coordinator's explicit history policy, not this catalog.
        public Dictionary<int, int> InitialSystemFlags { get; set; } = new();
    }
    public sealed class Catalog
    {
        public string Schema { get; set; } = "";
        public SourceRef[] Sources { get; set; } = Array.Empty<SourceRef>();
        public ScriptRef[] Scripts { get; set; } = Array.Empty<ScriptRef>();
        public ChoiceSite[] ChoiceSites { get; set; } = Array.Empty<ChoiceSite>();
        public Route[] Routes { get; set; } = Array.Empty<Route>();
        public ScriptRef[] IcScripts { get; set; } = Array.Empty<ScriptRef>();
        public string[] IcRecordedScriptOrder { get; set; } = Array.Empty<string>();
        public LinearGroup[] ExtraGroups { get; set; } = Array.Empty<LinearGroup>();
        public UncoveredChoiceItem[] UncoveredChoiceItems { get; set; } = Array.Empty<UncoveredChoiceItem>();
        public string[] Limits { get; set; } = Array.Empty<string>();
        private readonly Dictionary<string, string[]> labels = new(StringComparer.Ordinal);

        public ChoiceSite GetChoiceSite(string id) => ChoiceSites.SingleOrDefault(x => x.Id == id)
            ?? throw new InvalidDataException("Unknown route choice site");
        public Route GetRoute(string id) => Routes.SingleOrDefault(x => x.Id == id)
            ?? throw new InvalidDataException("Unknown route identity");
        public ScriptRef GetScript(string component, string script) => Scripts.SingleOrDefault(x =>
            x.Component == component && x.Script == script) ?? throw new InvalidDataException("Unknown numbered script");

        public string GetChoiceLabel(string siteId, int itemIndex)
        {
            var site = GetChoiceSite(siteId);
            var item = site.Items.SingleOrDefault(x => x.Index == itemIndex)
                ?? throw new InvalidDataException("Unknown route choice item");
            string key = site.Component + "/" + site.Script;
            if (!labels.TryGetValue(key, out var text))
            {
                byte[] Read(string name) => ResourceReader != null ? ResourceReader(site.Component, name)
                    : Wa2Resource.LoadFileBuffer(name);
                byte[] binary = Read(site.Script + ".bnr"), table = Read(site.Script + ".txt");
                if (binary == null || table == null || binary.Length > 500_000 || table.Length > 500_000 ||
                    CoreScriptCatalog.Hash(binary) != site.BinaryHash || CoreScriptCatalog.Hash(table) != site.TextHash)
                    throw new InvalidDataException("Route choice source identity");
                foreach (var anchor in ChoiceSites.Where(x => x.Component == site.Component && x.Script == site.Script))
                {
                    if (anchor.Offset > binary.Length - 8 || BitConverter.ToUInt32(binary, (int)anchor.Offset) != 4 ||
                        BitConverter.ToUInt32(binary, (int)anchor.Offset + 4) != 209)
                        throw new InvalidDataException("Route choice source anchor");
                    foreach (var source in anchor.Items)
                        if (source.TextOperandOffset > binary.Length - 8 ||
                            BitConverter.ToUInt32(binary, (int)source.TextOperandOffset) != 3 ||
                            BitConverter.ToUInt32(binary, (int)source.TextOperandOffset + 4) != source.TextId)
                            throw new InvalidDataException("Route choice source operand");
                }
                text = JapaneseTextSource.SplitCatalog(table).Select(x => x.Text).ToArray();
                labels.Add(key, text);
            }
            if (item.TextId < 0 || item.TextId >= text.Length) throw new InvalidDataException("Route choice text index");
            return text[item.TextId];
        }

        public JumpRequest CreateScriptJump(string routeId, string script)
        {
            var route = GetRoute(routeId);
            int target = Array.IndexOf(route.NumberedScriptOrder, script);
            if (target < 0) throw new InvalidDataException("Script outside recorded route");
            // A target script's beginning precedes every choice in that script.
            var prefix = route.Choices.TakeWhile(c => Array.IndexOf(route.NumberedScriptOrder, c.Script) < target).ToArray();
            return Request(route.Component, route.Id, "", route.EntryScript, script, null, prefix, route.HistoryKey);
        }
        public JumpRequest CreateChoiceJump(string routeId, int choiceOrdinal)
        {
            var route = GetRoute(routeId);
            if (choiceOrdinal < 0 || choiceOrdinal >= route.Choices.Length) throw new InvalidDataException("Choice ordinal");
            var target = route.Choices[choiceOrdinal];
            return Request(route.Component, route.Id, "", route.EntryScript, target.Script, target.Offset,
                route.Choices.Take(choiceOrdinal).ToArray(), route.HistoryKey);
        }
        public JumpRequest CreateLinearJump(string groupId, string script)
        {
            if (groupId == "ic")
            {
                if (!IcScripts.Any(s => s.Script == script)) throw new InvalidDataException("IC script membership");
                return Request("base", "", "ic", "1001", script, null, Array.Empty<ChoicePick>(), "registered-default");
            }
            var group = ExtraGroups.SingleOrDefault(g => g.Id == groupId)
                ?? throw new InvalidDataException("Unknown linear group");
            if (!group.Scripts.Any(s => s.Script == script)) throw new InvalidDataException("Linear script membership");
            return Request(group.Component, "", group.Id, group.EntryScript, script, null, Array.Empty<ChoicePick>(), "registered-default");
        }
        private JumpRequest Request(string component, string route, string group, string entry, string script,
            uint? choice, ChoicePick[] prefix, string history)
        {
            var source = GetScript(component, script);
            var request = new JumpRequest { Component=component, RouteId=route, GroupId=group, EntryScript=entry,
                TargetScript=script, TargetChoiceOffset=choice, TargetBinaryHash=source.BinaryHash,
                TargetTextHash=source.TextHash, TargetLabelZeroOffset=source.LabelZeroOffset, HistoryKey=history,
                ChoicePrefix=prefix.Select(c => new ChoicePick { SiteId=c.SiteId, Script=c.Script,
                    Offset=c.Offset, SelectedIndex=c.SelectedIndex }).ToArray() };
            request.RequestId = Fingerprint(request);
            return request;
        }
        private static string Fingerprint(JumpRequest r)
        {
            var canonical = new { r.Component, r.RouteId, r.GroupId, r.EntryScript, r.TargetScript,
                r.TargetChoiceOffset, r.TargetBinaryHash, r.TargetTextHash, r.TargetLabelZeroOffset,
                r.ChoicePrefix, r.HistoryKey };
            return CoreScriptCatalog.Hash(JsonSerializer.SerializeToUtf8Bytes(canonical));
        }
        // Authenticate the complete catalog recipe. The history bank has a
        // separate trust boundary: this method bounds it but cannot prove its origin.
        public JumpRequest ValidateJumpRequest(JumpRequest request)
        {
            if (request == null || request.ChoicePrefix == null || request.ChoicePrefix.Length > 32 ||
                request.InitialSystemFlags == null || request.InitialSystemFlags.Count > 1024 ||
                request.InitialSystemFlags.Keys.Any(i => i < 0 || i >= 1024))
                throw new InvalidDataException("Route request bounds");
            JumpRequest canonical;
            if (!string.IsNullOrEmpty(request.RouteId))
            {
                var route = GetRoute(request.RouteId);
                if (request.TargetChoiceOffset.HasValue)
                {
                    int i = Array.FindIndex(route.Choices, c => c.Script == request.TargetScript && c.Offset == request.TargetChoiceOffset.Value);
                    canonical = CreateChoiceJump(route.Id, i);
                }
                else canonical = CreateScriptJump(route.Id, request.TargetScript);
            }
            else
            {
                if (request.TargetChoiceOffset.HasValue) throw new InvalidDataException("Linear choice target");
                canonical = CreateLinearJump(request.GroupId, request.TargetScript);
            }
            if (request.RequestId != canonical.RequestId || Fingerprint(request) != canonical.RequestId)
                throw new InvalidDataException("Route request does not match registered context");
            canonical.InitialSystemFlags = new Dictionary<int, int>(request.InitialSystemFlags);
            return canonical;
        }
        public void Validate()
        {
            if (Schema != EnhancedRouteCatalog.Schema || Routes.Length != 10 || ChoiceSites.Length != 32 ||
                IcScripts.Length != 30 || ExtraGroups.Length != 12 || Scripts.Length > 300 ||
                ExtraGroups.Sum(g => g.Scripts.Length) != 49 || UncoveredChoiceItems.Length != 4)
                throw new InvalidDataException("Route catalog schema or coverage");
            if (Scripts.Select(s => s.Component + "/" + s.Script).Distinct().Count() != Scripts.Length ||
                ChoiceSites.Select(s => s.Id).Distinct().Count() != ChoiceSites.Length ||
                Routes.Select(r => r.Id).Distinct().Count() != Routes.Length)
                throw new InvalidDataException("Route catalog duplicate identity");
            foreach (var script in Scripts)
                if (script.Component is not ("base" or "special") || !Hash(script.BinaryHash) || !Hash(script.TextHash) ||
                    script.LabelZeroOffset < 12 || script.LabelZeroOffset % 4 != 0)
                    throw new InvalidDataException("Route script identity");
            foreach (var site in ChoiceSites)
            {
                var source = GetScript(site.Component, site.Script);
                if (site.Id != site.Script + ":" + site.Offset || source.BinaryHash != site.BinaryHash || source.TextHash != site.TextHash ||
                    site.Items.Length < 2 || site.Items.Length > 3 || site.Items.Where((x, i) => x.Index != i || x.TextId < 0).Any())
                    throw new InvalidDataException("Route choice metadata");
            }
            foreach (var route in Routes)
            {
                if (route.NumberedScriptOrder.Length == 0 || route.NumberedScriptOrder.Distinct().Count() != route.NumberedScriptOrder.Length ||
                    route.EntryScript != route.NumberedScriptOrder[0] || route.EndingScript != route.NumberedScriptOrder[^1] ||
                    route.Segments.Length != route.Choices.Length + 1)
                    throw new InvalidDataException("Route order");
                foreach (string script in route.NumberedScriptOrder) GetScript(route.Component, script);
                int position = -1;
                foreach (var choice in route.Choices)
                {
                    var site = GetChoiceSite(choice.SiteId);
                    int next = Array.IndexOf(route.NumberedScriptOrder, choice.Script);
                    if (next < position || next < 0 || site.Script != choice.Script || site.Offset != choice.Offset ||
                        !site.Items.Any(i => i.Index == choice.SelectedIndex)) throw new InvalidDataException("Route choice order");
                    position = next;
                }
                for (int i = 0; i < route.Segments.Length; i++)
                {
                    var segment = route.Segments[i];
                    if (segment.Index != i || segment.ChoicePrefixLength != i || segment.Scripts.Length == 0 ||
                        segment.SourceSiteId != (i == 0 ? null : route.Choices[i-1].SiteId) ||
                        segment.TargetSiteId != (i == route.Choices.Length ? null : route.Choices[i].SiteId) ||
                        segment.SelectedIndex != (i == 0 ? (int?)null : route.Choices[i-1].SelectedIndex))
                        throw new InvalidDataException("Route segment context");
                    int start = Array.IndexOf(route.NumberedScriptOrder, segment.Scripts[0]);
                    if (start < 0 || !route.NumberedScriptOrder.Skip(start).Take(segment.Scripts.Length).SequenceEqual(segment.Scripts))
                        throw new InvalidDataException("Route segment scripts");
                }
            }
            foreach (var group in ExtraGroups)
                if (group.Component != "special" || group.Scripts.Length == 0 || group.EntryScript != group.Scripts[0].Script ||
                    group.Scripts.Any(s => GetScript(s.Component, s.Script).BinaryHash != s.BinaryHash))
                    throw new InvalidDataException("Linear group identity");
        }
        private static bool Hash(string value) => value != null && value.Length == 64 && value.All(c =>
            c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }
}
