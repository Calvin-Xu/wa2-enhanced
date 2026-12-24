// SPDX-License-Identifier: MIT
// A bounded immutable presentation input; the Godot adapter retains the small
// standalone legacy section probes without reopening production slot files.
using System;
using System.Buffers.Binary;
using System.IO;

public sealed class SceneSaveReader : IDisposable
{
    internal const ulong MinimumSlotBytes = 0x1b438;
    internal const ulong MaximumSlotBytes = 64 * 1024 * 1024;
    internal const int TimestampBytes = 32;
    internal const int ThumbnailBytes = 256 * 144 * 3;
    internal const int PreviewBytes = TimestampBytes + ThumbnailBytes + 8 + 16 + 1024;

    internal static bool HasSlotExtent(Godot.FileAccess file) =>
        file != null && file.GetLength() is >= MinimumSlotBytes and <= MaximumSlotBytes;

    internal static bool TryPreviewDate(ReadOnlySpan<byte> bytes, out DateTime date)
    {
        date = default;
        if (bytes.Length < TimestampBytes) return false;
        int weekday = BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]);
        if (weekday is < 0 or > 6) return false;
        try
        {
            date = new DateTime(BinaryPrimitives.ReadInt32LittleEndian(bytes),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[16..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[20..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[24..]),
                BinaryPrimitives.ReadInt32LittleEndian(bytes[28..]));
            return true;
        }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    internal static byte[] ReadPreview(Godot.FileAccess file)
    {
        if (!HasSlotExtent(file)) return null;
        byte[] prefix = file.GetBuffer(PreviewBytes);
        return prefix.Length == PreviewBytes ? prefix : null;
    }

    private readonly byte[] bytes;
    private readonly Godot.FileAccess legacy;
    private ulong position;
    internal SceneSaveReader(byte[] source){bytes=source??throw new InvalidDataException("Missing presentation input");}
    public SceneSaveReader(Godot.FileAccess source){legacy=source??throw new InvalidDataException("Missing section input");}
    public ulong GetPosition()=>legacy?.GetPosition()??position;
    public ulong GetLength()=>legacy?.GetLength()??(ulong)bytes.Length;
    public void Seek(ulong value)
    {
        if(value>GetLength())throw new InvalidDataException("Presentation cursor exceeds input");
        if(legacy!=null)legacy.Seek(value);else position=value;
    }
    public byte[] GetBuffer(long count)
    {
        ulong length=GetLength(), at=GetPosition();
        if(count<0||at>length||(ulong)count>length-at||count>int.MaxValue)
            throw new InvalidDataException("Truncated presentation field");
        if(legacy!=null){var result=legacy.GetBuffer(count);if(result.Length!=count)throw new EndOfStreamException();return result;}
        var data=bytes.AsSpan((int)position,(int)count).ToArray();position+=(ulong)count;return data;
    }
    public uint Get32()=>System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(GetBuffer(4));
    public byte Get8()=>GetBuffer(1)[0];
    public float GetFloat()=>BitConverter.Int32BitsToSingle(unchecked((int)Get32()));
    public void Close(){} // This reader does not own a supplied legacy handle.
    public void Dispose(){}
}

// Shares the exact little-endian presentation format between a normal slot
// write and the private recovery buffer. The caller retains any file handle.
internal sealed class SceneSaveWriter : IDisposable
{
    private readonly Godot.FileAccess file;
    private readonly MemoryStream memory;
    private readonly BinaryWriter writer;

    internal SceneSaveWriter(Godot.FileAccess file) =>
        this.file = file ?? throw new ArgumentNullException(nameof(file));

    internal SceneSaveWriter()
    {
        memory = new MemoryStream();
        writer = new BinaryWriter(memory);
    }

    internal bool IsMemoryBacked => memory != null;
    internal ulong GetPosition() => file?.GetPosition() ?? (ulong)memory.Position;

    private void CheckCapacity(int bytes)
    {
        if ((ulong)memory.Position + (ulong)bytes > SceneSaveReader.MaximumSlotBytes)
            throw new InvalidDataException("Recovery presentation exceeds the slot budget");
    }

    internal void Store8(byte value)
    {
        if (file != null) { file.Store8(value); return; }
        CheckCapacity(1);
        writer.Write(value);
    }

    internal void Store32(uint value)
    {
        if (file != null) { file.Store32(value); return; }
        CheckCapacity(4);
        writer.Write(value);
    }

    internal void StoreFloat(float value)
    {
        if (file != null) { file.StoreFloat(value); return; }
        CheckCapacity(4);
        writer.Write(value);
    }

    internal void StoreBuffer(byte[] bytes)
    {
        if (file != null) { file.StoreBuffer(bytes); return; }
        CheckCapacity(bytes.Length);
        writer.Write(bytes);
    }

    internal byte[] ToArray() => memory?.ToArray() ??
        throw new InvalidOperationException("No in-memory presentation");

    public void Dispose() => writer?.Dispose();
}
