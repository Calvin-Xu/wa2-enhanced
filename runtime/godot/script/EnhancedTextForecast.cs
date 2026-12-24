// SPDX-License-Identifier: MIT
// Bounded, inert text preparation over the active authenticated script pair.
using System;
using System.Collections.Generic;
using System.IO;

public sealed class EnhancedTextForecast
{
    public sealed record Candidate(uint RecordOffset, int TextIndex, JapaneseTextSource Source);
    public sealed record Forecast(Candidate[] Candidates, int RecordsScanned, uint EndCursor);
    public const int MaximumRecords = 1024, MaximumBytes = 32 * 1024;
    public const int MaximumCandidates = 16, MaximumSourceUnits = 1024, MaximumTotalUnits = 4096;
    private readonly byte[] binary;
    private readonly CoreScriptFormat format;
    private readonly JapaneseTextSource[] texts;

    // Only Wa2Script supplies its already verified, privately owned binary.
    // LoadBnr replaces that buffer; it never mutates it. Keep the old snapshot
    // coherent without archive I/O, a second hash or another whole-script copy.
    internal EnhancedTextForecast(byte[] binary, CoreScriptFormat format, List<JapaneseTextSource> sources)
    {
        if (binary == null || format == null || sources == null || binary.Length != format.Length ||
            binary.Length > 16 * 1024 * 1024 || sources.Count > 100000)
            throw new InvalidDataException("Bounded authenticated text snapshot required");
        this.binary = binary;
        this.format = format;
        texts = sources.ToArray(); // Immutable text values; do not retain the mutable list.
    }

    // Physical record order is deliberately not claimed as execution order.
    // A literal can occur in an untaken branch or be used for something other
    // than dialogue. Preparing its glyphs has no interpreter/scene side effects.
    // No variable, expression, jump, call, RNG, save or current operand is read.
    public Forecast Scan(uint cursor)
    {
        format.ValidateCursor(cursor);
        uint start = cursor;
        int records = 0, units = 0;
        var candidates = new List<Candidate>();
        var seen = new HashSet<int>();
        while (cursor < format.Length && records < MaximumRecords && candidates.Count < MaximumCandidates)
        {
            uint end = RecordEnd(cursor);
            if (end - start > MaximumBytes) break;
            records++;
            if (Word(cursor) == 3)
            {
                int index = unchecked((int)Word(cursor + 4));
                if (index >= 0 && index < texts.Length && seen.Add(index) && texts[index] is JapaneseTextSource source &&
                    source.Count is > 0 and <= MaximumSourceUnits)
                {
                    if (units + source.Count > MaximumTotalUnits) break;
                    candidates.Add(new Candidate(cursor, index, source));
                    units += source.Count;
                }
            }
            cursor = end;
        }
        return new Forecast(candidates.ToArray(), records, cursor);
    }

    private uint Word(uint at)
    {
        if (at > format.Length - 4) throw new InvalidDataException("Truncated text forecast record");
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(binary.AsSpan((int)at, 4));
    }
    private uint RecordEnd(uint at)
    {
        uint kind = Word(at), bytes;
        if (kind is 1 or 2 or 3 or 4 or 6) bytes = 8;
        else if (kind == 5) bytes = 12;
        else if (kind == 0)
        {
            uint control = Word(at + 4);
            if (control == 7)
            {
                uint count = Word(at + 8);
                if (count > 64) throw new InvalidDataException("Text forecast switch width");
                bytes = 16 + 8 * count;
            }
            else bytes = control switch
            {
                0 or 1 or 4 or 8 or 10 or 13 or 14 or 15 or 16 => 8,
                2 => 16, 3 or 6 or 12 => 12, 5 => 24,
                _ => throw new InvalidDataException("Unknown text forecast control")
            };
        }
        else throw new InvalidDataException("Unknown text forecast record");
        uint end = checked(at + bytes);
        if (end > format.Length || !format.Boundaries.Contains(end))
            throw new InvalidDataException("Text forecast record boundary changed");
        return end;
    }
}
