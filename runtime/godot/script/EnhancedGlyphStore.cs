// SPDX-License-Identifier: MIT
// Private generated glyph masks. Every method doing file I/O runs off the scene thread.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

public static class EnhancedGlyphStore
{
    public const string BodyFontHash = "3315d9424f3da3f942f6b752aa3b0882af5aacccd7c5e598ea60f4d8617839a4";
    public const string RubyFontHash = "f5587739628c4d8eba3f21343bc9260487efa15527ae8b16db8140ad82d87410";
    public const string CustomFontHash = "c30f9f2622f88670ee690353ce947eff4fef7b31890f7717ddb063a85dbe3b5a";
    public static bool UsesCustomBracket(int codepoint, bool ruby) => !ruby && codepoint is (0x300e or 0x300f);
    // Bump whenever coverage origins, source rasterization, filtering or reduction changes.
    public const string Policy = "seurat-coverage-113over4-85over8-bag-v3-round-area-alpha8";
    private const string MarkerName = ".wa2-generated-glyphs-v1";
    private const string Marker = "WA2 generated glyph opacity pairs v1\n";
    private const int HeaderSize = 104;
    private const int MaximumFileBytes = (2 << 20);
    private static readonly object Gate = new();
    private static readonly ConcurrentDictionary<string, int> Epochs = new(StringComparer.Ordinal);
    private static readonly byte[] Magic = Encoding.ASCII.GetBytes("WA2GLYPH");
    public readonly record struct Key(int Codepoint, bool Ruby, int Density);
    public sealed record Context(string Directory, string Rasterizer, int Epoch = 0);
    public sealed record Masks(byte[] Ink, byte[] Shadow);
    public readonly record struct Usage(int Files, long Bytes);
    public static string DirectoryPath => Path.Combine(EnhancedPaths.DataRoot, "glyphs");
    public static Context CreateContext(string directory, string rasterizer)
    {
        string canonical = Path.GetFullPath(directory);
        return new Context(canonical, rasterizer, Epochs.GetValueOrDefault(canonical));
    }

    public static bool Valid(Key key) => key.Codepoint is >= 0x80 and <= 0x10ffff &&
        key.Codepoint is not (>= 0xd800 and <= 0xdfff) && key.Codepoint is not (>= 0xe000 and <= 0xf8ff) &&
        key.Codepoint != 0xfffd && key.Codepoint is not (>= 0xff61 and <= 0xff9f) &&
        key.Density is 2 or 3 or 4 or 6 or 8 or 12 or 16;
    public static int Extent(Key key) => (key.Ruby ? 24 : 40) * key.Density;
    public static byte[] Identity(Context context, Key key)
    {
        if (!Valid(key) || context == null || string.IsNullOrWhiteSpace(context.Rasterizer) || context.Rasterizer.Length > 256)
            throw new ArgumentException("Invalid glyph cache identity");
        return SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{Policy}|{context.Rasterizer}|{(UsesCustomBracket(key.Codepoint, key.Ruby) ? CustomFontHash : key.Ruby ? RubyFontHash : BodyFontHash)}|{key.Codepoint}|{key.Ruby}|{key.Density}")));
    }
    public static string PathFor(Context context, Key key) => Path.Combine(context.Directory,
        Convert.ToHexString(Identity(context, key)).ToLowerInvariant() + ".w2g");

    private static void PlainPath(string directory)
    {
        if (!Path.IsPathFullyQualified(directory)) throw new IOException("Glyph store path is not absolute");
        for (var at = new DirectoryInfo(directory); at != null; at = at.Parent)
            if (at.LinkTarget != null) throw new IOException("Glyph store uses a linked directory");
    }
    private static bool CheckStore(string directory, bool create)
    {
        PlainPath(directory);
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
                if (entries.MoveNext()) throw new IOException("Unrecognized glyph store contents");
            try { using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.Read); file.Write(Encoding.UTF8.GetBytes(Marker)); }
            catch (IOException) when (File.Exists(marker)) { }
        }
        var info = new FileInfo(marker);
        if (info.LinkTarget != null || info.Length != Encoding.UTF8.GetByteCount(Marker) || File.ReadAllText(marker) != Marker)
            throw new IOException("Glyph store marker is invalid");
        return true;
    }
    // Child stores must authenticate/initialize the root before creating a
    // subdirectory. Call this before taking a child-store lock.
    internal static bool EnsureDirectory(string directory, bool create)
    {
        lock (Gate) return CheckStore(directory, create);
    }

    // Invalid or unavailable optional cache data is a miss. No malformed bytes reach the renderer.
    public static bool TryRead(Context context, Key key, out Masks masks)
    {
        masks = null;
        try
        {
            lock (Gate)
            {
                if (!CheckStore(context.Directory, false)) return false;
                return ReadFile(PathFor(context, key), Identity(context, key), key, out masks);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    private static bool ReadFile(string path, byte[] identity, Key key, out Masks masks)
    {
        masks = null;
        try { return ReadFileCore(path, identity, key, out masks); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    private static bool ReadFileCore(string path, byte[] identity, Key key, out Masks masks)
    {
        masks = null;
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
        using var memory = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(memory);
        reader.ReadBytes(8);
        int version = reader.ReadInt32(), cp = reader.ReadInt32(), ruby = reader.ReadInt32(), density = reader.ReadInt32();
        int extent = reader.ReadInt32(), rawLength = reader.ReadInt32(), codec = reader.ReadInt32(), payloadLength = reader.ReadInt32();
        byte[] savedIdentity = reader.ReadBytes(32), rawHash = reader.ReadBytes(32);
        int expected = checked(2 * Extent(key) * Extent(key));
        if (version != 1 || cp != key.Codepoint || ruby != (key.Ruby ? 1 : 0) || density != key.Density || extent != Extent(key) ||
            rawLength != expected || codec is not (0 or 1) || payloadLength < 1 || payloadLength != bytes.Length - HeaderSize ||
            !savedIdentity.AsSpan().SequenceEqual(identity)) return false;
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
            while (at < raw.Length) { int read = deflate.Read(raw, at, raw.Length - at); if (read == 0) return false; at += read; }
            if (deflate.ReadByte() != -1) return false;
        }
        if (!SHA256.HashData(raw).AsSpan().SequenceEqual(rawHash)) return false;
        int half = raw.Length / 2;
        masks = new Masks(raw.AsSpan(0, half).ToArray(), raw.AsSpan(half).ToArray());
        return true;
    }

    // Returns newly committed encoded bytes, zero for an exact already-present pair.
    // Callers decide whether an optional JIT write failure or a required offline failure is acceptable.
    public static long Write(Context context, Key key, Masks masks)
    {
        byte[] identity = Identity(context, key);
        int length = checked(Extent(key) * Extent(key));
        if (masks?.Ink?.Length != length || masks.Shadow?.Length != length) throw new InvalidDataException("Glyph mask extent mismatch");
        byte[] raw = new byte[length * 2]; masks.Ink.CopyTo(raw, 0); masks.Shadow.CopyTo(raw, length);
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
            writer.Write(Magic); writer.Write(1); writer.Write(key.Codepoint); writer.Write(key.Ruby ? 1 : 0);
            writer.Write(key.Density); writer.Write(Extent(key)); writer.Write(raw.Length); writer.Write(useCompressed ? 1 : 0);
            writer.Write(payload.Length); writer.Write(identity); writer.Write(SHA256.HashData(raw)); writer.Write(payload);
        }
        byte[] bytes = encoded.ToArray();
        if (bytes.Length > MaximumFileBytes) throw new InvalidDataException("Glyph cache object exceeds its bound");
        lock (Gate)
        {
            if (context.Epoch != Epochs.GetValueOrDefault(context.Directory))
                throw new IOException("Glyph cache write was retired by invalidation");
            CheckStore(context.Directory, true);
            string path = PathFor(context, key);
            if (ReadFile(path, identity, key, out Masks prior))
            {
                if (!prior.Ink.AsSpan().SequenceEqual(masks.Ink) || !prior.Shadow.AsSpan().SequenceEqual(masks.Shadow))
                    throw new InvalidDataException("Glyph cache identity produced different pixels");
                return 0;
            }
            if (File.Exists(path))
            {
                if (new FileInfo(path).LinkTarget != null) throw new IOException("Linked glyph cache object");
                // Retain a corrupt object for diagnosis, without serving it or repeatedly blocking repair.
                string quarantine = path + ".corrupt-" + Guid.NewGuid().ToString("N");
                File.Move(path, quarantine);
            }
            string temporary = path + ".pending-" + Guid.NewGuid().ToString("N");
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes); file.Flush();
                    // Regenerable cache: atomic publication plus verified reads,
                    // without a hardware flush for every individual small glyph.
                }
                if (!ReadFile(temporary, identity, key, out Masks roundTrip) ||
                    !roundTrip.Ink.AsSpan().SequenceEqual(masks.Ink) || !roundTrip.Shadow.AsSpan().SequenceEqual(masks.Shadow))
                    throw new InvalidDataException("Glyph cache round-trip changed pixels");
                try { File.Move(temporary, path, false); }
                catch (IOException) when (ReadFile(path, identity, key, out Masks raced) &&
                    raced.Ink.AsSpan().SequenceEqual(masks.Ink) && raced.Shadow.AsSpan().SequenceEqual(masks.Shadow))
                { return 0; }
                return bytes.Length;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }

    private static bool IsObjectName(string name)
    {
        if (name.Length != 68 || !name.EndsWith(".w2g", StringComparison.Ordinal)) return false;
        for (int i = 0; i < 64; i++) if (!(name[i] is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        return true;
    }
    public static Task<Usage> GetUsageAsync(string directory) => Task.Run(() =>
    {
        Usage glyphs = ReadUsage(directory), titles = EnhancedTitleLabelStore.ReadUsage(directory);
        return new Usage(checked(glyphs.Files + titles.Files), checked(glyphs.Bytes + titles.Bytes));
    });
    public static Task<Usage> ClearAsync(string directory) => Task.Run(() =>
    {
        // Each gate is released before entering the next store. Clear advances
        // both epochs so pending writers cannot repopulate invalidated objects.
        Usage glyphs = Inspect(directory, true), titles = EnhancedTitleLabelStore.Clear(directory);
        return new Usage(checked(glyphs.Files + titles.Files), checked(glyphs.Bytes + titles.Bytes));
    });
    private static Usage ReadUsage(string directory)
    {
        directory = Path.GetFullPath(directory);
        // Admission is brief. Authenticating an entire font census must not
        // hold up a runtime cache hit or publication behind the global gate.
        lock (Gate)
            if (!CheckStore(directory, false)) return new Usage(0, 0);
        int files = 0; long bytes = 0;
        try
        {
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                var info = new FileInfo(path);
                if (!RecognizedObject(path, info)) continue;
                files++; bytes += info.Length;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // This is an approximate read-only snapshot. Concurrent writes or
            // clearing can remove entries; destructive clearing stays locked.
        }
        return new Usage(files, bytes);
    }
    private static bool RecognizedObject(string path, FileInfo info)
    {
        try
        {
            if (!IsObjectName(info.Name) || info.LinkTarget != null || info.Length < HeaderSize || info.Length > MaximumFileBytes) return false;
            byte[] header = new byte[HeaderSize];
            using (var file = info.OpenRead()) file.ReadExactly(header);
            if (!header.AsSpan(0, 8).SequenceEqual(Magic)) return false;
            using var reader = new BinaryReader(new MemoryStream(header, false));
            reader.ReadBytes(8);
            int version = reader.ReadInt32(), cp = reader.ReadInt32(), ruby = reader.ReadInt32(), density = reader.ReadInt32();
            if (version != 1 || ruby is not (0 or 1)) return false;
            var key = new Key(cp, ruby == 1, density);
            byte[] identity = header.AsSpan(40, 32).ToArray();
            return Valid(key) && info.Name == Convert.ToHexString(identity).ToLowerInvariant() + ".w2g" &&
                ReadFile(path, identity, key, out _);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        { return false; }
    }
    private static Usage Inspect(string directory, bool clear)
    {
        directory = Path.GetFullPath(directory);
        lock (Gate)
        {
            if (clear) Epochs[directory] = checked(Epochs.GetValueOrDefault(directory) + 1);
            if (!CheckStore(directory, false)) return new Usage(0, 0);
            int files = 0; long bytes = 0;
            foreach (string path in Directory.EnumerateFiles(directory))
            {
                var info = new FileInfo(path);
                // Clear only a complete authenticated generated object; malformed,
                // unknown and quarantined evidence remains available for diagnosis.
                if (!RecognizedObject(path, info)) continue;
                files++; bytes += info.Length;
                if (clear) File.Delete(path);
            }
            return new Usage(files, bytes);
        }
    }
}
