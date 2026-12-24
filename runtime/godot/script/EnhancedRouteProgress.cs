// SPDX-License-Identifier: MIT
// Pure bounded SYS merge. The caller owns receipt authentication and atomic I/O.
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;

public static class EnhancedRouteProgress
{
    public const int SystemLength = 0x26a000;
    public const int ReadEnd = 0x80000;
    public const int CgStart = 0x80000;
    public const int CgCount = 1_000_000;
    public const int SystemOffset = 0x268480;
    public const int SystemCount = 1024;
    public const int MaximumSystemWrites = 100_000;

    // Mirrors the worker receipt without depending on Godot or the worker type.
    public sealed class SystemWrite
    {
        public int Sequence { get; set; }
        public int Index { get; set; }
        public int Before { get; set; }
        public int Value { get; set; }
        public string Origin { get; set; } = "";
        public string Script { get; set; } = "";
        public uint Cursor { get; set; }
        public uint? Function { get; set; }
        public string ChoiceSiteId { get; set; }
    }
    public sealed class Result
    {
        public byte[] Bytes { get; internal set; }
        public int ReadBitsAdded { get; internal set; }
        public int CgEntriesAdded { get; internal set; }
        public int SystemFlagsAdded { get; internal set; }
        public int PrerequisitesAdded { get; internal set; }
        public int ChoiceBitsAdded { get; internal set; }
        public int IgnoredSystemWrites { get; internal set; }
        public int ObservedSystemWrites { get; internal set; }
    }

    // Categories are grounded in vita_progress_publish.py, the original title
    // flag inventory, IC/Coda history contracts and the EE static story plans.
    // This is a whitelist, never a blanket OR of the 1024 integer cells.
    private static readonly HashSet<int> BaseProgress = new()
    { 0, 1, 3, 4, 5, 10, 11, 20, 21, 22, 23, 24, 25, 30, 31, 32, 33, 80 };
    private static readonly HashSet<int> SpecialProgress = new() { 10, 11, 12, 13, 14, 15 };
    public static bool IsProgressFlag(string component, int index)
    {
        CheckComponent(component);
        // Engine music IDs use 100+ID; initialized movie cleanup uses 200+ID.
        // Original Base scene replay rows occupy 300..322.
        return index is >= 100 and < 300 ||
            component == "base" && (BaseProgress.Contains(index) || index is >= 300 and <= 322) ||
            component == "special" && SpecialProgress.Contains(index);
    }

    // before is the private SYS copy BEFORE initial history writes. All numeric
    // writes, including history and ignored scratch values, must form one exact
    // ordered chain to after. The caller authenticates those bytes and receipt
    // against its successfully closed isolated process before calling Merge.
    // No file is opened here, and input arrays are never modified.
    public static Result Merge(string component, byte[] live, byte[] before, byte[] after,
        IReadOnlyList<SystemWrite> writes, IReadOnlyDictionary<int, int> prerequisites = null)
    {
        CheckComponent(component);
        CheckExtent(live); CheckExtent(before); CheckExtent(after);
        if (writes == null || writes.Count > MaximumSystemWrites)
            throw new InvalidDataException("Route progress write budget");
        prerequisites ??= new Dictionary<int, int>();
        // Only this currently registered route prerequisite is publishable.
        // A historical projected bank, SYS99, or a branch scratch clear is not.
        if (prerequisites.Count > 1 || prerequisites.Any(p => component != "base" || p.Key != 1 || p.Value != 1))
            throw new InvalidDataException("Unregistered route prerequisite");

        var flags = new int[SystemCount];
        for (int i = 0; i < flags.Length; i++) flags[i] = Read(before, i);
        var earned = new HashSet<int>();
        var history = new HashSet<int>();
        var choiceBits = new int[SystemCount];
        var result = new Result { ObservedSystemWrites = writes.Count };
        bool ordinaryWriteSeen = false;
        for (int sequence = 0; sequence < writes.Count; sequence++)
        {
            var write = writes[sequence];
            if (write == null || write.Sequence != sequence || write.Index < 0 || write.Index >= SystemCount ||
                flags[write.Index] != write.Before)
                throw new InvalidDataException("Route progress numeric write chain");
            if (write.Origin == "history")
            {
                if (ordinaryWriteSeen || !prerequisites.TryGetValue(write.Index, out int expected) ||
                    expected != write.Value || !history.Add(write.Index))
                    throw new InvalidDataException("Route progress history write differs from exact prerequisites");
            }
            else if (write.Origin == "choice")
            {
                ordinaryWriteSeen = true;
                if (write.Index is < 900 or >= 1024 || write.Function != 209 ||
                    write.Before is < 0 or > 7 || write.Value is < 0 or > 7 ||
                    (write.Value | write.Before) != write.Value || string.IsNullOrEmpty(write.Script) ||
                    write.Cursor < 8 || write.ChoiceSiteId != write.Script + ":" + (write.Cursor - 8))
                    throw new InvalidDataException("Route progress choice write identity");
                int added = write.Value & ~write.Before;
                if (added != 0 && (added & (added - 1)) != 0)
                    throw new InvalidDataException("Route choice write adds multiple answers");
                choiceBits[write.Index] |= added;
            }
            else if (write.Origin == "script")
            {
                ordinaryWriteSeen = true;
                // Media writes can occur from their asynchronous owner after
                // the originating command has returned. Their authenticated
                // engine observation plus the bounded ID bank is the evidence.
                bool media = write.Index is >= 100 and < 300;
                if (IsProgressFlag(component, write.Index) && write.Value == 1 &&
                    (media || write.Function == 199)) earned.Add(write.Index);
                else result.IgnoredSystemWrites++;
            }
            else throw new InvalidDataException("Route progress unknown write origin");
            flags[write.Index] = write.Value;
        }
        if (history.Count != prerequisites.Count)
            throw new InvalidDataException("Route progress prerequisite writes missing");
        for (int i = 0; i < flags.Length; i++)
            if (flags[i] != Read(after, i)) throw new InvalidDataException("Unreported route progress SYS assignment");
        // No private settings/unknown bytes can be smuggled through a SYS merge.
        for (int i = CgStart + CgCount; i < SystemOffset; i++)
            if (before[i] != after[i]) throw new InvalidDataException("Route progress changed reserved SYS bytes");
        for (int i = SystemOffset + 4 * SystemCount; i < SystemLength; i++)
            if (before[i] != after[i]) throw new InvalidDataException("Route progress changed trailing SYS bytes");

        byte[] merged = (byte[])live.Clone();
        for (int i = 0; i < ReadEnd; i++)
        {
            if ((before[i] | after[i]) != after[i]) throw new InvalidDataException("Route read history was cleared");
            byte delta = (byte)(after[i] & ~before[i]);
            result.ReadBitsAdded += BitOperations.PopCount((uint)(delta & ~merged[i]));
            merged[i] |= delta;
        }
        for (int i = CgStart; i < CgStart + CgCount; i++)
        {
            if (before[i] == after[i]) continue;
            if (before[i] > 1 || after[i] > 1) throw new InvalidDataException("Route CG assignment is not Boolean");
            if (after[i] == 1 && merged[i] == 0) { merged[i] = 1; result.CgEntriesAdded++; }
        }
        foreach (int index in earned)
        {
            // An observed grant which was subsequently cleared is not a final
            // unlock. Existing live values are retained, even when noncanonical.
            if (flags[index] == 1 && Read(merged, index) == 0)
            { Write(merged, index, 1); result.SystemFlagsAdded++; }
        }
        foreach (var requirement in prerequisites)
        {
            if (flags[requirement.Key] != requirement.Value)
                throw new InvalidDataException("Route prerequisite was not retained at arrival");
            if (Read(merged, requirement.Key) == 0)
            { Write(merged, requirement.Key, requirement.Value); result.PrerequisitesAdded++; }
        }
        for (int index = 900; index < SystemCount; index++)
        {
            int delta = choiceBits[index];
            if (delta == 0) continue;
            int previous = Read(merged, index);
            result.ChoiceBitsAdded += BitOperations.PopCount((uint)(delta & ~previous));
            Write(merged, index, previous | delta);
        }
        result.Bytes = merged;
        return result;
    }

    private static void CheckComponent(string component)
    {
        if (component is not ("base" or "special")) throw new InvalidDataException("Route progress component");
    }
    private static void CheckExtent(byte[] bytes)
    {
        if (bytes == null || bytes.Length != SystemLength) throw new InvalidDataException("Route progress exact SYS extent");
    }
    private static int Read(byte[] bytes, int index) => BinaryPrimitives.ReadInt32LittleEndian(
        bytes.AsSpan(SystemOffset + 4 * index, 4));
    private static void Write(byte[] bytes, int index, int value) => BinaryPrimitives.WriteInt32LittleEndian(
        bytes.AsSpan(SystemOffset + 4 * index, 4), value);
}
