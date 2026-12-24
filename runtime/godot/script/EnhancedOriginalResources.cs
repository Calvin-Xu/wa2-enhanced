// SPDX-License-Identifier: MIT
// Optional original-resource CPU preparation. No script, scene or colour effects.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

public static class EnhancedOriginalResources
{
    // A shared budget includes raw archive members and decoded original pixels.
    // There is one active CPU job; queued work contains descriptors, not images.
    public const long CacheByteLimit = 64L << 20;
    public const int MemberLimit = 16 << 20, PixelByteLimit = 16 << 20;
    private const int EntryLimit = 96, JobLimit = 2, ScriptByteLimit = 4 << 20;
    internal sealed record Descriptor(string Name, string Archive, uint Offset,
        uint Size, uint Crypted, long ArchiveLength, long ArchiveWriteTicks);
    public sealed record Counters(long RawHits, long RawMisses, long TgaHits,
        long TgaMisses, long PreparedImages, long Forecasts, long Refused,
        long Stale, long Bytes, int Entries, int Jobs);
    private sealed class Raw
    { public byte[] Bytes; public long Used; public string PixelHash; }
    private sealed class Pixels
    { public byte[] Bytes; public int Width, Height; public Image.Format Format; public long Used; }
    private sealed record ScanInput(ReadOnlyMemory<byte> Binary, string Hash,
        string Component, uint Cursor, int TimeMode, Dictionary<int,string> Characters);
    private sealed record Job(int Epoch, Descriptor Resource, ScanInput Scan);
    private sealed record ScanResult(int Epoch, uint Cursor, int TimeMode,
        IReadOnlyList<EnhancedArtworkForecast.Candidate> Candidates);
    private static Session current;

    // Main-thread boundary: retain the existing index precedence, then freeze
    // every mutable field. Never send FileDic, ResPath or ProjectSettings to a worker.
    internal static Descriptor Describe(string path)
    {
        string name = path.ToLowerInvariant();
        if (!Wa2Resource.FileDic.TryGetValue(name, out var entry)) return null;
        string archive = Path.Combine(ProjectSettings.GlobalizePath(Wa2Resource.ResPath), entry.PkgPath);
        var file = new FileInfo(archive);
        return new Descriptor(name, archive, entry.Offset, entry.Size, entry.Crypted,
            file.Length, file.LastWriteTimeUtc.Ticks);
    }
    internal static bool ArchiveUnchanged(Descriptor value)
    {
        var file = new FileInfo(value.Archive);
        return file.Exists && file.Length == value.ArchiveLength &&
            file.LastWriteTimeUtc.Ticks == value.ArchiveWriteTicks;
    }
    private static bool Active(out Session session)
    {
        session = current;
        return session != null && !session.Stopped && EnhancedRuntime.Available && EnhancedRuntime.Enabled &&
            ReferenceEquals(session.Owner, Wa2EngineMain.Engine) && session.Root == Wa2Resource.ResPath;
    }
    internal static bool TryRaw(Descriptor descriptor, int limit, out byte[] bytes)
    {
        bytes = null;
        if (descriptor == null || !Active(out var session)) return false;
        byte[] retained = null;
        lock (session.Gate)
        {
            if (session.Raw.TryGetValue(descriptor, out var item))
            { retained = item.Bytes; item.Used = ++session.Clock; session.RawHits++; }
            else session.RawMisses++;
        }
        if (retained == null) return false;
        // The key contains current length/mtime from Describe. A stricter caller
        // limit still applies to hits; callers receive their own mutable array.
        if (descriptor.Size > limit || retained.Length > limit)
            throw new InvalidDataException("KCAP cached member size");
        bytes = (byte[])retained.Clone();
        return true;
    }
    internal static void RememberRaw(Descriptor descriptor, byte[] bytes)
    {
        if (descriptor == null || bytes == null || bytes.Length > MemberLimit || !Active(out var session)) return;
        session.StoreRaw(descriptor, (byte[])bytes.Clone());
    }
    public static Image ReadyTga(byte[] raw)
    {
        if (raw == null || raw.Length > MemberLimit || !Active(out var session)) return null;
        string hash = Hash(raw);
        Pixels pixels;
        lock (session.Gate)
        {
            if (!session.Images.TryGetValue(hash, out pixels)) { session.TgaMisses++; return null; }
            pixels.Used = ++session.Clock; session.TgaHits++;
        }
        // Image construction/upload belongs to the caller on main. No cached
        // Image or Texture object is shared between owners or across threads.
        return Image.CreateFromData(pixels.Width, pixels.Height, false, pixels.Format, pixels.Bytes);
    }
    public static void RememberTga(byte[] raw, Image image)
    {
        if (raw == null || raw.Length > MemberLimit || !Active(out var session) || !AdmitImage(image)) return;
        string hash = Hash(raw);
        lock (session.Gate) if (session.Images.ContainsKey(hash)) return;
        session.StorePixels(hash, new Pixels { Bytes = image.GetData(), Width = image.GetWidth(),
            Height = image.GetHeight(), Format = image.GetFormat() });
    }
    // Optional neural preparation must never fall back to a cold archive read
    // or TGA decode on main. Retain the exact ready pair atomically so eviction
    // cannot change a readiness check into synchronous I/O/decode afterwards.
    public static bool TryPrepared(string path, out byte[] raw, out Image image)
    {
        raw = null; image = null;
        if (!Active(out var session)) return false;
        var descriptor = Describe(path);
        if (descriptor == null) return false;
        byte[] retained; Pixels pixels;
        lock (session.Gate)
        {
            if (!session.Raw.TryGetValue(descriptor, out var member) || member.PixelHash == null ||
                !session.Images.TryGetValue(member.PixelHash, out pixels)) return false;
            retained = member.Bytes; member.Used = pixels.Used = ++session.Clock;
            session.RawHits++; session.TgaHits++;
        }
        raw = (byte[])retained.Clone();
        image = Image.CreateFromData(pixels.Width, pixels.Height, false, pixels.Format, pixels.Bytes);
        return true;
    }
    public static bool TryForecast(Wa2Script script, int timeMode,
        out IReadOnlyList<EnhancedArtworkForecast.Candidate> candidates)
    {
        candidates = null;
        if (!Active(out var session) || !ReferenceEquals(session.Script, script)) return false;
        lock (session.Gate)
        {
            var result = session.Published;
            if (result == null || result.Epoch != session.Epoch || result.Cursor != script.ScriptPos ||
                result.TimeMode != timeMode) return false;
            candidates = result.Candidates; return true;
        }
    }
    // Neural read-ahead can consume more than the nearest two originals while
    // the player remains on one line. Request the next published candidate
    // through the same bounded CPU worker; never decode or read its archive on
    // the caller's thread. A cache eviction may be retried at the same cursor.
    public enum PreparationStatus { Unavailable, Busy, Pending, Ready }
    public static bool RequestPreparation(Wa2Script script, int timeMode, string path)
        => RequestPreparationStatus(script, timeMode, path) is PreparationStatus.Pending or PreparationStatus.Ready;
    public static PreparationStatus RequestPreparationStatus(Wa2Script script, int timeMode, string path)
    {
        if (path == null || script == null || !Active(out var session) ||
            !ReferenceEquals(session.Script, script)) return PreparationStatus.Unavailable;
        if (EnhancedVectorText.HasPendingWork) return PreparationStatus.Busy;
        var descriptor = Describe(path);
        if (descriptor == null || descriptor.Size > MemberLimit) return PreparationStatus.Unavailable;
        lock (session.Gate)
        {
            var published = session.Published;
            if (published == null || published.Epoch != session.Epoch ||
                published.Cursor != script.ScriptPos || published.TimeMode != timeMode ||
                !published.Candidates.Any(candidate => string.Equals(candidate.Path, descriptor.Name,
                    StringComparison.OrdinalIgnoreCase))) return PreparationStatus.Unavailable;
            if (session.Raw.TryGetValue(descriptor, out var retained) && retained.PixelHash != null &&
                session.Images.ContainsKey(retained.PixelHash)) return PreparationStatus.Ready;
            return session.RequestResource(descriptor);
        }
    }
    internal static IEnumerable<EnhancedArtworkForecast.Candidate> NearestOriginalImages(
        IReadOnlyList<EnhancedArtworkForecast.Candidate> source)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in source)
        {
            if (!paths.Add(candidate.Path)) continue;
            yield return candidate;
            if (paths.Count == 2) yield break;
        }
    }
    private static bool AdmitImage(Image image) => image != null && !image.IsEmpty() && !image.HasMipmaps() &&
        image.GetWidth() > 0 && image.GetHeight() > 0 && image.GetDataSize() <= PixelByteLimit &&
        image.GetFormat() is Image.Format.Rgb8 or Image.Format.Rgba8;
    private static bool AdmitTgaHeader(byte[] bytes)
    {
        if (bytes == null || bytes.Length < 18) return false;
        int width = bytes[12] | bytes[13] << 8, height = bytes[14] | bytes[15] << 8;
        // Bound the native decoder's allocation before it sees speculative
        // input. Unsupported/large inputs still use the original demand path.
        return width > 0 && height > 0 && (long)width * height * 4 <= PixelByteLimit;
    }
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    // Called before an index mutation begins, not just when the selected model changes.
    public static void IndexChanging() => Shutdown();
    public static void Shutdown()
    {
        var session = current; current = null;
        session?.Stop();
    }
    public static Counters Observe()
    {
        var session = current;
        if (session == null) return new(0,0,0,0,0,0,0,0,0,0,0);
        lock (session.Gate) return new(session.RawHits, session.RawMisses, session.TgaHits,
            session.TgaMisses, session.PreparedImages, session.Forecasts, session.Refused,
            session.Stale, session.Bytes, session.Raw.Count + session.Images.Count, session.Jobs);
    }
    public static void Tick(Wa2EngineMain owner)
    {
        if (!EnhancedRuntime.Available || !EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(owner) ||
            !owner.IsInsideTree()) { Shutdown(); return; }
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        if (component is not ("base" or "special")) { Shutdown(); return; }
        if (current == null || !ReferenceEquals(current.Owner, owner) || current.Root != Wa2Resource.ResPath ||
            current.Component != component)
        {
            Shutdown(); current = new Session(owner, Wa2Resource.ResPath, component);
        }
        var session = current;
        var script = owner.Script;
        bool eligible = owner.State == Wa2EngineMain.GameState.GAME && script?.Format != null &&
            ReferenceEquals(script._engine, owner) && owner.ScriptStack.Count > 0 &&
            ReferenceEquals(owner.ScriptStack.Peek(), script);
        if (!eligible) { session.ClearForecast(); return; }
        if (!ReferenceEquals(session.Script, script) || session.ScriptHash != script.BnrSha256 ||
            script.ScriptPos < session.Cursor)
        {
            session.ClearForecast(); session.Script = script; session.ScriptHash = script.BnrSha256;
        }
        session.Cursor = script.ScriptPos;
        session.ReceiveForecast();
        // Optional admission yields to glyph preparation. An already-running
        // bounded CPU job is not forcibly interrupted in the middle of decoding.
        if (EnhancedVectorText.HasPendingWork) return;
        if (session.QueueNextImage()) return;
        if (session.ScannedCursor == script.ScriptPos && session.ScannedTime == owner.TimeMode) return;
        ReadOnlyMemory<byte> binary = script.OriginalResourceForecastBinary;
        if (binary.IsEmpty || binary.Length > ScriptByteLimit) return;
        var scan = new ScanInput(binary, script.BnrSha256, component, script.ScriptPos, owner.TimeMode,
            new Dictionary<int,string>(Wa2Def.CharDict));
        if (session.Enqueue(new Job(session.Epoch, null, scan)))
        { session.ScannedCursor = script.ScriptPos; session.ScannedTime = owner.TimeMode; }
    }

    private sealed class Session
    {
        public readonly Wa2EngineMain Owner;
        public readonly string Root, Component;
        public readonly object Gate = new();
        public readonly Dictionary<Descriptor,Raw> Raw = new();
        public readonly Dictionary<string,Pixels> Images = new(StringComparer.Ordinal);
        private readonly Queue<Job> queue = new();
        private readonly HashSet<(int Epoch, Descriptor Resource)> resourceJobs = new();
        private readonly HashSet<(int Epoch, Descriptor Resource)> refusedResources = new();
        private readonly Queue<EnhancedArtworkForecast.Candidate> candidates = new();
        private readonly HashSet<Descriptor> tried = new();
        private readonly CancellationTokenSource cancellation = new();
        private Task worker;
        private bool running;
        private ScanResult latest;
        public ScanResult Published;
        private EnhancedArtworkForecast index;
        private string indexHash;
        public bool Stopped;
        public int Epoch, Jobs;
        public long Clock, Bytes, RawHits, RawMisses, TgaHits, TgaMisses, PreparedImages, Forecasts, Refused, Stale;
        public Wa2Script Script;
        public string ScriptHash;
        public uint Cursor, ScannedCursor = uint.MaxValue;
        public int ScannedTime = -1;
        public Session(Wa2EngineMain owner, string root, string component)
        { Owner = owner; Root = root; Component = component; }
        public void ClearForecast()
        {
            lock (Gate)
            {
                if (Script == null && queue.Count == 0 && latest == null) return;
                foreach (var job in queue)
                    if (job.Resource != null) resourceJobs.Remove((job.Epoch, job.Resource));
                Epoch++; Jobs -= queue.Count; queue.Clear(); latest = Published = null;
                candidates.Clear(); tried.Clear(); refusedResources.Clear(); Script = null; ScriptHash = null;
                ScannedCursor = uint.MaxValue; ScannedTime = -1;
            }
        }
        public void ReceiveForecast()
        {
            lock (Gate)
            {
                var result = latest; latest = null;
                if (result == null) return;
                if (result.Epoch != Epoch) { Stale++; return; }
                candidates.Clear(); tried.Clear(); refusedResources.Clear();
                // Raw + original pixels are each bounded to 16 MiB. Preparing
                // only the nearest two unique paths keeps this cursor's working
                // set within the 64 MiB retained budget. Published retains the
                // full bounded list for neural consumers.
                foreach (var candidate in NearestOriginalImages(result.Candidates))
                    candidates.Enqueue(candidate);
            }
        }
        public bool QueueNextImage()
        {
            while (candidates.Count > 0)
            {
                lock (Gate) if (Jobs >= JobLimit || Stopped) return false;
                var candidate = candidates.Dequeue();
                try
                {
                    var descriptor = Describe(candidate.Path);
                    if (descriptor == null || descriptor.Size > MemberLimit) continue;
                    lock (Gate)
                        if (Raw.TryGetValue(descriptor, out var retained) && retained.PixelHash != null &&
                            Images.ContainsKey(retained.PixelHash)) continue;
                    // Attempt once per published cursor. An evicted or failed
                    // entry may be retried after the script advances naturally.
                    if (!tried.Add(descriptor)) continue;
                    if (Enqueue(new Job(Epoch, descriptor, null))) return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                { lock (Gate) Refused++; }
            }
            return false;
        }
        public bool Enqueue(Job job)
        {
            lock (Gate)
            {
                if (job.Resource != null && resourceJobs.Contains((job.Epoch, job.Resource))) return true;
                if (Stopped || job.Epoch != Epoch || Jobs >= JobLimit || job.Resource != null &&
                    refusedResources.Contains((job.Epoch, job.Resource))) return false;
                if (job.Resource != null) resourceJobs.Add((job.Epoch, job.Resource));
                queue.Enqueue(job); Jobs++;
                if (!running) { running = true; worker = Task.Run(Work); }
                return true;
            }
        }
        public PreparationStatus RequestResource(Descriptor descriptor)
        {
            lock (Gate)
            {
                if (Stopped || refusedResources.Contains((Epoch, descriptor))) return PreparationStatus.Unavailable;
                if (resourceJobs.Contains((Epoch, descriptor))) return PreparationStatus.Pending;
                return Enqueue(new Job(Epoch, descriptor, null)) ? PreparationStatus.Pending : PreparationStatus.Busy;
            }
        }
        private void Work()
        {
            while (true)
            {
                Job job;
                lock (Gate)
                {
                    if (queue.Count == 0) { running = false; return; }
                    job = queue.Dequeue();
                }
                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    lock (Gate) if (Stopped || job.Epoch != Epoch) { Stale++; continue; }
                    if (job.Scan is ScanInput scan)
                    {
                        // The script owns immutable, already-validated binary
                        // bytes. Cloning/hash/format indexing happen once here,
                        // never synchronously on main or on every cursor change.
                        if (index == null || indexHash != scan.Hash)
                        { index = new EnhancedArtworkForecast(scan.Binary.ToArray(), scan.Hash); indexHash = scan.Hash; }
                        var forecast = index.Scan(scan.Component, scan.Cursor, scan.TimeMode, scan.Characters);
                        lock (Gate)
                        {
                            if (!Stopped && job.Epoch == Epoch)
                            { latest = Published = new ScanResult(job.Epoch, scan.Cursor, scan.TimeMode, forecast.Candidates); Forecasts++; }
                            else Stale++;
                        }
                    }
                    else
                    {
                        byte[] raw = Wa2Resource.ReadFrozenFileBuffer(job.Resource, MemberLimit);
                        cancellation.Token.ThrowIfCancellationRequested();
                        if (!ArchiveUnchanged(job.Resource)) throw new IOException("Archive changed during original prefetch");
                        if (!AdmitTgaHeader(raw)) throw new InvalidDataException("Original image prefetch extent");
                        using var image = new Image();
                        if (image.LoadTgaFromBuffer(raw) != Error.Ok || !AdmitImage(image))
                            throw new InvalidDataException("Original image prefetch decode");
                        var pixels = new Pixels { Bytes = image.GetData(), Width = image.GetWidth(),
                            Height = image.GetHeight(), Format = image.GetFormat() };
                        string hash = Hash(raw);
                        cancellation.Token.ThrowIfCancellationRequested();
                        lock (Gate)
                        {
                            if (!Stopped && job.Epoch == Epoch)
                            { StoreRaw(job.Resource, raw, hash); StorePixels(hash, pixels); PreparedImages++; }
                            else Stale++;
                        }
                    }
                }
                catch (Exception)
                {
                    lock (Gate)
                    {
                        Refused++;
                        if (job.Resource != null && job.Epoch == Epoch)
                            refusedResources.Add((job.Epoch, job.Resource));
                    }
                }
                finally
                {
                    lock (Gate)
                    {
                        Jobs--;
                        if (job.Resource != null) resourceJobs.Remove((job.Epoch, job.Resource));
                    }
                }
            }
        }
        public void StoreRaw(Descriptor descriptor, byte[] raw, string pixelHash = null)
        {
            if (raw.Length > MemberLimit) return;
            lock (Gate)
            {
                if (Stopped) return;
                if (Raw.TryGetValue(descriptor, out var previous))
                { if (pixelHash != null) previous.PixelHash = pixelHash; return; }
                MakeRoom(raw.Length); Raw.Add(descriptor, new Raw { Bytes = raw, PixelHash = pixelHash, Used = ++Clock }); Bytes += raw.Length;
            }
        }
        public void StorePixels(string hash, Pixels pixels)
        {
            if (pixels.Bytes.Length > PixelByteLimit) return;
            lock (Gate)
            {
                if (Stopped || Images.ContainsKey(hash)) return;
                MakeRoom(pixels.Bytes.Length); Images.Add(hash, pixels); pixels.Used = ++Clock; Bytes += pixels.Bytes.Length;
            }
        }
        private void MakeRoom(int bytes)
        {
            while (Bytes + bytes > CacheByteLimit || Raw.Count + Images.Count >= EntryLimit)
            {
                var raw = Raw.OrderBy(item => item.Value.Used).FirstOrDefault();
                var image = Images.OrderBy(item => item.Value.Used).FirstOrDefault();
                if (raw.Value != null && (image.Value == null || raw.Value.Used < image.Value.Used))
                { Raw.Remove(raw.Key); Bytes -= raw.Value.Bytes.Length; }
                else if (image.Value != null) { Images.Remove(image.Key); Bytes -= image.Value.Bytes.Length; }
                else break;
            }
        }
        public void Stop()
        {
            Task active;
            lock (Gate)
            {
                if (Stopped) return;
                Stopped = true; Epoch++; cancellation.Cancel(); Jobs -= queue.Count; queue.Clear(); latest = Published = null;
                active = worker;
            }
            // Only component/index teardown joins. The CPU worker never waits
            // for main; no Godot Image can outlive the host's orderly teardown.
            active?.GetAwaiter().GetResult();
            lock (Gate) { Raw.Clear(); Images.Clear(); resourceJobs.Clear(); refusedResources.Clear(); Bytes = 0; }
            cancellation.Dispose();
        }
    }
}
