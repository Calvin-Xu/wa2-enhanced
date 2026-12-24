// SPDX-License-Identifier: MIT
// Original implementation of Memento-compatible profile/marker and AnkiConnect
// interfaces. Memento (Ripose, GPL-2.0) was consulted for the public JSON schema,
// marker names, fallback semantics, duplicate policy and JapanesePod101 endpoint;
// no Memento implementation bodies or private settings are embedded here.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

/// <summary>Read-only Memento defaults and user-initiated Anki mining. No Godot/thread affinity.</summary>
public static class EnhancedAnki
{
    private const int MaxText = 1 << 20, MaxImage = 8 << 20, MaxAudio = 24 << 20;
    private const string MissingPodAudioMd5 = "7e2c2f954ef6051373ba916f000168dc";
    private static readonly Regex Markers = new(@"\{([^{}]*)\}", RegexOptions.CultureInvariant);
    private static readonly Regex Markup = new(@"<[^>]*>", RegexOptions.CultureInvariant);
    private static readonly HashSet<string> SafeTags = new(StringComparer.OrdinalIgnoreCase)
        { "b", "i", "strong", "em", "br", "p", "div", "span", "ol", "ul", "li", "ruby", "rt", "rp", "sub", "sup", "table", "tr", "td", "th" };

    public sealed class Profile
    {
        public string Name { get; internal set; } = "";
        public Uri Endpoint { get; internal set; }
        public string Deck { get; internal set; } = "";
        public string Model { get; internal set; } = "";
        public IReadOnlyDictionary<string, string> Fields { get; internal set; }
        public IReadOnlyList<string> Tags { get; internal set; }
        public IReadOnlyList<string> ExcludedGlossaries { get; internal set; }
        public int DuplicatePolicy { get; internal set; } = 1;
        public string NewlineReplacement { get; internal set; } = "<br>";
        public string SourcePath { get; internal set; } = "";
        public string SourceSha256 { get; internal set; } = "";
        internal string ApiKey = "";
    }

    public sealed class Term
    {
        public string Expression { get; set; } = "";
        public string Reading { get; set; } = "";
        // Html is restricted to formatting tags; attributes and active content
        // are removed. Dictionary text should prefer GlossaryText when plain.
        public string GlossaryHtml { get; set; } = "";
        public string GlossaryText { get; set; } = "";
        public string PitchHtml { get; set; } = "";
        public string FuriganaHtml { get; set; } = "";
        public string DictionaryTags { get; set; } = "";
    }

    public sealed class Context
    {
        public string Sentence { get; set; } = "";
        // UTF-16 indices in Sentence, as supplied by the exact hovered span.
        public int SelectionStart { get; set; }
        public int SelectionLength { get; set; }
        public string Translation { get; set; } = "";
        public string ContextText { get; set; } = "";
        public string Title { get; set; } = "";
        // PNG includes the rendered scene and dialogue. For an earlier row the
        // caller must supply that row's qualified render, never today's scene.
        public byte[] ScreenshotPng { get; set; }
        public byte[] EntryAudio { get; set; }
        public byte[][] EntryAudioClips { get; set; }
        public string EntryAudioExtension { get; set; } = "wav";
        public bool Recursive { get; set; }
    }

    // Original bytes stay in the draft; conversion belongs only to explicit
    // export, before any media or note is written to Anki.
    internal sealed record Attachment(string Filename, byte[] Data, string AudioFormat = null);
    public sealed class Draft
    {
        public string Deck { get; internal set; }
        public string Model { get; internal set; }
        public IReadOnlyDictionary<string, string> Fields { get; internal set; }
        public IReadOnlyList<string> Warnings { get; internal set; }
        public IReadOnlyList<string> MissingMedia { get; internal set; }
        public bool Recursive { get; internal set; }
        internal string Expression, Reading, ProfileIdentity;
        internal bool WantsWordAudio;
        internal List<Attachment> Attachments = new();
        internal List<string> WordAudioFields = new();
    }

    public sealed class CheckResult
    {
        public bool Ready { get; internal set; }
        public bool Duplicate { get; internal set; }
        public string Message { get; internal set; } = "";
        public int Version { get; internal set; }
        public string[] Decks { get; internal set; } = Array.Empty<string>();
        public string[] Models { get; internal set; } = Array.Empty<string>();
        public string[] ModelFields { get; internal set; } = Array.Empty<string>();
    }

    /// <summary>Reads the selected Mining-475ae term profile without modifying Memento.</summary>
    public static Profile LoadMementoDefaults(string path = null)
    {
        path ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Library", "Preferences", "memento", "anki_connect.json");
        var info = new FileInfo(path);
        if (!info.Exists || info.Length is <= 0 or > (4 << 20))
            throw new InvalidDataException("Memento Anki settings are missing or too large.");
        byte[] bytes = File.ReadAllBytes(path);
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
        var root = doc.RootElement;
        var profiles = root.GetProperty("profiles");
        if (profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() > 128)
            throw new InvalidDataException("Memento profile list is invalid.");
        string selected = Text(root, "setProfile");
        JsonElement? candidate = null;
        foreach (var item in profiles.EnumerateArray())
        {
            if (!item.TryGetProperty("term", out var term) || Text(term, "model") != "Mining-475ae") continue;
            candidate ??= item;
            if (Text(item, "name") == selected) { candidate = item; break; }
        }
        if (candidate == null) throw new InvalidDataException("Memento has no Mining-475ae term profile.");
        var profile = candidate.Value; var termProfile = profile.GetProperty("term");
        string host = Text(profile, "host", "http://localhost");
        if (!host.Contains("://", StringComparison.Ordinal)) host = "http://" + host;
        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri))
            throw new InvalidDataException("Memento AnkiConnect address is invalid.");
        string portText = Text(profile, "port", "8765");
        if (!int.TryParse(portText, out int port) || port is < 1 or > 65535)
            throw new InvalidDataException("Memento AnkiConnect port is invalid.");
        var builder = new UriBuilder(uri) { Port = port };
        ValidateEndpoint(builder.Uri);
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var rawFields = termProfile.GetProperty("fields");
        if (rawFields.ValueKind == JsonValueKind.Array)
        {
            foreach (var pair in rawFields.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() != 2 ||
                    pair[0].ValueKind != JsonValueKind.String || pair[1].ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Memento Anki field pairs are invalid.");
                AddField(fields, pair[0].GetString(), pair[1].GetString());
            }
        }
        else if (rawFields.ValueKind == JsonValueKind.Object)
            foreach (var field in rawFields.EnumerateObject())
                AddField(fields, field.Name, field.Value.ValueKind == JsonValueKind.String ? field.Value.GetString() : null);
        else throw new InvalidDataException("Memento Anki fields are invalid.");
        if (fields.Count is < 1 or > 256) throw new InvalidDataException("Memento Anki field count is invalid.");
        int duplicate = profile.TryGetProperty("duplicate", out var policy) && policy.TryGetInt32(out int number) ? number : 1;
        if (duplicate is < 0 or > 2) throw new InvalidDataException("Memento duplicate policy is invalid.");
        string deck = Text(termProfile, "deck");
        if (string.IsNullOrWhiteSpace(deck)) throw new InvalidDataException("Memento Anki deck is not configured.");
        return new Profile
        {
            Name = Text(profile, "name"), Endpoint = builder.Uri, Deck = deck,
            Model = Text(termProfile, "model"), Fields = new ReadOnlyDictionary<string, string>(fields),
            Tags = Array.AsReadOnly(StringArray(profile, "tags")),
            ExcludedGlossaries = Array.AsReadOnly(StringArray(profile, "ex-glos")), DuplicatePolicy = duplicate,
            NewlineReplacement = Text(profile, "newline-replace", "<br>"), SourcePath = Path.GetFullPath(path),
            SourceSha256 = Hash(bytes), ApiKey = profile.TryGetProperty("use-api-key", out var use) &&
                use.ValueKind == JsonValueKind.True ? Text(profile, "api-key") : ""
        };
    }

    public static Draft Prepare(Profile profile, Term term, Context context, string recursiveDeck = "", string gameDeck = "")
        => PrepareCore(profile, term, context, recursiveDeck, gameDeck, false);

    // The popup's worker has just produced these private buffers. Transferring
    // them avoids a second full PNG/voice allocation while keeping the public
    // Prepare contract defensive for callers that retain mutable input arrays.
    internal static Draft PrepareOwned(Profile profile, Term term, Context context, string recursiveDeck, string gameDeck)
        => PrepareCore(profile, term, context, recursiveDeck, gameDeck, true);

    private static Draft PrepareCore(Profile profile, Term term, Context context, string recursiveDeck, string gameDeck, bool takeOwnership)
    {
        ArgumentNullException.ThrowIfNull(profile); ArgumentNullException.ThrowIfNull(term); ArgumentNullException.ThrowIfNull(context);
        string expression = Bounded(term.Expression), reading = Bounded(term.Reading);
        if (string.IsNullOrWhiteSpace(expression)) throw new InvalidDataException("Choose a dictionary term before mining.");
        string sentence = Bounded(context.Sentence), translation = context.Recursive ? "" : Bounded(context.Translation);
        string contextText = context.Recursive ? sentence : Bounded(context.ContextText);
        int start = context.SelectionStart, length = context.SelectionLength;
        if (sentence.Length > 0 && (start < 0 || length <= 0 || start > sentence.Length - length ||
            SplitSurrogate(sentence, start) || SplitSurrogate(sentence, start + length)))
            throw new InvalidDataException("The selected word is not an exact sentence span.");
        string body = sentence.Length > 0 ? sentence.Substring(start, length) : expression;
        string prefix = sentence.Length > 0 ? sentence[..start] : "", suffix = sentence.Length > 0 ? sentence[(start + length)..] : "";
        if (context.Recursive && string.IsNullOrWhiteSpace(recursiveDeck))
            throw new InvalidDataException("Choose a dictionary-lookup deck in Enhanced settings first.");
        var warnings = new List<string>(); var missing = new HashSet<string>(StringComparer.Ordinal);
        var attachments = new Dictionary<string, Attachment>(StringComparer.Ordinal);
        string screenshot = "", entryAudio = "";
        if (!context.Recursive && context.ScreenshotPng is { Length: > 0 })
        {
            byte[] image = takeOwnership ? context.ScreenshotPng : (byte[])context.ScreenshotPng.Clone();
            if (image.Length > MaxImage || image.Length < 24 || !image.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
                throw new InvalidDataException("Scene screenshot is not a bounded PNG.");
            string filename = "wa2_scene_" + Hash(image) + ".png";
            attachments.Add(filename, new Attachment(filename, image)); screenshot = "<img src=\"" + filename + "\">";
        }
        if (!context.Recursive)
        {
            string extension = (context.EntryAudioExtension ?? "").TrimStart('.').ToLowerInvariant();
            var clips = new List<byte[]>();
            if (context.EntryAudio is { Length: > 0 }) clips.Add(context.EntryAudio);
            if (context.EntryAudioClips != null)
            {
                if (context.EntryAudioClips.Length > 256) throw new InvalidDataException("This entry has too many voice clips.");
                clips.AddRange(context.EntryAudioClips);
            }
            long total = 0;
            foreach (var original in clips)
            {
                if (original == null || original.Length == 0 || (total += original.Length) > MaxAudio || !ValidAudio(original, extension))
                    throw new InvalidDataException("Entry audio is not bounded WAV, Ogg or MP3 media.");
                byte[] audio = takeOwnership ? original : (byte[])original.Clone();
                string filename = "wa2_entry_" + Hash(audio) + "." + extension;
                attachments.TryAdd(filename, new Attachment(filename, audio, extension)); entryAudio += "[sound:" + filename + "]";
            }
        }
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        var wordFields = new List<string>();
        foreach (var field in profile.Fields)
        {
            string value = Markers.Replace(field.Value, match =>
            {
                bool recognized = false; string fallback = "";
                foreach (string part in match.Groups[1].Value.Split('|'))
                {
                    string marker = part.Trim();
                    // Reject arguments with unsupported semantics before sending the note.
                    if (marker.Contains(':', StringComparison.Ordinal))
                        throw new InvalidDataException("This Anki marker has unsupported arguments: " + marker.Split(':')[0]);
                    string answer;
                    switch (marker)
                    {
                        case "expression": answer = Html(expression, profile); break;
                        case "reading": answer = Html(reading, profile); break;
                        case "furigana": answer = SafeHtml(term.FuriganaHtml); break;
                        case "furigana-plain": answer = Html(reading.Length == 0 || reading == expression ? expression : expression + "[" + reading + "]", profile); break;
                        case "cloze-body": answer = Html(body, profile); break;
                        case "cloze-prefix": answer = Html(prefix, profile); break;
                        case "cloze-suffix": answer = Html(suffix, profile); break;
                        case "sentence": case "subtitle": answer = Html(sentence, profile); break;
                        case "sentence-2": case "subtitle-2": answer = Html(translation, profile); break;
                        case "context": answer = Html(contextText.Length > 0 ? contextText : sentence, profile); break;
                        case "context-2": answer = Html(translation, profile); break;
                        case "title": answer = context.Recursive ? "" : Html(context.Title, profile); break;
                        case "glossary": case "glossary-brief": case "glossary-compact":
                            answer = string.IsNullOrEmpty(term.GlossaryHtml) ? Html(term.GlossaryText, profile) : SafeHtml(term.GlossaryHtml); break;
                        case "pitch": case "pitch-accents": answer = SafeHtml(term.PitchHtml); break;
                        case "tags": case "tags-brief": answer = Html(term.DictionaryTags, profile); break;
                        case "selection": answer = Html(body, profile); break;
                        case "screenshot": case "screenshot-video":
                            answer = screenshot;
                            if (!context.Recursive && answer.Length == 0) missing.Add("Scene screenshot is not available for this entry.");
                            break;
                        case "audio-media": case "audio-context":
                            answer = entryAudio;
                            if (!context.Recursive && answer.Length == 0) warnings.Add("No recorded entry voice is available.");
                            break;
                        case "audio":
                            if (!wordFields.Contains(field.Key)) wordFields.Add(field.Key);
                            // Deferred until a Play or Add user action, never on hover.
                            answer = ""; recognized = true; return "";
                        default: continue;
                    }
                    recognized = true; fallback = answer;
                    if (answer.Length > 0) return answer;
                }
                if (!recognized) throw new InvalidDataException("Unsupported Anki marker: " + match.Groups[1].Value);
                return fallback;
            });
            fields.Add(field.Key, value);
        }
        if (context.Recursive) warnings.Add("Dictionary lookup: game scene, game audio, title and translation are excluded.");
        var draft = new Draft
        {
            // An Enhanced-only override never writes back to Memento. Empty
            // keeps the selected Memento deck, even if it currently does not
            // exist in Anki; CheckAsync then reports that missing deck.
            Deck = context.Recursive ? recursiveDeck.Trim() :
                string.IsNullOrWhiteSpace(gameDeck) ? profile.Deck : Bounded(gameDeck).Trim(), Model = profile.Model,
            Fields = new ReadOnlyDictionary<string, string>(fields), Recursive = context.Recursive,
            Warnings = warnings.Distinct(StringComparer.Ordinal).ToList().AsReadOnly(),
            MissingMedia = missing.ToList().AsReadOnly(), Expression = expression, Reading = reading,
            WantsWordAudio = wordFields.Count > 0, WordAudioFields = wordFields,
            Attachments = attachments.Values.ToList(), ProfileIdentity = ProfileIdentity(profile)
        };
        return draft;
    }

    public static Uri JapanesePod101Url(string expression, string reading) => new(
        "https://assets.languagepod101.com/dictionary/japanese/audiomp3.php?kanji=" +
        Uri.EscapeDataString(Bounded(expression)) + "&kana=" + Uri.EscapeDataString(Bounded(reading)));

    internal sealed class AddOutcomeUnknownException : IOException
    {
        internal AddOutcomeUnknownException(Exception inner)
            : base("Anki did not confirm the note submission.", inner) { }
    }

    private sealed class RequestRejectedException : InvalidOperationException
    {
        internal RequestRejectedException(string action)
            : base("AnkiConnect rejected " + action + ". Check Anki and the selected template.") { }
    }

    /// <summary>Client never starts Anki or modifies decks/models. AddAsync is the only mutating operation.</summary>
    public sealed class Client : IDisposable
    {
        private readonly Profile profile;
        private readonly HttpClient connection, audio;
        private readonly SemaphoreSlim addGate = new(1, 1);
        private int disposed;
        public Client(Profile profile, HttpMessageHandler connectionHandler = null, HttpMessageHandler wordAudioHandler = null)
        {
            this.profile = profile ?? throw new ArgumentNullException(nameof(profile)); ValidateEndpoint(profile.Endpoint);
            connection = new HttpClient(connectionHandler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }, true)
                { Timeout = TimeSpan.FromSeconds(8) };
            audio = new HttpClient(wordAudioHandler ?? new HttpClientHandler { AllowAutoRedirect = false }, true)
                { Timeout = TimeSpan.FromSeconds(15) };
        }

        public async Task<CheckResult> CheckAsync(Draft draft, CancellationToken cancellation = default)
        {
            CheckActive(cancellation);
            ValidateDraft(draft);
            var result = new CheckResult();
            JsonElement version = await Invoke("version", null, cancellation).ConfigureAwait(false);
            if (!version.TryGetInt32(out int number) || number < 6) { result.Message = "AnkiConnect version 6 or newer is required."; return result; }
            result.Version = number;
            result.Decks = Strings(await Invoke("deckNames", null, cancellation).ConfigureAwait(false));
            result.Models = Strings(await Invoke("modelNames", null, cancellation).ConfigureAwait(false));
            if (!result.Decks.Contains(draft.Deck, StringComparer.Ordinal)) { result.Message = "The selected Anki deck does not exist. Choose an existing deck in settings."; return result; }
            if (!result.Models.Contains(draft.Model, StringComparer.Ordinal)) { result.Message = "The Memento note model is not available in this Anki profile."; return result; }
            result.ModelFields = Strings(await Invoke("modelFieldNames", new { modelName = draft.Model }, cancellation).ConfigureAwait(false));
            if (draft.Fields.Keys.Any(field => !result.ModelFields.Contains(field, StringComparer.Ordinal)))
            { result.Message = "The Memento template has fields that are missing from the selected note model."; return result; }
            var canAdd = await Invoke("canAddNotes", new { notes = new[] { Note(draft, draft.Fields) } }, cancellation).ConfigureAwait(false);
            if (canAdd.ValueKind != JsonValueKind.Array || canAdd.GetArrayLength() != 1 || canAdd[0].ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new InvalidDataException("AnkiConnect returned an invalid duplicate check.");
            result.Duplicate = !canAdd[0].GetBoolean();
            if (result.Duplicate) { result.Message = "Anki rejected this note as duplicate or invalid under the Memento duplicate policy."; return result; }
            if (draft.MissingMedia.Count > 0) { result.Message = draft.MissingMedia[0]; return result; }
            result.Ready = true; result.Message = "Ready to add to Anki."; return result;
        }

        /// <summary>Call only from an explicit Add click, never from hover/preflight or tests against real Anki.</summary>
        public async Task<long> AddAsync(Draft draft, CancellationToken cancellation = default)
        {
            CheckActive(cancellation);
            await addGate.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                CheckResult check = await CheckAsync(draft, cancellation).ConfigureAwait(false);
                if (!check.Ready) throw new InvalidOperationException(check.Message);
                var fields = draft.Fields.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                var media = new List<Attachment>();
                long audioBytes = 0;
                foreach (var source in draft.Attachments)
                {
                    bool sound = source.AudioFormat != null;
                    byte[] bytes;
                    string extension;
                    if (sound)
                    {
                        bytes = await EnhancedAnkiMedia.EncodeAacAsync(source.Data, source.AudioFormat, cancellation).ConfigureAwait(false);
                        extension = "m4a";
                    }
                    else
                    {
                        var screenshot = await EnhancedAnkiMedia.EncodeScreenshotAsync(source.Data, cancellation).ConfigureAwait(false);
                        bytes = screenshot.Data; extension = screenshot.Extension;
                    }
                    if (sound && (audioBytes += bytes.Length) > MaxAudio)
                        throw new InvalidDataException("Converted entry audio exceeds its size limit.");
                    string filename = (sound ? "wa2_entry_" : "wa2_scene_") + Hash(bytes) + "." + extension;
                    media.Add(new Attachment(filename, bytes));
                    string before = sound ? "[sound:" + source.Filename + "]" : "<img src=\"" + source.Filename + "\">";
                    string after = sound ? "[sound:" + filename + "]" : "<img src=\"" + filename + "\">";
                    foreach (string field in fields.Keys.ToArray()) fields[field] = fields[field].Replace(before, after, StringComparison.Ordinal);
                }
                if (draft.WantsWordAudio)
                {
                    byte[] bytes = await FetchWordAudioAsync(new Term { Expression = draft.Expression, Reading = draft.Reading }, cancellation).ConfigureAwait(false);
                    if (bytes.Length > 0)
                    {
                        bytes = await EnhancedAnkiMedia.EncodeAacAsync(bytes, "mp3", cancellation).ConfigureAwait(false);
                        if ((audioBytes += bytes.Length) > MaxAudio)
                            throw new InvalidDataException("Converted audio exceeds its size limit.");
                        string filename = "wa2_word_" + Hash(bytes) + ".m4a"; media.Add(new Attachment(filename, bytes));
                        foreach (string field in draft.WordAudioFields) fields[field] += "[sound:" + filename + "]";
                    }
                }
                // Hash names make retries content-addressed. A failure after a
                // successful upload can leave unreferenced media in Anki; never
                // delete potentially shared media or retry addNote blindly.
                foreach (var attachment in media)
                {
                    JsonElement stored = await Invoke("storeMediaFile", new { filename = attachment.Filename, data = Convert.ToBase64String(attachment.Data) }, cancellation).ConfigureAwait(false);
                    if (stored.ValueKind != JsonValueKind.String || stored.GetString() != attachment.Filename)
                        throw new InvalidDataException("AnkiConnect did not confirm the exact media filename.");
                }
                var note = Note(draft, fields);
                CheckActive(cancellation);
                try
                {
                    JsonElement added = await Invoke("addNote", new { note }, cancellation).ConfigureAwait(false);
                    if (added.ValueKind != JsonValueKind.Number || !added.TryGetInt64(out long id) || id <= 0)
                        throw new InvalidDataException("AnkiConnect did not return a new note ID.");
                    return id;
                }
                catch (Exception error) when (error is not RequestRejectedException &&
                    (error is OperationCanceledException or HttpRequestException or IOException or InvalidDataException or
                        JsonException or InvalidOperationException))
                {
                    // Losing the reply after submitting addNote can leave a
                    // real note in Anki. Expose the uncertainty to the caller.
                    throw new AddOutcomeUnknownException(error);
                }
            }
            finally { addGate.Release(); }
        }

        public async Task<byte[]> FetchWordAudioAsync(Term term, CancellationToken cancellation = default)
        {
            CheckActive(cancellation);
            Uri url = JapanesePod101Url(term.Expression, term.Reading);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            for (int redirects = 0; redirects <= 3; redirects++)
            {
                ValidateWordAudioUrl(url);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("WA2-Enhanced/1.0");
                using var response = await audio.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (redirects == 3 || response.Headers.Location == null ||
                        !Uri.TryCreate(url, response.Headers.Location, out var next))
                        throw new InvalidDataException("JapanesePod101 pronunciation redirect is invalid or exceeds its limit.");
                    // JP101's index now redirects to its audio CDN. Validate the
                    // destination before sending any request; AnkiConnect's
                    // separate localhost client never follows redirects.
                    ValidateWordAudioUrl(next); url = next; continue;
                }
                if (response.StatusCode == HttpStatusCode.NotFound) return Array.Empty<byte>();
                response.EnsureSuccessStatusCode();
                byte[] bytes = await ReadBounded(response.Content, 4 << 20, timeout.Token).ConfigureAwait(false);
                if (Convert.ToHexString(MD5.HashData(bytes)).Equals(MissingPodAudioMd5, StringComparison.OrdinalIgnoreCase)) return Array.Empty<byte>();
                if (!ValidAudio(bytes, "mp3")) throw new InvalidDataException("JapanesePod101 returned no valid MP3 recording for this term.");
                return bytes;
            }
            throw new InvalidDataException("JapanesePod101 pronunciation redirect is invalid.");
        }

        private object Note(Draft draft, IReadOnlyDictionary<string, string> fields)
        {
            object options = profile.DuplicatePolicy switch
            {
                0 => new { allowDuplicate = false },
                1 => new { duplicateScope = "deck" },
                2 => new { allowDuplicate = true },
                _ => throw new InvalidDataException("Unsupported duplicate policy.")
            };
            return new { deckName = draft.Deck, modelName = draft.Model, fields, options, tags = profile.Tags };
        }

        private async Task<JsonElement> Invoke(string action, object parameters, CancellationToken cancellation)
        {
            CheckActive(cancellation);
            var body = new Dictionary<string, object> { ["action"] = action, ["version"] = 6 };
            if (parameters != null) body["params"] = parameters;
            if (profile.ApiKey.Length > 0) body["key"] = profile.ApiKey;
            using var request = new HttpRequestMessage(HttpMethod.Post, profile.Endpoint)
                { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
            // With ResponseHeadersRead, HttpClient.Timeout ends at the headers.
            // Apply one deadline to both the send and the bounded body read.
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            timeout.CancelAfter(connection.Timeout);
            using var response = await connection.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            byte[] bytes = await ReadBounded(response.Content, 4 << 20, timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 32 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("error", out var error) || !root.TryGetProperty("result", out var result))
                throw new InvalidDataException("AnkiConnect returned an invalid response envelope.");
            // Do not surface server-provided errors that may echo note content,
            // API keys or private field values to logs or diagnostics.
            if (error.ValueKind != JsonValueKind.Null) throw new RequestRejectedException(action);
            return result.Clone();
        }

        private void ValidateDraft(Draft draft)
        {
            ArgumentNullException.ThrowIfNull(draft);
            if (draft.ProfileIdentity != ProfileIdentity(profile) || draft.Model != profile.Model || string.IsNullOrWhiteSpace(draft.Deck))
                throw new InvalidDataException("Anki defaults changed; prepare this note again.");
        }
        private void CheckActive(CancellationToken cancellation)
        {
            // A closed popup cancels first; preserve that operation's normal
            // cancellation while refusing any new use of the disposed client.
            cancellation.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            connection.Dispose(); audio.Dispose();
            // AddAsync may still be draining a canceled encoder response and
            // must release its gate. No WaitHandle is used; GC owns this small
            // managed semaphore after the final in-flight operation unwinds.
        }
    }

    private static string ProfileIdentity(Profile profile) => Hash(Encoding.UTF8.GetBytes(profile.SourceSha256 + "\n" + profile.Endpoint + "\n" + profile.Deck + "\n" + profile.Model));
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    private static string Bounded(string text) { text ??= ""; return text.Length <= MaxText ? text : throw new InvalidDataException("Mining text is too large."); }
    private static bool SplitSurrogate(string text, int offset) => offset > 0 && offset < text.Length && char.IsHighSurrogate(text[offset - 1]) && char.IsLowSurrogate(text[offset]);
    private static string Html(string text, Profile profile) => WebUtility.HtmlEncode(Bounded(text)).Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", profile.NewlineReplacement, StringComparison.Ordinal);
    private static string SafeHtml(string text) => Markup.Replace(Bounded(text), match =>
    {
        string tag = match.Value[1..^1].Trim(); bool close = tag.StartsWith('/');
        if (close) tag = tag[1..].TrimStart();
        string name = new(tag.TakeWhile(char.IsAsciiLetterOrDigit).ToArray());
        return SafeTags.Contains(name) ? "<" + (close ? "/" : "") + name.ToLowerInvariant() + ">" : "";
    });
    private static void AddField(Dictionary<string, string> fields, string name, string template)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 256 || template == null || template.Length > MaxText || !fields.TryAdd(name, template))
            throw new InvalidDataException("Memento has an invalid or duplicated Anki field.");
    }
    private static string Text(JsonElement value, string key, string fallback = "") => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() ?? fallback : fallback;
    private static string[] StringArray(JsonElement value, string key)
    {
        if (!value.TryGetProperty(key, out var array)) return Array.Empty<string>();
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() > 4096) throw new InvalidDataException("Memento string list is invalid.");
        return Strings(array);
    }
    private static string[] Strings(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > 32768) throw new InvalidDataException("AnkiConnect string list is invalid.");
        var result = new List<string>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String) throw new InvalidDataException("AnkiConnect list contains a non-string value.");
            result.Add(Bounded(item.GetString()));
        }
        return result.ToArray();
    }
    private static void ValidateEndpoint(Uri endpoint)
    {
        if (endpoint == null || !endpoint.IsAbsoluteUri || !endpoint.IsLoopback || endpoint.Scheme is not ("http" or "https") ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) || !string.IsNullOrEmpty(endpoint.Fragment) || endpoint.AbsolutePath != "/")
            throw new InvalidDataException("AnkiConnect must use a local loopback address with no credentials or path.");
    }
    private static void ValidateWordAudioUrl(Uri endpoint)
    {
        if (endpoint == null || !endpoint.IsAbsoluteUri || endpoint.Scheme != "https" || endpoint.Port != 443 ||
            endpoint.Host is not ("assets.languagepod101.com" or "cdn.innovativelanguage.com") ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Fragment))
            throw new InvalidDataException("JapanesePod101 pronunciation redirect is outside its known HTTPS audio hosts.");
    }
    private static bool ValidAudio(byte[] bytes, string extension)
    {
        if (bytes.Length < 12) return false;
        return extension switch
        {
            "wav" => bytes.AsSpan(0, 4).SequenceEqual("RIFF"u8) && bytes.AsSpan(8, 4).SequenceEqual("WAVE"u8),
            "ogg" => bytes.AsSpan(0, 4).SequenceEqual("OggS"u8),
            "mp3" => bytes.AsSpan(0, 3).SequenceEqual("ID3"u8) || bytes[0] == 255 && (bytes[1] & 0xe0) == 0xe0,
            _ => false
        };
    }
    private static async Task<byte[]> ReadBounded(HttpContent content, int maximum, CancellationToken cancellation)
    {
        if (content.Headers.ContentLength > maximum) throw new InvalidDataException("Network response exceeds its size limit.");
        await using var source = await content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var output = new MemoryStream(); byte[] buffer = new byte[32768]; int count;
        while ((count = await source.ReadAsync(buffer.AsMemory(), cancellation).ConfigureAwait(false)) > 0)
        { if (output.Length + count > maximum) throw new InvalidDataException("Network response exceeds its size limit."); output.Write(buffer, 0, count); }
        return output.ToArray();
    }
}
