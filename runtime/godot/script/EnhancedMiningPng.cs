// SPDX-License-Identifier: MIT
// Lossless, bounded PNG encoding for completed-frame mining screenshots only.
using Godot;
using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;

internal static class EnhancedMiningPng
{
    private const int WidthLimit = 1280, HeightLimit = 720, ByteLimit = 4 << 20;
    private static readonly uint[] CrcTable = MakeCrcTable();

    internal static byte[] Encode(Image image)
    {
        ArgumentNullException.ThrowIfNull(image);
        int width = image.GetWidth(), height = image.GetHeight();
        Image.Format format = image.GetFormat();
        if (width <= 0 || width > WidthLimit || height <= 0 || height > HeightLimit ||
            image.HasMipmaps() || format is not (Image.Format.Rgb8 or Image.Format.Rgba8))
            return image.SavePngToBuffer();
        int channels = format == Image.Format.Rgba8 ? 4 : 3;
        int stride = checked(width * channels), rawLength = checked(stride * height);
        if (image.GetDataSize() != rawLength) return image.SavePngToBuffer();
        byte[] pixels = image.GetData();
        if (pixels.Length != rawLength) return image.SavePngToBuffer();

        using var output = new BoundedStream(Math.Min(checked(rawLength + height + 1024), ByteLimit));
        output.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(header, (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)height);
        header[8] = 8; header[9] = channels == 4 ? (byte)6 : (byte)2;
        header[10] = 0; header[11] = 0; header[12] = 0;
        WriteChunk(output, "IHDR"u8, header);

        int idatOffset = checked((int)output.Position);
        WriteUInt32(output, 0); // Filled after the one independent zlib stream closes.
        output.Write("IDAT"u8);
        int compressedStart = checked((int)output.Position);
        byte[] row = new byte[checked(stride + 1)];
        row[0] = 1; // PNG Sub: predictor is the previous pixel's same channel.
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                int start = checked(y * stride);
                for (int x = 0; x < stride; x++)
                    row[x + 1] = unchecked((byte)(pixels[start + x] - (x < channels ? 0 : pixels[start + x - channels])));
                zlib.Write(row);
            }
        }
        int compressedLength = checked((int)output.Position - compressedStart);
        byte[] buffer = output.GetBuffer();
        BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(idatOffset, 4), (uint)compressedLength);
        WriteUInt32(output, Crc(buffer.AsSpan(idatOffset + 4, checked(compressedLength + 4))));
        WriteChunk(output, "IEND"u8, ReadOnlySpan<byte>.Empty);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        if (type.Length != 4) throw new InvalidDataException("mining_png_chunk_type");
        WriteUInt32(output, (uint)data.Length);
        output.Write(type); output.Write(data);
        uint crc = UpdateCrc(0xffffffff, type);
        WriteUInt32(output, ~UpdateCrc(crc, data));
    }
    private static void WriteUInt32(Stream output, uint value)
    {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value); output.Write(bytes);
    }
    private static uint Crc(ReadOnlySpan<byte> bytes) => ~UpdateCrc(0xffffffff, bytes);
    private static uint UpdateCrc(uint crc, ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes) crc = CrcTable[(byte)(crc ^ value)] ^ (crc >> 8);
        return crc;
    }
    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            uint value = index;
            for (int bit = 0; bit < 8; bit++) value = (value & 1) != 0 ? 0xedb88320 ^ (value >> 1) : value >> 1;
            table[index] = value;
        }
        return table;
    }

    private sealed class BoundedStream : MemoryStream
    {
        internal BoundedStream(int capacity) : base(capacity) { }
        private void Check(int count)
        {
            if (count < 0 || Position < 0 || Position > ByteLimit - count)
                throw new InvalidDataException("mining_png_output_extent");
        }
        public override void Write(byte[] buffer, int offset, int count)
        { Check(count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer)
        { Check(buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value)
        { Check(1); base.WriteByte(value); }
    }
}
