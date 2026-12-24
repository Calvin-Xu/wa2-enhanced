// SPDX-License-Identifier: MIT
// Hidden verified-translation service for the unified Enhanced transcript.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Runtime.CompilerServices;
using File = System.IO.File;

public partial class EnhancedEnglishPanel : Node
{
    private const int CatalogCap = 1 << 20, RowCap = 4 << 20, TextCap = 16 << 20;
    private const int SlotCap = 65536, JoinCap = 262144;
    private const int NovelCatalogCap = 64 << 10, NovelDocCap = 1 << 20;
    private const long HistoryIndexCap = 64L << 20;
    private static readonly string[] NovelRoots = { "5400", "5000", "5300", "5200", "5100", "7300", "7000", "7100", "7200" };
    private static readonly Regex HashPattern = new("\\A[0-9a-f]{64}\\z");
    private static readonly Regex ScriptPattern = new("\\A[0-9]{4}(?:_[0-9]+)*\\z");
    private static readonly Encoding Strict932 = CreateEncoding();
    private static EnhancedEnglishPanel current;
    private sealed record RowReceipt(string Component, string Script, string Relative, int Bytes, string Sha);
    private sealed record NovelReceipt(string Script, string Title, string Path, int Bytes, string Sha, int Characters);
    private sealed record Passage(uint Cursor, uint Function, uint ReadId, uint Flag, int OriginalSlot,
                                  string OriginalSlotSha, string Text);
    public sealed record Translation(string Language, string Text);
    public sealed record NovelDocument(string Id, string Title, string Language, string Text);
    private sealed record Snapshot(string JapaneseText, JapaneseTextSource EncodedSource, string EncodedSha, Translation[] Translations)
    { public string DispatchIdentity { get; init; } }
    private readonly ConditionalWeakTable<BacklogEntry, Snapshot> snapshots = new();
    private sealed record HistoricalLookup(string JapaneseText, JapaneseTextSource EncodedSource, Translation[] Translations)
    { public SceneTextProvenance.MessageContext Context { get; init; } }
    private sealed record ContextPassage(Passage Passage, JapaneseTextSource Original);
    private readonly Dictionary<string, ContextPassage> contextIndex = new(StringComparer.Ordinal);
    private long contextIndexBytes;
    private sealed class HistoricalMatch
    {
        public readonly string JapaneseText, EnglishText;
        public bool Ambiguous;
        public readonly Translation[] Translations;
        public HistoricalMatch(string japanese, string english)
        { JapaneseText = japanese; EnglishText = english; Translations = new[] { new Translation("en", english) }; }
    }
    private readonly ConditionalWeakTable<BacklogEntry, HistoricalLookup> historyLookups = new();
    private readonly Dictionary<string, HistoricalMatch> historyIndex = new(StringComparer.Ordinal);
    private Queue<RowReceipt> historyRows;
    private string historyComponent;
    private long historyIndexBytes;
    private bool historyIndexReady, historyIndexFailed;
    private int historyRowsScanned;
    private bool historyDiagnosticPublished;
    private static readonly Translation[] noTranslations = System.Array.Empty<Translation>();
    private static ulong revision;
    public static ulong Revision => revision;
    private readonly Dictionary<string, RowReceipt> rows = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, Passage> passages = new();
    private readonly Dictionary<string, NovelReceipt> novels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> novelScripts = new(StringComparer.Ordinal);
    private readonly HashSet<string> documentRows = new(StringComparer.Ordinal);
    private string novelContext, novelFailure;
    private NovelDocument novelDocument;
    private Wa2EngineMain engine;
    private string workspace, catalogPath, catalogDirectory, catalogSource, stagingReceipt;
    private string loadedRowKey, rowReason, catalogFailure;
    private bool closing, subscribed, catalogLoaded;

    private static Encoding CreateEncoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }
    private static void Need(bool condition, string code)
    { if (!condition) throw new InvalidDataException(code); }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static bool IsHash(string value) => value != null && HashPattern.IsMatch(value);
    private static bool IsBaseNovelScript(string name) => name is
        "5000" or "5001" or "5002" or "5003" or "5004" or
        "5100" or "5101" or "5102" or "5103" or "5104";
    private static bool IsNovelFamily(string component, string name) => name != null &&
        (component == "base" ? IsBaseNovelScript(name) : component == "special" &&
         ScriptPattern.IsMatch(name) && NovelRoots.Any(root => name.StartsWith(root[..2], StringComparison.Ordinal)));
    private static bool Feature => EnhancedRuntime.Available && EnhancedRuntime.Enabled;
    public static bool IsOpen => GodotObject.IsInstanceValid(current) && !current.closing;

    public static void Toggle(Wa2EngineMain owner)
    { EnhancedRuntime.SetParallelEnglish(!EnhancedRuntime.ParallelEnglish); ObserveForSession(owner); }
    public static void ShowForSession(Wa2EngineMain owner) => ObserveForSession(owner);
    public static void ObserveForSession(Wa2EngineMain owner)
    {
        if (!Feature || !GodotObject.IsInstanceValid(owner) || !owner.IsInsideTree() ||
            !ReferenceEquals(Wa2EngineMain.Engine, owner)) return;
        if (GodotObject.IsInstanceValid(current))
        {
            if (ReferenceEquals(current.engine, owner)) return;
            current.CloseReader();
        }
        var observer = new EnhancedEnglishPanel { Name = "TranscriptTranslations", engine = owner };
        current = observer;
        try { owner.AddChild(observer); }
        catch { observer.CloseReader(); throw; }
    }

    public static IReadOnlyList<Translation> GetTranslations(BacklogEntry entry)
    {
        if (entry == null || !GodotObject.IsInstanceValid(current) || current.closing) return noTranslations;
        if (current.snapshots.TryGetValue(entry, out var snapshot) && snapshot.JapaneseText == (entry.Text ?? "") &&
            ReferenceEquals(snapshot.EncodedSource, entry.TextSource)) return snapshot.Translations;
        return current.HistoricalTranslations(entry);
    }
    public static string GetTranslation(BacklogEntry entry)
    {
        foreach (var translation in GetTranslations(entry)) if (translation.Language == "en") return translation.Text;
        return null;
    }

    private IReadOnlyList<Translation> HistoricalTranslations(BacklogEntry entry)
    {
        if (historyIndexFailed || entry.TextSource == null || entry.TextSource.Text != (entry.Text ?? ""))
            return noTranslations;
        // New saves carry actual Japanese dispatch provenance. This lookup is
        // exact even when an identical Japanese sentence has several legitimate
        // translations elsewhere; legacy ambiguous rows remain unguessed.
        if (entry.OriginalMessages != null)
        {
            if (historyLookups.TryGetValue(entry, out var contextual) && contextual.JapaneseText == entry.Text &&
                ReferenceEquals(contextual.EncodedSource, entry.TextSource) &&
                ReferenceEquals(contextual.Context, entry.OriginalMessages)) return contextual.Translations;
            var resolved = ResolveContext(entry);
            if (resolved.Length != 0)
            {
                historyLookups.Remove(entry);
                historyLookups.Add(entry, new HistoricalLookup(entry.Text, entry.TextSource, resolved) { Context=entry.OriginalMessages });
            }
            return resolved;
        }
        if (!historyIndexReady) return noTranslations;
        if (!historyLookups.TryGetValue(entry, out var lookup) || lookup.JapaneseText != entry.Text ||
            !ReferenceEquals(lookup.EncodedSource, entry.TextSource))
        {
            lookup = new HistoricalLookup(entry.Text, entry.TextSource, ResolveHistoricalSource(entry.TextSource));
            historyLookups.Remove(entry); historyLookups.Add(entry, lookup);
        }
        return lookup.Translations;
    }

    private static string ContextKey(string component, string script, string bnr, string txt, uint cursor) =>
        component + "/" + script + "/" + bnr + "/" + txt + "/" + cursor;
    private Translation[] ResolveContext(BacklogEntry entry)
    {
        try
        {
            var context=entry.OriginalMessages;
            SceneTextProvenance.ValidateContext(context, entry.TextSource);
            string component=OS.GetEnvironment("WA2_TRIAL_COMPONENT");
            var bytes=new List<byte>(); var texts=new List<string>(); int characters=0;
            foreach(var message in context.Messages)
            {
                Need(message.Component==component, "historical_context_component");
                if(!contextIndex.TryGetValue(ContextKey(message.Component,message.Script,message.BnrSha256,message.TextSha256,message.Cursor),out var match))
                    return noTranslations; // This row may still be awaiting its bounded index turn.
                var passage=match.Passage;
                Need(message.Function==passage.Function&&message.ReadId==passage.ReadId&&message.Flag==passage.Flag&&
                     message.Slot==passage.OriginalSlot&&message.SourceSha256==passage.OriginalSlotSha,"historical_context_passage");
                if(texts.Count!=0){Need(message.Flag==0,"historical_context_append");bytes.Add(0x5c);bytes.Add(0x6b);}
                bytes.AddRange(match.Original.CopyBytes());
                Need(bytes.Count<=SlotCap*2,"historical_context_byte_budget");
                characters=checked(characters+passage.Text.Length+1);Need(characters<=JoinCap,"historical_context_text_budget");
                texts.Add(passage.Text);
            }
            Need(bytes.ToArray().AsSpan().SequenceEqual(entry.TextSource.CopyBytes()),"historical_context_exact_source");
            return new[]{new Translation("en",string.Join("\n",texts))};
        }
        catch(Exception error) when(error is InvalidDataException or ArgumentException or OverflowException)
        { return noTranslations; }
    }

    private Translation[] ResolveHistoricalSource(JapaneseTextSource source)
    {
        byte[] raw = source.CopyBytes();
        historyIndex.TryGetValue(Hash(raw), out var whole);
        if (whole != null && (whole.Ambiguous || whole.JapaneseText != source.Text)) return noTranslations;
        // Split only real ASCII escape units, never a CP932 trailing 0x5c.
        // Escaped backslashes consume their following unit and cannot introduce
        // a wait delimiter. Existing ambiguous whole-row evidence stays refused.
        var cuts = new List<(int Start, int End)>();
        for (int i = 0; i + 1 < source.Count; i++)
        {
            var a = source[i]; var b = source[i + 1];
            if (a.ByteLength != 1 || a.UnicodeCodepoint != '\\' || b.ByteLength != 1 ||
                b.ByteOffset != a.ByteOffset + 1) continue;
            if (b.UnicodeCodepoint == 'k')
            {
                if (cuts.Count >= 31) return noTranslations;
                cuts.Add((a.ByteOffset, b.ByteOffset + 1));
            }
            i++;
        }
        if (cuts.Count == 0) return whole?.Translations ?? noTranslations;
        cuts.Add((raw.Length, raw.Length));
        // An original text slot may itself contain a wait. Consider every
        // exact source span between true delimiter boundaries, rather than
        // greedily treating all waits as appended-message separators. Poisoned
        // spans count as possible contextual paths but can never be accepted.
        int count = cuts.Count, examined = 0;
        var ways = new int[count + 1]; var safe = new bool[count + 1];
        var english = new string[count + 1];
        ways[count] = 1; safe[count] = true; english[count] = "";
        for (int i = count - 1; i >= 0; i--)
        {
            int start = i == 0 ? 0 : cuts[i - 1].End;
            for (int j = i + 1; j <= count; j++)
            {
                int length = cuts[j - 1].Start - start;
                examined = checked(examined + length);
                if (examined > (1 << 20)) return noTranslations;
                byte[] partBytes = raw.AsSpan(start, length).ToArray();
                if (!historyIndex.TryGetValue(Hash(partBytes), out var match) || ways[j] == 0) continue;
                var part = JapaneseTextSource.FromBytes(partBytes);
                if (match.JapaneseText != part.Text) return noTranslations;
                int prior = ways[i]; ways[i] = Math.Min(2, prior + ways[j]);
                if (prior != 0 || ways[j] != 1 || match.Ambiguous || !safe[j])
                { safe[i] = false; english[i] = null; continue; }
                string joined = j == count ? match.EnglishText : match.EnglishText + "\n" + english[j];
                if (joined.Length > JoinCap) return noTranslations;
                safe[i] = true; english[i] = joined;
            }
        }
        return ways[0] == 1 && safe[0]
            ? new[] { new Translation("en", english[0]) } : noTranslations;
    }

    private void AdvanceHistoryIndex()
    {
        if (!EnhancedRuntime.ParallelEnglish || !catalogLoaded || engine.Backlogs.Count == 0) return;
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (component is not ("base" or "special")) return;
        try
        {
            if (historyComponent != component) PrepareHistoryIndex(component);
            if (historyIndexReady || historyIndexFailed || historyRows == null) return;
            // At most one bounded row/resource pair per frame; the complete
            // component is scanned once so unseen duplicates cannot be ignored.
            if (historyRows.TryDequeue(out var receipt)) { IndexHistoricalRow(receipt); historyRowsScanned++; }
            if (historyRows.Count == 0) { historyIndexReady = true; TraceHistoryIndex(null); revision++; }
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or
                                      ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            TraceHistoryIndex(HistoricalFailureCode(error));
            historyIndexFailed = true; historyIndex.Clear(); contextIndex.Clear(); historyRows?.Clear(); revision++;
            GD.PushWarning("Historical translations could not be verified; Japanese history remains available.");
        }
    }

    private void PrepareHistoryIndex(string component)
    {
        historyComponent = component; historyIndex.Clear(); contextIndex.Clear(); historyLookups.Clear(); historyIndexBytes = contextIndexBytes = 0;
        historyIndexReady = historyIndexFailed = false;
        historyRowsScanned = 0; historyDiagnosticPublished = false;
        // Manual novel families are intentionally outside page alignment. Every
        // other active numeric original script participates, even when no
        // English catalog row exists, so unseen contextual reuse poisons keys.
        bool InDomain(string name) => ScriptPattern.IsMatch(name) && !IsNovelFamily(component, name);
        var selected = new Dictionary<string, RowReceipt>(StringComparer.Ordinal);
        // A catalog may separately qualify individual novel messages against
        // reviewed UTF-8 document ranges. Admission is checked when reading
        // that row; unqualified manual books still stay outside this index.
        foreach (var row in rows.Values.Where(row => row.Component == component && ScriptPattern.IsMatch(row.Script)))
        {
            Need(selected.Count < 1024, "historical_script_count"); selected.Add(row.Script, row);
        }
        foreach (string key in Wa2Resource.FileDic.Keys)
        {
            if (!key.EndsWith(".bnr", StringComparison.Ordinal)) continue;
            string name = key[..^4];
            if (!InDomain(name) || selected.ContainsKey(name)) continue;
            Need(selected.Count < 1024, "historical_script_count");
            selected.Add(name, new RowReceipt(component, name, null, 0, null));
        }
        historyRows = new Queue<RowReceipt>(selected.Values.OrderBy(row => row.Script, StringComparer.Ordinal));
    }

    private void TraceHistoryIndex(string code)
    {
        if (historyDiagnosticPublished || !EnhancedRuntime.QaDiagnostics) return;
        historyDiagnosticPublished = true;
        GD.Print(JsonSerializer.Serialize(new { kind = "enhanced_history_index", ready = code == null,
            rows = historyRowsScanned, keys = historyIndex.Count,
            ambiguous = historyIndex.Values.Count(value => value.Ambiguous), code }));
    }
    private static string HistoricalFailureCode(Exception error)
    {
        if (error is InvalidDataException && Regex.IsMatch(error.Message, "\\A[a-z0-9_]{1,80}\\z")) return error.Message;
        if (error is InvalidDataException && error.Message.StartsWith("Script absent", StringComparison.Ordinal)) return "script_missing_corpus";
        if (error is InvalidDataException && error.Message.StartsWith("Script bytes differ", StringComparison.Ordinal)) return "script_resource_mismatch";
        return error is KeyNotFoundException ? "resource_missing" : error is IOException ? "resource_io" : "index_contract";
    }

    private void IndexHistoricalRow(RowReceipt receipt)
    {
        if (receipt.Relative == null) { IndexOriginalMessageSources(receipt, null); return; }
        using var doc = JsonDocument.Parse(ReadVerified(Under(workspace, receipt.Relative), RowCap, receipt.Sha, receipt.Bytes));
        var root = doc.RootElement;
        if (IsEnglishOnlyRefusedRow(receipt, root)) return;
        if (IsNovelFamily(receipt.Component, receipt.Script) && !root.TryGetProperty("english_document", out _)) return;
        IndexOriginalMessageSources(receipt, root);
    }

    private void IndexOriginalMessageSources(RowReceipt receipt, JsonElement? translatedRoot)
    {
        byte[] binary = Wa2Resource.LoadFileBuffer(receipt.Script + ".bnr");
        byte[] table = Wa2Resource.LoadFileBuffer(receipt.Script + ".txt");
        Need(binary != null && table != null && binary.Length <= TextCap && table.Length <= TextCap, "historical_original_extent");
        CoreScriptCatalog.Verify(receipt.Component, receipt.Script, binary, table);
        var format = new CoreScriptFormat(binary);
        var originals = JapaneseTextSource.SplitCatalog(table);
        string originalBnrSha=Hash(binary), originalTxtSha=Hash(table);
        var translated = new Dictionary<uint, Passage>();
        if (translatedRoot is JsonElement root)
        {
            var input = root.GetProperty("input_identity");
            string bnrSha = HashValue(input, "original_bnr_sha256"), txtSha = HashValue(input, "original_txt_sha256");
            Need(Hash(binary) == bnrSha && Hash(table) == txtSha, "historical_original_identity");
            translated = ParseRow(receipt, root, bnrSha, txtSha);
        }
        uint Word(int offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(binary.AsSpan(offset, 4));
        foreach (uint boundary in format.Boundaries)
        {
            int call = checked((int)boundary);
            if (call > binary.Length - 8 || Word(call) != 4 || Word(call + 4) is not (130 or 131 or 133)) continue;
            Need(call >= 32 && format.Boundaries.Contains((uint)(call - 32)) &&
                 Word(call - 32) == 3 && Word(call - 24) == 5 && Word(call - 20) == 3 &&
                 Word(call - 12) == 5 && Word(call - 8) == 3, "historical_nonliteral_message");
            int slot = checked((int)Word(call - 28));
            Need(slot >= 0 && slot < originals.Count, "historical_original_slot");
            var original = originals[slot]; string sha = Hash(original.CopyBytes());
            if (translated.TryGetValue(boundary + 8, out var passage))
            {
                Need(Word(call + 4) == passage.Function && slot == passage.OriginalSlot &&
                     Word(call - 16) == passage.ReadId && Word(call - 4) == passage.Flag && sha == passage.OriginalSlotSha,
                     "historical_literal_message_identity");
                AddHistoricalMatch(sha, original.Text, passage.Text);
                string key=ContextKey(receipt.Component,receipt.Script,originalBnrSha,originalTxtSha,boundary+8);
                contextIndexBytes=checked(contextIndexBytes+key.Length*2L+original.CopyBytes().Length+passage.Text.Length*2L);
                Need(contextIndexBytes<=HistoryIndexCap,"historical_context_index_budget");
                Need(contextIndex.TryAdd(key,new ContextPassage(passage,original)),"duplicate_historical_context");
            }
            else PoisonHistoricalMatch(sha, original.Text);
        }
        if(engine.Backlogs.Any(entry=>entry.OriginalMessages?.Messages?.Any(m=>m.Component==receipt.Component&&m.Script==receipt.Script)==true))
            revision++;
    }

    private bool IsEnglishOnlyRefusedRow(RowReceipt receipt, JsonElement root)
    {
        Need(String(root, "schema") == "wa2.enhanced-english-display-row.v1", "row_schema");
        var input = root.GetProperty("input_identity");
        Need(String(input, "component") == receipt.Component && String(input, "script") == receipt.Script &&
             HashValue(input, "source_sha256") == catalogSource && HashValue(input, "staging_receipt_sha256") == stagingReceipt,
             "row_catalog_identity");
        bool noBnr = input.GetProperty("original_bnr_sha256").ValueKind == JsonValueKind.Null;
        bool noTxt = input.GetProperty("original_txt_sha256").ValueKind == JsonValueKind.Null;
        if (!noBnr && !noTxt) return false;
        // The English patch adds split-script rows that do not exist in the
        // original corpus. Only this positively verified absence can be skipped;
        // REFUSED rows with real original sources still poison their text keys.
        Need(noBnr && noTxt && String(root, "status") == "REFUSED", "row_null_original_contract");
        Need(!Wa2Resource.FileDic.ContainsKey(receipt.Script + ".bnr") &&
             !Wa2Resource.FileDic.ContainsKey(receipt.Script + ".txt"), "row_null_original_resource_present");
        bool absent = false;
        try { CoreScriptCatalog.Verify(receipt.Component, receipt.Script, System.Array.Empty<byte>(), System.Array.Empty<byte>()); }
        catch (InvalidDataException error) when (error.Message == "Script absent from pinned active corpus") { absent = true; }
        Need(absent, "row_null_original_corpus_present");
        return true;
    }

    private void PoisonHistoricalMatch(string sha, string japanese)
    {
        if (!historyIndex.ContainsKey(sha)) AddHistoricalMatch(sha, japanese, "");
        historyIndex[sha].Ambiguous = true;
    }

    private void AddHistoricalMatch(string sha, string japanese, string english)
    {
        Need(IsHash(sha), "historical_source_hash");
        if (historyIndex.TryGetValue(sha, out var previous))
        {
            // Equal repetitions are safe. A different contextual translation
            // poisons this key permanently, independent of catalog row order.
            if (previous.JapaneseText != japanese || previous.EnglishText != english) previous.Ambiguous = true;
            return;
        }
        historyIndexBytes = checked(historyIndexBytes + (long)(japanese.Length + english.Length) * 2 + 256);
        Need(historyIndexBytes <= HistoryIndexCap, "historical_translation_budget");
        historyIndex.Add(sha, new HistoricalMatch(japanese, english));
    }
    public static NovelDocument GetNovelDocument(Wa2EngineMain owner) =>
        GodotObject.IsInstanceValid(current) && !current.closing && ReferenceEquals(current.engine, owner)
            ? current.novelDocument : null;
    public static void ReloadForSession(Wa2EngineMain owner)
    {
        ObserveForSession(owner);
        if (GodotObject.IsInstanceValid(current) && ReferenceEquals(current.engine, owner)) current.ReloadCatalog();
    }
    public static void CloseForSession(Wa2EngineMain owner = null)
    {
        if (GodotObject.IsInstanceValid(current) && (owner == null || ReferenceEquals(current.engine, owner)))
            current.CloseReader();
    }

    public override void _Ready()
    {
        ProcessPriority = 1100;
        EnhancedRuntime.Changed += FeatureChanged; engine.TreeExiting += CloseReader; subscribed = true;
        ReloadCatalog();
    }

    private void FeatureChanged() { if (!Feature) CloseReader(); }
    private void Invalidate(string message)
    {
        novelContext = null;
        if (novelDocument != null) { novelDocument = null; revision++; }
    }
    private void ReloadCatalog()
    {
        rows.Clear(); passages.Clear(); documentRows.Clear(); loadedRowKey = rowReason = null;
        snapshots.Clear(); revision++;
        historyLookups.Clear(); historyIndex.Clear(); contextIndex.Clear(); historyRows = null; historyComponent = null;
        historyIndexBytes = contextIndexBytes = 0; historyIndexReady = historyIndexFailed = false;
        historyRowsScanned = 0; historyDiagnosticPublished = false;
        novels.Clear(); novelScripts.Clear(); novelFailure = "English novel documents are not configured.";
        catalogLoaded = false; catalogFailure = null;
        Invalidate("Loading verified translation metadata…");
        try
        {
            string configuredWorkspace = ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString();
            Need(Path.IsPathFullyQualified(configuredWorkspace), "workspace_absolute_path_required");
            workspace = Path.GetFullPath(configuredWorkspace);
            Need(Directory.Exists(workspace), "workspace_unavailable");
            ReloadNovels(); // Independent: an unavailable passage catalog must not hide a valid manual book.
            string configured = ProjectSettings.GetSetting("wa2/enhanced_english_catalog", "").AsString();
            string expected = ProjectSettings.GetSetting("wa2/enhanced_english_catalog_sha256", "").AsString();
            Need(!string.IsNullOrWhiteSpace(configured) && IsHash(expected), "catalog_not_configured");
            catalogPath = Under(workspace, configured);
            string catalogRoot = Path.Combine(workspace, "local", "enhanced", "english", "catalog");
            Need(catalogPath.StartsWith(catalogRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                 Path.GetFileName(catalogPath) == "catalog.json", "catalog_path_domain");
            catalogDirectory = Path.GetDirectoryName(catalogPath);
            using var doc = JsonDocument.Parse(ReadVerified(catalogPath, CatalogCap, expected));
            var root = doc.RootElement;
            Need(String(root, "schema") == "wa2.enhanced-english-display-catalog.v1", "catalog_schema");
            catalogSource = HashValue(root, "source_sha256"); stagingReceipt = HashValue(root, "staging_receipt_sha256");
            var scope = root.GetProperty("scope");
            Need(!Boolean(scope, "english_VM_executed") && !Boolean(scope, "Japanese_VM_modified") &&
                 !Boolean(scope, "English_VM_v3_or_segment_timing_equivalence"), "catalog_scope");
            var list = Array(root, "rows", 1024);
            foreach (var item in list.EnumerateArray())
            {
                string component = String(item, "component"), name = String(item, "script");
                Need(component is "base" or "special" && ScriptPattern.IsMatch(name), "catalog_script_key");
                string relative = String(item, "row");
                string path = Under(workspace, relative);
                string wanted = Path.Combine(catalogDirectory, "rows", component, name + ".json");
                Need(path == wanted, "catalog_row_path");
                var receipt = new RowReceipt(component, name, relative, Int(item, "bytes", RowCap), HashValue(item, "sha256"));
                Need(rows.TryAdd(component + "/" + name, receipt), "duplicate_catalog_row");
            }
            catalogLoaded = true;
            Invalidate("Catalog ready. Unmapped passages stay in Japanese.");
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or
                                      ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            catalogFailure = "English catalog unavailable. Check the workspace, path and catalog SHA settings.";
            Invalidate(catalogFailure);
        }
    }

    public override void _Process(double delta)
    {
        if (closing) return;
        if (!Feature || !GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree() ||
            !ReferenceEquals(Wa2EngineMain.Engine, engine)) { CloseReader(); return; }
        if (engine.State != Wa2EngineMain.GameState.GAME)
        { Invalidate(null); return; }
        AdvanceHistoryIndex();
        var script = engine.Script;
        bool manualNovel = script != null && TryManualNovel(script);
        if (!manualNovel && novelContext != null) Invalidate(null);
        if (script == null || script.Exit || engine.AdvMain == null || engine.AdvMain.TextLabel == null)
            return;
        string name = script.ScriptName, bnr = script.BnrSha256, txt = script.TextSha256;
        uint cursor = script.ScriptPos;
        if (!catalogLoaded || engine.Backlogs.Count == 0) return;
        try
        {
            string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
            Need(component is "base" or "special" && name != null && ScriptPattern.IsMatch(name), "active_script_key");
            string rowKey = component + "/" + name + "/" + bnr + "/" + txt;
            if (loadedRowKey != rowKey) LoadRow(component, script, rowKey);
            // Ordinary patch TXT files for novels can contain installer notices.
            // Only a separately qualified document row may accompany a page.
            if (manualNovel && !documentRows.Contains(component + "/" + name)) return;
            if (!passages.TryGetValue(cursor, out var passage)) return;
            Need(passage.Function is 130 or 131 or 133 && engine.CurMessageIdx == unchecked((int)passage.ReadId), "current_message_identity");
            if (script.Command != null) Need(script.Command.Function == passage.Function, "current_command_identity");
            Need(script.TextSources != null && passage.OriginalSlot < script.TextSources.Count, "original_slot_available");
            var original = script.TextSources[passage.OriginalSlot];
            var label = engine.AdvMain.TextLabel;
            var actual = label.EncodedTextSource;
            Need(original != null && actual != null && actual.Text == label.Text &&
                 Hash(original.CopyBytes()) == passage.OriginalSlotSha, "current_encoded_label_identity");
            if (!ReferenceEquals(engine.Script, script) || script.ScriptPos != cursor || script.BnrSha256 != bnr ||
                script.TextSha256 != txt || script.ScriptName != name)
                return;
            var entry = engine.Backlogs[^1];
            Need(entry != null && entry.Text == label.Text && entry.TextSource != null &&
                 entry.TextSource.Text == entry.Text && entry.TextSource.ByteEquals(actual),
                 "current_backlog_identity");
            string dispatch = rowKey + "/" + cursor;
            if (snapshots.TryGetValue(entry, out var previous) && previous.JapaneseText == entry.Text &&
                ReferenceEquals(previous.EncodedSource, entry.TextSource) &&
                previous.DispatchIdentity == dispatch) return;
            string english = passage.Text;
            if (!actual.ByteEquals(original))
            {
                Need(passage.Flag == 0 && previous != null && previous.Translations.Length == 1 &&
                     previous.Translations[0].Language == "en", "current_append_prefix");
                var joined = JapaneseTextSource.Concat(previous.EncodedSource, JapaneseTextSource.FromText("\\k"), original);
                Need(joined.ByteEquals(actual) && joined.Text == entry.Text, "current_append_encoded_identity");
                english = previous.Translations[0].Text + "\n" + passage.Text;
                Need(english.Length <= JoinCap, "current_append_translation_budget");
            }
            snapshots.Remove(entry);
            // A restored current message has live VM evidence even when its
            // old slot predates the optional per-history provenance extension.
            if(entry.OriginalMessages==null)SceneTextProvenance.CaptureMessage(engine,entry);
            snapshots.Add(entry, new Snapshot(entry.Text, entry.TextSource, Hash(actual.CopyBytes()),
                new[] { new Translation("en", english) }) { DispatchIdentity = dispatch });
            revision++;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or
                                      ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        { /* Unqualified passages keep their Japanese text without a guessed translation. */ }
    }

    private void ReloadNovels()
    {
        try
        {
            string configured = ProjectSettings.GetSetting("wa2/enhanced_english_novels", "").AsString();
            string expected = ProjectSettings.GetSetting("wa2/enhanced_english_novels_sha256", "").AsString();
            const string relativeRoot = "local/enhanced/english/novels/novel-documents-v4/";
            Need(!Path.IsPathRooted(configured) && configured == relativeRoot + "catalog.json" && IsHash(expected), "novel_catalog_setting");
            using var doc = JsonDocument.Parse(ReadVerified(Under(workspace, configured), NovelCatalogCap, expected));
            var root = doc.RootElement;
            Need(String(root, "schema") == "wa2.enhanced-english-novel-documents.v1" && Boolean(root, "passed") &&
                 !Boolean(root, "English_VM_executed") && !Boolean(root, "Japanese_VM_modified") &&
                 !Boolean(root, "page_aligned") && Boolean(root, "manual_scroll_only"), "novel_catalog_scope");
            _ = HashValue(root, "source_sha256"); _ = HashValue(root, "staging_receipt_sha256");
            var extractor = root.GetProperty("extractor");
            Need(!string.IsNullOrWhiteSpace(String(extractor, "path")) && !string.IsNullOrWhiteSpace(String(extractor, "version")), "novel_extractor");
            _ = Int(extractor, "bytes", 16 << 20); _ = HashValue(extractor, "sha256");
            var documents = Array(root, "documents", 9);
            Need(documents.GetArrayLength() == NovelRoots.Length, "novel_document_count");
            var books = new Dictionary<string, NovelReceipt>(StringComparer.Ordinal);
            var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
            int index = 0;
            foreach (var item in documents.EnumerateArray())
            {
                string id = String(item, "script"), title = String(item, "title"), prefix = String(item, "script_prefix");
                Need(id == NovelRoots[index++] && prefix == id[..2] && title.Length is > 0 and <= 256 &&
                     !Boolean(item, "page_aligned") && Boolean(item, "manual_scroll_only"), "novel_document_role");
                string path = String(item, "path");
                Need(path == relativeRoot + "docs/" + id + ".txt", "novel_document_path");
                int bytes = Int(item, "bytes", NovelDocCap), characters = Int(item, "characters", NovelDocCap);
                int paragraphs = Int(item, "paragraphs", NovelDocCap);
                Need(bytes > 0 && characters > 0 && paragraphs > 0, "novel_document_extent");
                var source = item.GetProperty("source");
                string format = String(source, "format"), encoding = String(source, "encoding");
                Need(!string.IsNullOrWhiteSpace(String(source, "path")) && Int(source, "bytes", 3 << 20) > 0 &&
                     ((format == "txt" && encoding == "utf-8") || (format == "pdf" && encoding == "pdftotext-utf8")), "novel_source_metadata");
                _ = HashValue(source, "sha256");
                Need(books.TryAdd(id, new NovelReceipt(id, title, path, bytes, HashValue(item, "sha256"), characters)), "duplicate_novel");
                var names = Array(item, "script_names", 128); bool hasRoot = false;
                foreach (var entry in names.EnumerateArray())
                {
                    Need(entry.ValueKind == JsonValueKind.String, "novel_script_name");
                    string name = entry.GetString();
                    Need(ScriptPattern.IsMatch(name) && name.StartsWith(prefix, StringComparison.Ordinal) && scripts.TryAdd(name, id), "novel_script_family");
                    hasRoot |= name == id;
                }
                Need(hasRoot, "novel_root_missing");
            }
            // Atomic publication: no partial family map after a later malformed row.
            foreach (var book in books) novels.Add(book.Key, book.Value);
            foreach (var script in scripts) novelScripts.Add(script.Key, script.Value);
            novelFailure = null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or
                                      ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        {
            novels.Clear(); novelScripts.Clear();
            novelFailure = "English novel documents unavailable: verify the external catalog and document hashes.";
        }
    }

    private bool TryManualNovel(Wa2Script script)
    {
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (component is not ("base" or "special")) return false;
        string name = script.ScriptName;
        // Reserve these known novel families even during initialization/reset:
        // never present a script-table patch notice as the book's translation.
        bool family = IsNovelFamily(component, name);
        // Base contains exactly these two gated bonus books. NovelMode alone
        // must not expose a Special-only document in another Base script.
        if (component == "base" && !family) return false;
        if (!engine.NovelMode && !family) return false;
        string id = name != null && novelScripts.TryGetValue(name, out string mapped) ? mapped : null;
        // A mapped manual book owns its scroll independently of NovelMode:
        // ordinary SCall/SLoad Reset(false) temporarily clears that mode.
        // Hard Reset(stop=true), StartScript/load and engine-exit retire it explicitly.
        string context = component + (id != null ? "/book/" + id : "/unavailable/" + (name ?? "unknown"));
        if (novelContext == context) return true;
        Invalidate(null); novelContext = context;
        if (id == null || !novels.TryGetValue(id, out var book))
            return true;
        try
        {
            byte[] raw = ReadVerified(Under(workspace, book.Path), NovelDocCap, book.Sha, book.Bytes);
            string text = new UTF8Encoding(false, true).GetString(raw);
            Need(!string.IsNullOrWhiteSpace(text) && text.IndexOf('\0') < 0 && text.IndexOf('\ufffd') < 0, "novel_UTF8_text");
            int characters = 0; foreach (var rune in text.EnumerateRunes()) characters++;
            Need(characters == book.Characters, "novel_character_count");
            novelDocument = new NovelDocument(id, book.Title, "en", text); revision++;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or JsonException or
                                      ArgumentException or InvalidOperationException or KeyNotFoundException or OverflowException)
        { /* Manual document remains unavailable until its exact identity verifies. */ }
        return true;
    }

    private void LoadRow(string component, Wa2Script script, string key)
    {
        passages.Clear(); rowReason = "This script's catalog row is unavailable or needs regeneration."; loadedRowKey = key;
        if (!rows.TryGetValue(component + "/" + script.ScriptName, out var receipt))
        { rowReason = "This script has no staged translation."; return; }
        using var doc = JsonDocument.Parse(ReadVerified(Under(workspace, receipt.Relative), RowCap, receipt.Sha, receipt.Bytes));
        var validated = ParseRow(receipt, doc.RootElement, script.BnrSha256, script.TextSha256);
        // Commit only after the complete row/table contract passed. A malformed
        // later group must never leave an earlier group usable on the next frame.
        foreach (var item in validated) passages.Add(item.Key, item.Value);
        rowReason = null;
    }

    private Dictionary<uint, Passage> ParseRow(RowReceipt receipt, JsonElement root, string bnrSha, string txtSha)
    {
        var validated = new Dictionary<uint, Passage>();
        Need(String(root, "schema") == "wa2.enhanced-english-display-row.v1", "row_schema");
        var input = root.GetProperty("input_identity");
        Need(String(input, "component") == receipt.Component && String(input, "script") == receipt.Script &&
             HashValue(input, "source_sha256") == catalogSource && HashValue(input, "staging_receipt_sha256") == stagingReceipt &&
             HashValue(input, "original_bnr_sha256") == bnrSha && HashValue(input, "original_txt_sha256") == txtSha,
             "row_original_identity");
        string state = String(root, "status");
        if (state == "REFUSED") return validated;
        Need(state is "QUALIFIED" or "PARTIAL", "row_status");
        bool documentRow = root.TryGetProperty("english_document", out var documentIdentity);
        byte[] document = null;
        var streams = new Dictionary<string, List<byte[]>>(StringComparer.Ordinal);
        string englishComponent = receipt.Component;
        if (root.TryGetProperty("english_source_component", out _))
        {
            englishComponent = String(root, "english_source_component");
            var alias = root.GetProperty("english_source_alias");
            // Only an authenticated same-name, byte-identical bundled Base
            // original may reuse its Base translation in Special Contents.
            Need(!documentRow && receipt.Component == "special" && englishComponent == "base" &&
                 String(alias, "component") == englishComponent && String(alias, "script") == receipt.Script &&
                 HashValue(alias, "original_bnr_sha256") == bnrSha && HashValue(alias, "original_txt_sha256") == txtSha,
                 "English_cross_component_alias_identity");
        }
        else Need(!root.TryGetProperty("english_source_alias", out _), "English_alias_component_missing");
        string englishPath = Path.Combine(workspace, "local", "enhanced", "english", "todokanai-v1", englishComponent, "script", receipt.Script + ".txt");
        if (documentRow)
        {
            Need(IsNovelFamily(receipt.Component, receipt.Script) && novelScripts.TryGetValue(receipt.Script, out _),
                 "novel_aligned_family");
            if (receipt.Component == "base")
            {
                var binding = root.GetProperty("base_novel_binding");
                Need(String(binding, "original_component") == "base" && String(binding, "reviewed_component") == "special" &&
                     String(binding, "script") == receipt.Script && HashValue(binding, "original_bnr_sha256") == bnrSha &&
                     HashValue(binding, "original_txt_sha256") == txtSha && Boolean(binding, "unique_literal_primary_metadata") &&
                     !Boolean(binding, "whole_script_execution_equivalence") && !Boolean(binding, "individual_reveal_timing_alignment") &&
                     !Boolean(binding, "English_VM_executed"), "base_novel_binding_identity");
                _ = HashValue(binding, "reviewed_bnr_sha256"); _ = HashValue(binding, "reviewed_txt_sha256");
                var differences = Array(binding, "explicitly_reviewed_text_slots", 3);
                int[] expected = receipt.Script == "5002" ? new[] { 33, 34, 52 } : System.Array.Empty<int>();
                Need(differences.GetArrayLength() == expected.Length, "base_novel_reviewed_difference_count");
                for (int i = 0; i < expected.Length; i++)
                    Need(UInt(differences[i]) == (uint)expected[i], "base_novel_reviewed_difference_slot");
                int identical = Int(binding, "identical_text_primary_calls", 100000);
                Need(identical > 0 && identical + expected.Length == Array(root, "groups", 100000).GetArrayLength(),
                     "base_novel_primary_count");
            }
            else Need(!root.TryGetProperty("base_novel_binding", out _), "unexpected_base_novel_binding");
            var book = novels[novelScripts[receipt.Script]];
            Need(String(documentIdentity, "script") == book.Script && String(documentIdentity, "path") == book.Path &&
                 Int(documentIdentity, "bytes", NovelDocCap) == book.Bytes && HashValue(documentIdentity, "sha256") == book.Sha,
                 "novel_aligned_document_identity");
            Need(!root.TryGetProperty("english_streams", out _), "novel_mixed_source_contract");
            document = ReadVerified(Under(workspace, book.Path), NovelDocCap, book.Sha, book.Bytes);
            string fullText = new UTF8Encoding(false, true).GetString(document);
            Need(!string.IsNullOrWhiteSpace(fullText) && fullText.IndexOf('\0') < 0 && fullText.IndexOf('\ufffd') < 0,
                 "novel_aligned_document_UTF8");
            int characters = 0; foreach (var rune in fullText.EnumerateRunes()) characters++;
            Need(characters == book.Characters, "novel_aligned_character_count");
        }
        else
        {
            Need(!root.TryGetProperty("base_novel_binding", out _), "unexpected_base_novel_binding");
            streams.Add(receipt.Script, SplitSlots(ReadVerified(englishPath, TextCap, HashValue(input, "english_txt_sha256"))));
        }
        if (!documentRow && root.TryGetProperty("english_streams", out var streamList))
        {
            Need(streamList.ValueKind == JsonValueKind.Array && streamList.GetArrayLength() is > 0 and <= 16,
                 "English_stream_count");
            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var stream in streamList.EnumerateArray())
            {
                string name = String(stream, "script");
                Need(name == receipt.Script || System.Text.RegularExpressions.Regex.IsMatch(name,
                    "^" + System.Text.RegularExpressions.Regex.Escape(receipt.Script) + "(?:_[0-9]+)+$"), "English_stream_name");
                Need(declared.Add(name), "duplicate_English_stream");
                string streamSha = HashValue(stream, "txt_sha256");
                _ = HashValue(stream, "bnr_sha256"); // Source alignment identity; English BNR is never executed.
                int streamBytes = Int(stream, "txt_bytes", TextCap);
                if (name == receipt.Script)
                {
                    Need(streamSha == HashValue(input, "english_txt_sha256") &&
                         HashValue(stream, "bnr_sha256") == HashValue(input, "english_bnr_sha256"), "English_primary_stream_identity");
                    Need(new FileInfo(englishPath).Length == streamBytes, "English_primary_stream_extent");
                }
                else
                {
                    string path = Path.Combine(workspace, "local", "enhanced", "english", "todokanai-v1", englishComponent, "script", name + ".txt");
                    streams.Add(name, SplitSlots(ReadVerified(path, TextCap, streamSha, streamBytes)));
                }
            }
            Need(declared.Contains(receipt.Script), "English_primary_stream_missing");
        }
        var groups = Array(root, "groups", 100000);
        int previousDocumentEnd = 0;
        foreach (var group in groups.EnumerateArray())
        {
            if (!Boolean(group, "immediate_current_passage_eligible")) continue;
            Need(Boolean(group, "no_internal_control_flow") && Int(group, "original_message_count", 100000) == 1 &&
                 !Boolean(group, "interpret_text_tags") && !Boolean(group, "English_VM_v3_or_segment_timing_equivalence") &&
                 String(group, "delivery") == "joined_current_passage_panel_at_original_message_call" &&
                 String(group, "join_separator") == "\n", "group_display_contract");
            var calls = Array(group, "original_call_offsets", 1);
            Need(calls.GetArrayLength() == 1, "single_original_call");
            uint offset = UInt(calls[0]), cursor = UInt(group.GetProperty("original_dispatch_cursor"));
            Need(offset <= uint.MaxValue - 8 && cursor == offset + 8, "dispatch_cursor");
            int slot = Int(group, "original_slot", 99999);
            string slotSha = HashValue(group, "original_slot_sha256");
            uint function = UInt(group.GetProperty("original_function")), readId = UInt(group.GetProperty("original_read_id"));
            uint flag = UInt(group.GetProperty("original_flag"));
            Need(function is 130 or 131 or 133 && flag is 0 or 1, "original_message_fields");
            var text = new List<string>(); int chars = 0;
            if (documentRow)
            {
                Need(!group.TryGetProperty("english_parts", out _) && Int(group, "english_message_count", 0) == 0,
                     "novel_message_source_contract");
                var parts = Array(group, "novel_document_parts", 32);
                Need(parts.GetArrayLength() > 0 && Int(group, "english_document_range_count", 32) == parts.GetArrayLength(),
                     "novel_document_parts_empty");
                foreach (var part in parts.EnumerateArray())
                {
                    int start = Int(part, "start_byte", NovelDocCap), end = Int(part, "end_byte", NovelDocCap);
                    Need(start >= previousDocumentEnd && start < end && end <= document.Length, "novel_document_range");
                    byte[] excerpt = document.AsSpan(start, end - start).ToArray();
                    Need(Hash(excerpt) == HashValue(part, "sha256"), "novel_document_range_identity");
                    string value = new UTF8Encoding(false, true).GetString(excerpt);
                    Need(!string.IsNullOrWhiteSpace(value), "novel_document_range_empty");
                    chars = checked(chars + value.Length + 1); Need(chars <= JoinCap, "English_passage_size"); text.Add(value);
                    previousDocumentEnd = end;
                }
            }
            else
            {
                Need(!group.TryGetProperty("novel_document_parts", out _), "unexpected_novel_document_parts");
                var parts = Array(group, "english_parts", 32);
                Need(parts.GetArrayLength() > 0, "English_parts_empty");
                foreach (var part in parts.EnumerateArray())
                {
                    string stream = part.TryGetProperty("script", out _) ? String(part, "script") : receipt.Script;
                    Need(streams.TryGetValue(stream, out var partSlots), "English_part_stream");
                    int englishSlot = Int(part, "slot", 99999);
                    Need(englishSlot < partSlots.Count && Hash(partSlots[englishSlot]) == HashValue(part, "sha256"), "English_slot_identity");
                    string value = PlainPresentation(Strict932.GetString(partSlots[englishSlot]));
                    chars = checked(chars + value.Length + 1); Need(chars <= JoinCap, "English_passage_size"); text.Add(value);
                }
            }
            Need(validated.TryAdd(cursor, new Passage(cursor, function, readId, flag, slot, slotSha, string.Join("\n", text))), "duplicate_dispatch_cursor");
        }
        if (documentRow) documentRows.Add(receipt.Component + "/" + receipt.Script);
        return validated;
    }

    private static List<byte[]> SplitSlots(byte[] table)
    {
        Need(System.Array.IndexOf(table, (byte)0) < 0, "English_table_NUL");
        var result = new List<byte[]>(); int start = 0;
        for (int i = 0; i <= table.Length; i++)
            if (i == table.Length || table[i] == 0x2c)
            {
                Need(result.Count < 100000 && i - start <= SlotCap, "English_slot_size");
                var slot = table.AsSpan(start, i - start).ToArray();
                _ = Strict932.GetString(slot); result.Add(slot); start = i + 1;
            }
        return result;
    }
    private static string PlainPresentation(string value)
    {
        // Strip only known formatting wrappers; retain unknown syntax literally.
        // No regex replacement is a VM call, wait, expression, ruby or BBCode evaluator.
        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char next = value[i + 1];
                if (next is 'n' or 'k') { result.Append('\n'); i++; continue; }
                if (next is '<' or '>' or '\\' or '^' or '|' or '~') { result.Append(next); i++; continue; }
            }
            if (c == '<' && i + 1 < value.Length && "AaBbCcDdKk".Contains(value[i + 1]))
            {
                int end = value.IndexOf('>', i + 2);
                if (end >= 0) { result.Append(value, i + 2, end - i - 2); i = end; continue; }
            }
            if (c == '\r') continue;
            result.Append(c);
        }
        return result.ToString();
    }
    private static string Under(string root, string relative)
    {
        Need(!string.IsNullOrWhiteSpace(relative), "empty_external_path");
        string path = Path.GetFullPath(Path.IsPathRooted(relative) ? relative : Path.Combine(root, relative));
        Need(path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal), "external_path_escape");
        return path;
    }
    private static void PlainPath(string path)
    {
        for (string p = path; !string.IsNullOrEmpty(p); p = Path.GetDirectoryName(p))
        {
            Need((File.GetAttributes(p) & FileAttributes.ReparsePoint) == 0, "external_path_alias");
            if (Path.GetPathRoot(p) == p) break;
        }
    }
    private static byte[] ReadVerified(string path, int cap, string expected, int? exact = null)
    {
        Need(IsHash(expected), "external_hash_required"); PlainPath(path);
        var before = new FileInfo(path); long length = before.Length;
        Need(length >= 0 && length <= cap && (!exact.HasValue || length == exact.Value), "external_file_extent");
        DateTime written = before.LastWriteTimeUtc, created = before.CreationTimeUtc;
        byte[] bytes = new byte[checked((int)length)];
        using (var stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read))
        { stream.ReadExactly(bytes); Need(stream.ReadByte() == -1 && stream.Length == length, "external_file_complete"); }
        PlainPath(path); var after = new FileInfo(path);
        Need(after.Length == length && after.LastWriteTimeUtc == written && after.CreationTimeUtc == created && Hash(bytes) == expected, "external_file_identity");
        return bytes;
    }
    private static JsonElement Array(JsonElement value, string name, int cap)
    {
        var result = value.GetProperty(name);
        Need(result.ValueKind == JsonValueKind.Array && result.GetArrayLength() <= cap, "JSON_array"); return result;
    }
    private static string String(JsonElement value, string name)
    {
        var result = value.GetProperty(name); Need(result.ValueKind == JsonValueKind.String, "JSON_string");
        return result.GetString();
    }
    private static bool Boolean(JsonElement value, string name)
    {
        var result = value.GetProperty(name); Need(result.ValueKind is JsonValueKind.True or JsonValueKind.False, "JSON_boolean");
        return result.GetBoolean();
    }
    private static string HashValue(JsonElement value, string name)
    { string result = String(value, name); Need(IsHash(result), "JSON_SHA256"); return result; }
    private static uint UInt(JsonElement value)
    { Need(value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out _), "JSON_uint32"); return value.GetUInt32(); }
    private static int Int(JsonElement value, string name, int cap)
    { uint result = UInt(value.GetProperty(name)); Need(result <= cap, "JSON_bounded_int"); return (int)result; }

    private void CloseReader()
    {
        if (closing) return;
        closing = true; Invalidate(null); snapshots.Clear(); revision++;
        if (ReferenceEquals(current, this)) current = null;
        if (IsInsideTree()) QueueFree(); else Free();
    }
    public override void _ExitTree()
    {
        if (subscribed)
        {
            EnhancedRuntime.Changed -= FeatureChanged;
            if (GodotObject.IsInstanceValid(engine)) engine.TreeExiting -= CloseReader;
        }
        subscribed = false; rows.Clear(); passages.Clear(); documentRows.Clear(); novels.Clear(); novelScripts.Clear(); novelContext = null;
        snapshots.Clear(); novelDocument = null;
        if (ReferenceEquals(current, this)) current = null;
    }
}
