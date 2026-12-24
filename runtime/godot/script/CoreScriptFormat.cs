// SPDX-License-Identifier: MIT
// Independently authored bounded parser for the measured LSCR structure.
using System;
using System.Collections.Generic;
using System.IO;

public sealed class CoreScriptFormat
{
    public readonly Dictionary<int, uint> Labels = new();
    public readonly HashSet<uint> Boundaries = new();
    public readonly uint Length;

    public CoreScriptFormat(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 12 || bytes.Length > 16 * 1024 * 1024 || (bytes.Length & 3) != 0)
            throw new InvalidDataException("LSCR size or alignment");
        Length = (uint)bytes.Length;
        uint position = 0;
        uint Word()
        {
            if (position > Length - 4) throw new InvalidDataException("Truncated LSCR record");
            uint result = BitConverter.ToUInt32(bytes, (int)position);
            position += 4;
            return result;
        }
        if (Word() != 0x5243534c) throw new InvalidDataException("LSCR signature");
        uint start = Word(), count = Word();
        if (count > (Length - 12) / 8 || start != 12 + count * 8)
            throw new InvalidDataException("LSCR header length");
        for (int i = 0; i < count; i++)
            if (!Labels.TryAdd(unchecked((int)Word()), Word()))
                throw new InvalidDataException("Duplicate LSCR label");
        var targets = new List<uint>();
        while (position < Length)
        {
            Boundaries.Add(position);
            uint kind = Word();
            switch (kind)
            {
                case 1: case 2: case 3: case 4: case 6: Word(); break;
                case 5:
                    uint type = Word();
                    if (type != 3 && type != 4) throw new InvalidDataException("Immediate type outside pinned stored corpus");
                    Word(); break;
                case 0:
                    uint control = Word();
                    if (control == 7)
                    {
                        uint entries = Word();
                        if (entries > 64) throw new InvalidDataException("LSCR switch width");
                        for (int i = 0; i < entries; i++) { targets.Add(Word()); Word(); }
                        targets.Add(Word());
                    }
                    else
                    {
                        int extra = control switch
                        {
                            0 or 1 or 4 or 8 or 10 or 13 or 14 or 15 or 16 => 0,
                            2 => 2, 3 or 6 or 12 => 1, 5 => 4,
                            _ => throw new InvalidDataException("Control outside pinned stored corpus")
                        };
                        for (int i = 0; i < extra; i++) targets.Add(Word());
                    }
                    break;
                default: throw new InvalidDataException("Unknown LSCR record class");
            }
        }
        Boundaries.Add(Length);
        foreach (uint offset in Labels.Values)
            if (!Boundaries.Contains(offset)) throw new InvalidDataException("LSCR label is not a record boundary");
        foreach (uint offset in targets)
            if (offset != 0 && !Boundaries.Contains(offset)) throw new InvalidDataException("LSCR target is not a record boundary");
    }

    // A prepared load already authenticated and parsed this resource. Give its
    // temporary presentation frame independent mutable lookup containers.
    private CoreScriptFormat(CoreScriptFormat source)
    {
        if (source == null) throw new ArgumentNullException(nameof(source));
        Length = source.Length;
        Labels = new Dictionary<int, uint>(source.Labels);
        Boundaries = new HashSet<uint>(source.Boundaries);
    }
    internal CoreScriptFormat CopyForPresentation() => new(this);

    public void ValidateCursor(uint cursor)
    {
        if (!Boundaries.Contains(cursor)) throw new InvalidDataException("Invalid interpreter cursor");
    }
}
