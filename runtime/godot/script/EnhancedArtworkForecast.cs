// SPDX-License-Identifier: MIT
// Inert read-ahead analysis only. This scanner performs no VM evaluation,
// resource loads or worker jobs; its caller decides whether to prefetch.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

/// <summary>
/// A bounded, physical-record look-ahead over one authenticated script snapshot.
/// Every result is a possible filename, not a prediction of branch reachability,
/// elapsed reading time, future colour state, or the final transformed RGBA hash.
/// It has no access to an interpreter or engine.
/// </summary>
public sealed class EnhancedArtworkForecast
{
    public sealed record Candidate(string Path, uint CallOffset, uint Function,
        int RecordsAhead, string Kind);
    public sealed record Forecast(ReadOnlyCollection<Candidate> Candidates,
        int RecordsScanned, int UnresolvedArtworkCalls, bool WindowExhausted,
        bool EndOfScript, string BnrSha256);

    public const int MaximumRecords = 8192, MaximumBytes = 256 * 1024, MaximumCandidates = 64;
    private readonly byte[] binary;
    private readonly uint[] boundaries;
    public string BnrSha256 { get; }

    /// <param name="bnr">Caller supplies bytes from the already verified script pair.</param>
    /// <param name="expectedSha256">The caller's frozen BnrSha256, not a new self-authority.</param>
    public EnhancedArtworkForecast(byte[] bnr, string expectedSha256)
    {
        if (bnr == null || bnr.Length > 16 * 1024 * 1024 || !HashShape(expectedSha256))
            throw new ArgumentException("Bounded authenticated BNR required");
        binary = (byte[])bnr.Clone();
        BnrSha256 = Convert.ToHexString(SHA256.HashData(binary)).ToLowerInvariant();
        if (BnrSha256 != expectedSha256) throw new InvalidDataException("Forecast BNR identity changed");
        var format = new CoreScriptFormat(binary);
        boundaries = format.Boundaries.OrderBy(value => value).ToArray();
    }

    /// <summary>
    /// Call on a copied cursor and a copied character-prefix map on the main thread.
    /// The current operand stack is deliberately unavailable: missing operands are
    /// UNKNOWN, never the VM's zero default. Branches/expressions lose knowledge.
    /// The scan visits stored records in byte order, including both stored branches;
    /// it does not execute jumps, calls, expressions, flags, RNG or Wa2Var.Get().
    /// </summary>
    public Forecast Scan(string component, uint cursor, int? observedTimeMode,
        IReadOnlyDictionary<int, string> characterPrefixes)
    {
        if (component is not ("base" or "special") || characterPrefixes == null)
            throw new ArgumentException("Known component and copied character map required");
        int start = Array.BinarySearch(boundaries, cursor);
        if (start < 0) throw new InvalidDataException("Forecast cursor is not a record boundary");
        // End is included by CoreScriptFormat and is a valid empty forecast.
        var results = new List<Candidate>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new List<int?>();
        int? timeMode = ValidTime(observedTimeMode) ? observedTimeMode : null;
        int scanned = 0, unresolved = 0, at = start;
        for (; at < boundaries.Length - 1; at++)
        {
            uint offset = boundaries[at], next = boundaries[at + 1];
            if (scanned == MaximumRecords || next - cursor > MaximumBytes || results.Count == MaximumCandidates)
                break;
            scanned++;
            uint kind = Word(offset);
            switch (kind)
            {
                case 1: case 2: case 3:
                    Push(null); // References and text indices are never resolved.
                    break;
                case 5:
                    Push(Word(offset + 4) == 3 ? unchecked((int)Word(offset + 8)) : null);
                    break;
                case 6:
                    // The observed sprite ids include two literal integers and
                    // integer addition (for example 105 + 1000). Fold only this
                    // exact pure suffix, matching CoreExpressions' unchecked
                    // Int32 semantics. Never resolve references, floats or state.
                    if (Word(offset + 4) == 16 && stack.Count >= 2 &&
                        stack[^2] is int left && stack[^1] is int right)
                    {
                        stack.RemoveRange(stack.Count - 2, 2);
                        Push(unchecked(left + right));
                    }
                    else stack.Clear();
                    break;
                case 0:
                    // Physical scanning includes alternate paths, but a join may
                    // have different operands/time mode. Forget both conservatively.
                    stack.Clear(); timeMode = null;
                    break;
                case 4:
                    uint function = Word(offset + 4);
                    CoreDeclaration declaration;
                    try { declaration = CoreDeclarations.Resolve(component, function); }
                    catch (NotSupportedException)
                    {
                        stack.Clear(); timeMode = null;
                        if (function is 146 or 147 or 148 or 154 or 155) unresolved++;
                        break;
                    }
                    var args = new int?[declaration.ArgumentTypes.Length];
                    for (int i = args.Length - 1; i >= 0; --i)
                    {
                        if (stack.Count == 0) continue;
                        args[i] = stack[^1]; stack.RemoveAt(stack.Count - 1);
                    }
                    // Preserve no prefix or computed return knowledge across calls.
                    stack.Clear(); Push(null);
                    if (function == 170)
                        timeMode = args.Length == 1 && ValidTime(args[0]) ? args[0] : null;
                    else if (function is 0 or 1 or 2)
                        timeMode = null; // Do not follow script replacement/call targets.
                    else if (function is 146 or 147 or 148 or 154 or 155)
                    {
                        string path = Artwork(function, args, timeMode, characterPrefixes);
                        if (path == null) unresolved++;
                        else if (names.Add(path)) results.Add(new Candidate(path, offset, function, scanned,
                            function is 154 or 155 ? "character" : function == 148 ? "cg" : "background"));
                    }
                    break;
            }
        }
        bool ended = at == boundaries.Length - 1;
        return new Forecast(results.AsReadOnly(), scanned, unresolved, !ended, ended, BnrSha256);

        void Push(int? value)
        {
            // A known suffix suffices; drop old knowledge rather than retain an
            // unbounded expression stack. Current declarations take far fewer args.
            if (stack.Count == 64) stack.RemoveAt(0);
            stack.Add(value);
        }
    }

    private static string Artwork(uint function, int?[] args, int? time,
        IReadOnlyDictionary<int, string> characters)
    {
        if (function is 154 or 155)
        {
            if (args.Length < 2 || args[0] is not int id || args[1] is not int number || number < 0 ||
                !characters.TryGetValue(id, out string prefix) || !SafePrefix(prefix)) return null;
            // Wa2Resource.GetChrImage uses this exact prefix + D6 resource shape.
            return prefix.ToLowerInvariant() + number.ToString("D6", CultureInfo.InvariantCulture) + ".tga";
        }
        if (args.Length < 3 || args[1] is not int major || args[2] is not int minor) return null;
        long combined = 10L * major + minor;
        // Overflow/negative ids are not guessed as resources (negative reuses the
        // currently displayed texture in RenderImage). H is an unimplemented
        // legacy handler, not evidence for an hNNNNNN prediction here.
        if (combined < 0 || combined > int.MaxValue) return null;
        if (function == 148) return "v" + combined.ToString("D6", CultureInfo.InvariantCulture) + ".tga";
        if (!ValidTime(time)) return null;
        return "b" + (combined / 10).ToString("D4", CultureInfo.InvariantCulture) +
            (combined % 10).ToString("D1", CultureInfo.InvariantCulture) +
            time.Value.ToString("D1", CultureInfo.InvariantCulture) + ".tga";
    }

    private uint Word(uint offset) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
        binary.AsSpan(checked((int)offset), 4));
    private static bool ValidTime(int? value) => value is >= 0 and <= 3;
    private static bool SafePrefix(string value) => value != null && value.Length is > 0 and <= 16 &&
        value.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '_');
    private static bool HashShape(string value) => value != null && value.Length == 64 &&
        value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
