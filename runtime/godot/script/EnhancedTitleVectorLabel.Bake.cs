// SPDX-License-Identifier: MIT
// Offline title pairs share the runtime layout, palettes, mask builder and store.
using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

public partial class EnhancedTitleVectorLabel
{
    internal static bool TitleBakeWorkerActive { get; private set; }
    public static int OfflineComposedLabels { get; private set; }
    private sealed record TitleAtlas(bool Special, byte[] Tga);
    private static readonly string[] BaseTitleArchives = { "BGM.PAK", "IC/BGM.PAK", "IC/bak.pak", "IC/grp.pak", "IC/char.pak",
        "IC/VOICE.PAK", "IC/SE.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK" };
    private static readonly string[] SpecialTitleArchives = { "BGM.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak",
        "VOICE.PAK", "SE.PAK", "fnt.pak", "patch.pak" };

    private static void CheckTitleBakeHost(Node host, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!GodotObject.IsInstanceValid(host) || !host.IsInsideTree()) throw new OperationCanceledException(cancellation);
    }
    private static async Task TitleBakeFrame(Node host, CancellationToken cancellation)
    {
        CheckTitleBakeHost(host, cancellation);
        await host.ToSignal(host.GetTree(), SceneTree.SignalName.ProcessFrame);
        CheckTitleBakeHost(host, cancellation);
    }
    private static async Task YieldToVisibleTitleText(Node host, CancellationToken cancellation)
    {
        while (EnhancedVectorText.HasPendingWork || PendingLabels != 0)
        {
            CheckTitleBakeHost(host, cancellation);
            EnhancedVectorText.ProcessPending(); Pump();
            if (EnhancedVectorText.HasPendingWork || PendingLabels != 0) await TitleBakeFrame(host, cancellation);
        }
    }
    private static void CheckTitleBakeSpace(string directory, long written)
    {
        // The largest allowed 4x output pair is just under 2 MiB raw. Reserve
        // the complete pair rather than predicting a compression ratio.
        if (written + (2L << 20) > (512L << 20)) throw new IOException("Title bake output budget");
        string existing = directory;
        while (!Directory.Exists(existing)) existing = Path.GetDirectoryName(existing) ?? throw new IOException("Title store parent");
        if (new DriveInfo(existing).AvailableFreeSpace < (11L << 30)) throw new IOException("Title bake requires eleven GiB free");
    }

    // Called under EnhancedGlyphBake's single-job/clear exclusion. A diagnostic
    // may call this directly only with its own isolated profile and store.
    internal static async Task<EnhancedGlyphBake.Result> BakeTitlesAsync(Node host, int scale,
        CancellationToken cancellation, Action<EnhancedGlyphBake.Progress> report = null)
    {
        if (scale != PreparedDensity) throw new ArgumentOutOfRangeException(nameof(scale), "Title preparation uses the configured text density");
        CheckTitleBakeHost(host, cancellation);
        while (!EnhancedVectorText.PrepareBakeFonts()) await TitleBakeFrame(host, cancellation);
        var glyphContext = EnhancedVectorText.BakeContext;
        var context = EnhancedTitleLabelStore.CreateContext(glyphContext.Directory);
        string profileRoot = EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir();
        string activeComponent = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        // Capture catalogue/path fields on main; archive stat/read belongs to
        // ReadTitleAtlases on the worker, including for the active component.
        EnhancedOriginalResources.Descriptor activeDescriptor = null;
        if ((activeComponent is "base" or "special") && Wa2Resource.FileDic.TryGetValue("t0100.tga", out var entry))
            activeDescriptor = new EnhancedOriginalResources.Descriptor("t0100.tga",
                Path.Combine(ProjectSettings.GlobalizePath(Wa2Resource.ResPath), entry.PkgPath),
                entry.Offset, entry.Size, entry.Crypted, -1, -1);
        long started = Stopwatch.GetTimestamp(), bytesWritten = 0;
        int completed = 0, reused = 0, generated = 0;
        TitleAtlas[] atlases = await Task.Run(() => ReadTitleAtlases(profileRoot, activeComponent, activeDescriptor, cancellation), cancellation);
        CheckTitleBakeHost(host, cancellation);
        var requests = new List<Pending>();
        foreach (TitleAtlas atlas in atlases)
        {
            // Decode the bounded original atlas on main; its pixels are sampled
            // once. No GPU texture/readback is needed for offline preparation.
            using var image = new Image();
            int expectedWidth = atlas.Special ? 800 : 640, expectedHeight = atlas.Special ? 1040 : 640;
            if (atlas.Tga.Length < 18 || BitConverter.ToUInt16(atlas.Tga, 12) != expectedWidth ||
                BitConverter.ToUInt16(atlas.Tga, 14) != expectedHeight ||
                image.LoadTgaFromBuffer(atlas.Tga) != Error.Ok || image.GetWidth() != expectedWidth || image.GetHeight() != expectedHeight)
                throw new InvalidDataException("Title atlas dimensions");
            image.Convert(Image.Format.Rgba8);
            var source = new PaletteSource(image.GetData());
            foreach (Layout line in Layouts)
            {
                if (line.Special != atlas.Special) continue;
                Palettes[] colors = GetPaints(line, source) ?? throw new InvalidDataException("Title palette unavailable");
                string paint = PaintIdentity(colors);
                // One configured output per label. The ordinary canvas
                // downsamples it for smaller windows without extra disk copies.
                requests.Add(new Pending(new Key(line.Special, line.Row, scale, paint), line, colors));
            }
            await TitleBakeFrame(host, cancellation);
        }
        void Report() => report?.Invoke(new EnhancedGlyphBake.Progress(completed, requests.Count, reused, generated,
            bytesWritten, Stopwatch.GetElapsedTime(started).TotalSeconds));
        Report();
        foreach (Pending request in requests)
        {
            CheckTitleBakeHost(host, cancellation);
            EnhancedTitleLabelStore.Key diskKey = StoreKey(request, glyphContext);
            bool hit = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                CheckTitleBakeSpace(glyphContext.Directory, bytesWritten);
                return EnhancedTitleLabelStore.TryRead(context, diskKey, out _);
            }, cancellation);
            CheckTitleBakeHost(host, cancellation);
            if (hit) { completed++; reused++; Report(); continue; }
            await YieldToVisibleTitleText(host, cancellation);
            foreach (Run run in request.Layout.Runs) foreach (char cp in run.Text)
            {
                var key = new GlyphKey(cp, (int)MathF.Round(run.Size * Raster), run.Medium);
                if (Glyphs.ContainsKey(key)) continue;
                await YieldToVisibleTitleText(host, cancellation);
                FontFile face = run.Medium ? EnhancedVectorText.TitleRegularFont : EnhancedVectorText.TitleFont;
                Glyphs[key] = Extract(face, key) ?? throw new InvalidDataException("Title glyph unavailable");
                ExtractedGlyphs++;
                await TitleBakeFrame(host, cancellation);
            }
            await YieldToVisibleTitleText(host, cancellation);
            Glyph[][] glyphs = CollectGlyphs(request);
            int epoch = EnhancedVectorText.CacheEpoch;
            (long Bytes, bool Generated) committed;
            TitleBakeWorkerActive = true;
            try { committed = await Task.Run(() =>
            {
                cancellation.ThrowIfCancellationRequested();
                // Visible work may have completed this exact pair while the
                // offline request yielded. Reuse it before composing again.
                if (EnhancedTitleLabelStore.TryRead(context, diskKey, out _)) return (0L, false);
                Built pair = Build(request, epoch, glyphs);
                cancellation.ThrowIfCancellationRequested();
                CheckTitleBakeSpace(glyphContext.Directory, bytesWritten);
                return (EnhancedTitleLabelStore.Write(context, diskKey, new EnhancedTitleLabelStore.Pixels(pair.Normal.Rgba, pair.Selected.Rgba)), true);
            }, cancellation); }
            finally { TitleBakeWorkerActive = false; }
            CheckTitleBakeHost(host, cancellation);
            if (committed.Generated) { OfflineComposedLabels++; generated++; } else reused++;
            bytesWritten += committed.Bytes; completed++; Report();
            await TitleBakeFrame(host, cancellation);
        }
        return new EnhancedGlyphBake.Result(completed, requests.Count, reused, generated,
            bytesWritten, Stopwatch.GetElapsedTime(started).TotalSeconds);
    }

    private static TitleAtlas[] ReadTitleAtlases(string profileRoot, string activeComponent,
        EnhancedOriginalResources.Descriptor activeDescriptor, CancellationToken cancellation)
    {
        var result = new List<TitleAtlas>();
        foreach (string component in new[] { "base", "special" })
        {
            cancellation.ThrowIfCancellationRequested();
            EnhancedOriginalResources.Descriptor descriptor;
            if (component == activeComponent && activeDescriptor != null)
            {
                var file = new FileInfo(activeDescriptor.Archive);
                descriptor = activeDescriptor with { ArchiveLength = file.Length, ArchiveWriteTicks = file.LastWriteTimeUtc.Ticks };
            }
            else
            {
                string metadataPath = Path.Combine(profileRoot, component, "profile.json");
                if (!File.Exists(metadataPath)) continue; // Not configured: no invented install path.
                var metadataInfo = new FileInfo(metadataPath);
                if (metadataInfo.Length is <= 0 or > 16384 || metadataInfo.LinkTarget != null)
                    throw new InvalidDataException("Title component metadata bounds");
                byte[] bytes = File.ReadAllBytes(metadataPath);
                if (bytes.LongLength != metadataInfo.Length) throw new InvalidDataException("Title component metadata changed");
                using var metadata = JsonDocument.Parse(bytes);
                var root = metadata.RootElement;
                if (root.GetProperty("schema").GetString() != PlayerProfile.Schema || root.GetProperty("component").GetString() != component)
                    throw new InvalidDataException("Title component metadata identity");
                string directory = root.GetProperty("data_directory").GetString();
                if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory) || !Directory.Exists(directory))
                    throw new DirectoryNotFoundException("Title component installation unavailable");
                descriptor = FindTitleMember(directory, component, cancellation);
            }
            if (descriptor == null || !EnhancedOriginalResources.ArchiveUnchanged(descriptor))
                throw new InvalidDataException("Title source changed or unavailable");
            byte[] tga = Wa2Resource.ReadFrozenFileBuffer(descriptor, 8 << 20);
            if (!EnhancedOriginalResources.ArchiveUnchanged(descriptor)) throw new InvalidDataException("Title source changed while reading");
            result.Add(new TitleAtlas(component == "special", tga));
        }
        if (result.Count == 0) throw new InvalidDataException("No configured title atlases");
        return result.ToArray();
    }

    private static EnhancedOriginalResources.Descriptor FindTitleMember(string directory, string component, CancellationToken cancellation)
    {
        EnhancedOriginalResources.Descriptor found = null;
        // Match the native Japanese catalogue's last-archive-wins order,
        // including Special patch.pak, without mutating that catalogue.
        foreach (string relative in component == "special" ? SpecialTitleArchives : BaseTitleArchives)
        {
            cancellation.ThrowIfCancellationRequested();
            string archive = Path.Combine(directory, relative);
            var info = new FileInfo(archive);
            long length = info.Length, modified = info.LastWriteTimeUtc.Ticks;
            using var stream = new FileStream(archive, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.ASCII, true);
            if (stream.Length < 8) throw new InvalidDataException("Title archive header");
            uint magic = reader.ReadUInt32();
            bool kcap = magic == 0x5041434b;
            if (!kcap && magic != 0x0043414c) throw new InvalidDataException("Title archive kind");
            if (kcap) { if (stream.Length < 16) throw new InvalidDataException("Title KCAP header"); reader.ReadUInt64(); }
            uint count = reader.ReadUInt32();
            int head = kcap ? 16 : 8, row = kcap ? 44 : 40, nameLength = kcap ? 24 : 32;
            if (count > 100000 || head + count * (long)row > length) throw new InvalidDataException("Title archive table bounds");
            for (uint i = 0; i < count; i++)
            {
                if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                stream.Position = head + i * (long)row;
                uint crypted = kcap ? reader.ReadUInt32() : 0;
                byte[] name = reader.ReadBytes(nameLength);
                if (!kcap) for (int n = 0; n < name.Length; n++) if (name[n] != 0) name[n] = (byte)~name[n];
                string member = Encoding.ASCII.GetString(name).TrimEnd('\0').ToLowerInvariant();
                uint offset, size;
                if (kcap) { reader.ReadUInt64(); offset = reader.ReadUInt32(); size = reader.ReadUInt32(); }
                else { size = reader.ReadUInt32(); offset = reader.ReadUInt32(); }
                if (member != "t0100.tga") continue;
                if (offset < head + count * (long)row || size == 0 || size > (8 << 20) || (ulong)offset + size > (ulong)length || crypted > 1)
                    throw new InvalidDataException("Title member bounds");
                found = new EnhancedOriginalResources.Descriptor(member, archive, offset, size, crypted, length, modified);
            }
            info.Refresh();
            if (info.Length != length || info.LastWriteTimeUtc.Ticks != modified || stream.Length != length)
                throw new InvalidDataException("Title archive changed during catalogue read");
        }
        return found;
    }
}
