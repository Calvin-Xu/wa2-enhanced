// SPDX-License-Identifier: MIT
// Lossless generated-cache formats. This does not affect original game assets.
using Godot;
using System;
using System.Buffers.Binary;

public static class EnhancedArtworkFormat
{
    public static bool IsSetting(string format) => format is "png" or "webp";
    public static string ReadSetting(Variant value) => value.VariantType == Variant.Type.String &&
        IsSetting(value.AsString()) ? value.AsString() : "webp";
    public static string KeySuffix(string format) => format == "webp" ? "|webp-lossless-v1" : "";

    public static bool Matches(byte[] data, string format, int width, int height)
    {
        if (width < 1 || height < 1 || data == null) return false;
        if (format == "png")
            return data.Length >= 33 && data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) &&
                data.AsSpan(12, 4).SequenceEqual("IHDR"u8) && data[24] == 8 && data[25] == 6 &&
                BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16, 4)) == width &&
                BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20, 4)) == height;
        if (format != "webp" || width > 16383 || height > 16383 || data.Length < 26 ||
            !data.AsSpan(0, 4).SequenceEqual("RIFF"u8) ||
            BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4, 4)) != data.Length - 8 ||
            !data.AsSpan(8, 8).SequenceEqual("WEBPVP8L"u8) || data[20] != 0x2f) return false;
        uint chunkLength = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(16, 4));
        if (chunkLength < 5 || (ulong)chunkLength + (chunkLength & 1) + 20 != (ulong)data.Length) return false;
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(21, 4));
        return bits >> 29 == 0 && (bits & 0x3fff) + 1 == width && ((bits >> 14) & 0x3fff) + 1 == height;
    }
}
