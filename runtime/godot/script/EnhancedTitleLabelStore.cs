// SPDX-License-Identifier: MIT
// Optional persistent completed title labels. All I/O belongs on worker threads.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

public static class EnhancedTitleLabelStore
{
    private const string MarkerName = ".wa2-generated-title-labels-v1";
    private const string Marker = "WA2 generated title RGBA pairs v1\n";
    private const int HeaderSize = 96;
    private const int MaximumFileBytes = 32 << 20;
    private const int MaximumWidth = 6400, MaximumHeight = 640;
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WA2TITLE");
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, int> Epochs = new(StringComparer.Ordinal);
    public readonly record struct Key(string Identity, int Width, int Height);
    public sealed record Pixels(byte[] Normal, byte[] Selected);
    public sealed record Context(string GlyphDirectory, string Directory, int Epoch);

    // Capturing a context does no I/O. It can be associated with a font cache epoch.
    public static Context CreateContext(string glyphDirectory)
    {
        string root = Path.GetFullPath(glyphDirectory);
        string directory = Path.Combine(root, "titles");
        return new Context(root, directory, Epochs.GetValueOrDefault(directory));
    }
    public static bool Valid(Key key)
    {
        if (key.Identity == null || key.Identity.Length != 64 || key.Width is < 1 or > MaximumWidth ||
            key.Height is < 1 or > MaximumHeight) return false;
        foreach (char value in key.Identity)
            if (!(value is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }
    private static void ValidateContext(Context context)
    {
        if (context == null || !Path.IsPathFullyQualified(context.GlyphDirectory) ||
            context.GlyphDirectory != Path.GetFullPath(context.GlyphDirectory) ||
            context.Directory != Path.Combine(context.GlyphDirectory, "titles"))
            throw new ArgumentException("Invalid title cache context");
    }
    public static string PathFor(Context context, Key key)
    {
        ValidateContext(context);
        if (!Valid(key)) throw new ArgumentException("Invalid title cache key");
        // Dimensions belong to the key even if a caller accidentally reuses its recipe hash.
        byte[] composite = SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"wa2-title-rgba-v1|{key.Identity}|{key.Width}|{key.Height}")));
        return Path.Combine(context.Directory, Convert.ToHexString(composite).ToLowerInvariant() + ".w2t");
    }
    private static bool AdmitParent(Context context, bool create)
    {
        ValidateContext(context);
        // Never take the glyph gate while holding the title gate. Mark the root
        // before creating a child, since an unmarked nonempty root is refused.
        return EnhancedGlyphStore.EnsureDirectory(context.GlyphDirectory, create);
    }
    private static bool CheckStore(string directory, bool create)
    {
        for (var at = new DirectoryInfo(directory); at != null; at = at.Parent)
            if (at.LinkTarget != null) throw new IOException("Title cache uses a linked directory");
        if (!Directory.Exists(directory))
        {
            if (!create) return false;
            Directory.CreateDirectory(directory);
        }
        string marker = Path.Combine(directory, MarkerName);
        if (!File.Exists(marker))
        {
            if (!create) return false;
            using (var entries = Directory.EnumerateFileSystemEntries(directory).GetEnumerator())
                if (entries.MoveNext()) throw new IOException("Unrecognized title cache contents");
            try
            {
                using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                file.Write(Encoding.UTF8.GetBytes(Marker));
            }
            catch (IOException) when (File.Exists(marker)) { }
        }
        var info = new FileInfo(marker);
        if (info.LinkTarget != null || info.Length != Encoding.UTF8.GetByteCount(Marker) || File.ReadAllText(marker) != Marker)
            throw new IOException("Title cache marker is invalid");
        return true;
    }

    public static bool TryRead(Context context, Key key, out Pixels pixels)
    {
        pixels = null;
        try
        {
            string path = PathFor(context, key);
            if (!AdmitParent(context, false)) return false;
            lock (Gate)
            {
                if (context.Epoch != Epochs.GetValueOrDefault(context.Directory) || !CheckStore(context.Directory, false)) return false;
                return ReadFile(path, key, out pixels);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    private static bool ReadFile(string path, Key key, out Pixels pixels)
    {
        pixels = null;
        try { return ReadFileCore(path, key, out pixels); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    private static bool ReadFileCore(string path, Key key, out Pixels pixels)
    {
        pixels = null;
        if (!Valid(key)) return false;
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Length < HeaderSize || info.Length > MaximumFileBytes) return false;
        byte[] bytes;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (file.Length < HeaderSize || file.Length > MaximumFileBytes) return false;
            bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
            if (file.ReadByte() != -1) return false;
        }
        if (bytes.LongLength != info.Length || !bytes.AsSpan(0, 8).SequenceEqual(Magic)) return false;
        using var reader = new BinaryReader(new MemoryStream(bytes, false));
        reader.ReadBytes(8);
        int version = reader.ReadInt32(), width = reader.ReadInt32(), height = reader.ReadInt32();
        int codec = reader.ReadInt32(), rawLength = reader.ReadInt32(), payloadLength = reader.ReadInt32();
        byte[] identity = reader.ReadBytes(32), rawHash = reader.ReadBytes(32);
        int expected = checked(key.Width * key.Height * 8);
        if (version != 1 || width != key.Width || height != key.Height || codec is not (0 or 1) || rawLength != expected ||
            payloadLength < 1 || payloadLength != bytes.Length - HeaderSize ||
            !identity.AsSpan().SequenceEqual(Convert.FromHexString(key.Identity))) return false;
        byte[] raw = new byte[rawLength];
        if (codec == 0)
        {
            if (payloadLength != rawLength) return false;
            bytes.AsSpan(HeaderSize).CopyTo(raw);
        }
        else
        {
            using var packed = new MemoryStream(bytes, HeaderSize, payloadLength, false);
            using var deflate = new DeflateStream(packed, CompressionMode.Decompress);
            int at = 0;
            while (at < raw.Length) { int count = deflate.Read(raw, at, raw.Length - at); if (count == 0) return false; at += count; }
            if (deflate.ReadByte() != -1) return false;
        }
        if (!SHA256.HashData(raw).AsSpan().SequenceEqual(rawHash)) return false;
        int half = raw.Length / 2;
        pixels = new Pixels(raw.AsSpan(0, half).ToArray(), raw.AsSpan(half).ToArray());
        return true;
    }

    // Completed normal/selected premultiplied RGBA bytes are stored unchanged.
    // A pair is published atomically; neither state is independently visible.
    public static long Write(Context context, Key key, Pixels pixels)
    {
        string path = PathFor(context, key);
        int length = checked(key.Width * key.Height * 4);
        if (pixels?.Normal?.Length != length || pixels.Selected?.Length != length)
            throw new InvalidDataException("Title cache RGBA extent mismatch");
        byte[] raw = new byte[length * 2]; pixels.Normal.CopyTo(raw, 0); pixels.Selected.CopyTo(raw, length);
        byte[] compressed;
        using (var packed = new MemoryStream())
        {
            using (var deflate = new DeflateStream(packed, CompressionLevel.Fastest, true)) deflate.Write(raw);
            compressed = packed.ToArray();
        }
        bool useCompressed = compressed.Length < raw.Length;
        byte[] payload = useCompressed ? compressed : raw;
        using var encoded = new MemoryStream(HeaderSize + payload.Length);
        using (var writer = new BinaryWriter(encoded, Encoding.UTF8, true))
        {
            writer.Write(Magic); writer.Write(1); writer.Write(key.Width); writer.Write(key.Height);
            writer.Write(useCompressed ? 1 : 0); writer.Write(raw.Length); writer.Write(payload.Length);
            writer.Write(Convert.FromHexString(key.Identity)); writer.Write(SHA256.HashData(raw)); writer.Write(payload);
        }
        byte[] bytes = encoded.ToArray();
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("Title cache object exceeds its bound");
        AdmitParent(context, true);
        lock (Gate)
        {
            if (context.Epoch != Epochs.GetValueOrDefault(context.Directory))
                throw new IOException("Title cache write was retired by invalidation");
            CheckStore(context.Directory, true);
            if (ReadFile(path, key, out Pixels prior))
            {
                if (!Equal(prior, pixels)) throw new InvalidDataException("Title cache identity produced different pixels");
                return 0;
            }
            if (File.Exists(path))
            {
                if (new FileInfo(path).LinkTarget != null) throw new IOException("Linked title cache object");
                File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
            }
            string temporary = path + ".pending-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { file.Write(bytes); file.Flush(); }
                if (!ReadFile(temporary, key, out Pixels roundTrip) || !Equal(roundTrip, pixels))
                    throw new InvalidDataException("Title cache round-trip changed pixels");
                try { File.Move(temporary, path, false); }
                catch (IOException) when (ReadFile(path, key, out Pixels raced) && Equal(raced, pixels)) { return 0; }
                return bytes.Length;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    private static bool Equal(Pixels left, Pixels right) =>
        left.Normal.AsSpan().SequenceEqual(right.Normal) && left.Selected.AsSpan().SequenceEqual(right.Selected);
    private static bool RecognizedObject(Context context, string path, FileInfo info)
    {
        try
        {
            if (info.Name.Length != 68 || !info.Name.EndsWith(".w2t", StringComparison.Ordinal) || info.LinkTarget != null ||
                info.Length < HeaderSize || info.Length > MaximumFileBytes) return false;
            byte[] header = new byte[HeaderSize];
            using (var file = info.OpenRead()) file.ReadExactly(header);
            if (!header.AsSpan(0, 8).SequenceEqual(Magic)) return false;
            using var reader = new BinaryReader(new MemoryStream(header, false));
            reader.ReadBytes(8);
            if (reader.ReadInt32() != 1) return false;
            int width = reader.ReadInt32(), height = reader.ReadInt32();
            var key = new Key(Convert.ToHexString(header.AsSpan(32, 32)).ToLowerInvariant(), width, height);
            return Valid(key) && PathFor(context, key) == path && ReadFile(path, key, out _);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    internal static EnhancedGlyphStore.Usage ReadUsage(string glyphDirectory)
    {
        Context context = CreateContext(glyphDirectory);
        if (!AdmitParent(context, false)) return new(0, 0);
        lock (Gate) if (!CheckStore(context.Directory, false)) return new(0, 0);
        int files = 0; long bytes = 0;
        try
        {
            foreach (string path in Directory.EnumerateFiles(context.Directory))
            {
                var info = new FileInfo(path);
                if (!RecognizedObject(context, path, info)) continue;
                files++; bytes += info.Length;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(files, bytes);
    }
    internal static EnhancedGlyphStore.Usage Clear(string glyphDirectory)
    {
        Context context = CreateContext(glyphDirectory);
        bool parentExists = AdmitParent(context, false);
        lock (Gate)
        {
            Epochs[context.Directory] = checked(Epochs.GetValueOrDefault(context.Directory) + 1);
            if (!parentExists || !CheckStore(context.Directory, false)) return new(0, 0);
            int files = 0; long bytes = 0;
            foreach (string path in Directory.EnumerateFiles(context.Directory))
            {
                var info = new FileInfo(path);
                // Unknown files and malformed/quarantined evidence are retained.
                if (!RecognizedObject(context, path, info)) continue;
                files++; bytes += info.Length; File.Delete(path);
            }
            return new(files, bytes);
        }
    }
}
