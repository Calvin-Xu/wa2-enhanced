// SPDX-License-Identifier: MIT
// Independently authored current-install Special primary namespace adapter.
// PRIVATE SOURCE CANDIDATE: original owner+C8 constructor mapping is not proven.
using Godot;
using System;
using System.IO;
using System.Collections.Generic;
using System.Security.Cryptography;

public sealed class NativeSpecialVoicePrimaryBank
{
    public const string IndexSha256 = "38812920fc8c3f96b00bed69142c0cfafe987e18dbafb717ce87792c21e74065";
    public const string AvailabilityObservationSha256 = "88203def20155a4be19edbd83e5939ecf510dadaf73e1f24e7ee85534cfcb4d6";
    private const long ArchiveBytes = 389758359;
    private const int IndexBytes = 5608;
    private sealed record Member(int Group, int Chapter, string Name, uint Offset, uint Bytes);
    private static readonly Member[] Members = {
        new(0, 0, "bgm_080_a.ogg", 199913669u, 2090714u),
        new(0, 1, "bgm_080_b.ogg", 202004383u, 3416319u),
        new(0, 2, "bgm_080_c.ogg", 205420702u, 6570418u),
        new(0, 3, "bgm_080_d.ogg", 211991120u, 6877688u),
        new(0, 4, "bgm_080_e.ogg", 218868808u, 19846630u),
        new(0, 5, "bgm_080_f.ogg", 238715438u, 7910400u),
        new(0, 6, "bgm_080_g.ogg", 246625838u, 2311647u),
        new(1, 0, "bgm_081_a.ogg", 248937485u, 515741u),
        new(1, 1, "bgm_081_b.ogg", 249453226u, 7799602u),
        new(1, 2, "bgm_081_c.ogg", 257252828u, 13127489u),
        new(1, 3, "bgm_081_d.ogg", 270380317u, 13348260u),
        new(1, 4, "bgm_081_e.ogg", 283728577u, 8119517u),
        new(2, 0, "bgm_082_a.ogg", 291848094u, 2675588u),
        new(2, 1, "bgm_082_b.ogg", 294523682u, 3208023u),
        new(2, 2, "bgm_082_c.ogg", 297731705u, 13103022u),
        new(2, 3, "bgm_082_d.ogg", 310834727u, 10449101u),
        new(3, 0, "bgm_083.ogg", 321283828u, 19997240u),
        new(4, 0, "bgm_084_a.ogg", 341281068u, 15537000u),
        new(4, 1, "bgm_084_b.ogg", 356818068u, 4098123u),
        new(5, 0, "bgm_085_a.ogg", 360916191u, 6141400u),
        new(5, 1, "bgm_085_b.ogg", 367057591u, 6561787u),
        new(5, 2, "bgm_085_c.ogg", 373619378u, 5869459u),
        new(5, 3, "bgm_085_d.ogg", 379488837u, 4376984u),
        new(5, 4, "bgm_085_e.ogg", 383865821u, 5892538u),
    };
    // Accounted source-member bytes are a retention budget, not an assertion
    // about native Vorbis packet/decoder memory. Active playlist copies remain
    // owned by the existing two audio slots and are outside this source cache.
    private const long CacheMemberByteLimit = 64L << 20;
    private const int CacheEntryLimit = 7;
    private sealed record Cached(EnhancedOriginalResources.Descriptor Identity,
        AudioStreamOggVorbis Stream, long MemberBytes);
    private readonly LinkedList<Cached> _cached = new();
    private readonly Dictionary<string, LinkedListNode<Cached>> _cachedByName = new(StringComparer.Ordinal);
    private long _cachedMemberBytes, _cacheHits, _cacheMisses, _cacheEvictions;
    public readonly record struct CacheCounters(long Hits, long Misses, long Evictions,
        int Entries, long MemberBytes);
    public CacheCounters ObserveCache() => new(_cacheHits, _cacheMisses, _cacheEvictions,
        _cached.Count, _cachedMemberBytes);
    public void ClearCachedStreams()
    {
        // Release only this bank's references. Never dispose a source which a
        // duplicated playlist may still share through Godot resource ownership.
        _cachedByName.Clear(); _cached.Clear(); _cachedMemberBytes = 0;
    }
    private void RemoveCached(LinkedListNode<Cached> node)
    {
        _cachedByName.Remove(node.Value.Identity.Name);
        _cached.Remove(node); _cachedMemberBytes -= node.Value.MemberBytes;
        _cacheEvictions++;
    }
    private readonly string _root;
    public string Identity => "native-special-primary:BGM.PAK:" + IndexSha256;

    public NativeSpecialVoicePrimaryBank()
    {
        if (!NativePlayerMode.Enabled || OS.GetEnvironment("WA2_TRIAL_COMPONENT") != "special")
            throw new InvalidOperationException("Special primary bank needs ordinary native Special data");
        _root = CanonicalRoot();
        ValidateNamespace();
    }
    private static string CanonicalRoot() => Path.GetFullPath(
        ProjectSettings.GlobalizePath(Wa2Resource.ResPath)).TrimEnd(Path.DirectorySeparatorChar);
    private static Member MemberFor(int group, int chapter)
    {
        _ = NativeVoiceDramaPolicy.ChapterAtlasRow(group, chapter);
        foreach (var member in Members)
            if (member.Group == group && member.Chapter == chapter) return member;
        throw new InvalidDataException("Special primary chapter is outside the admitted 24-row index");
    }
    private static void RequireWinner(Member member)
    {
        if (!Wa2Resource.FileDic.TryGetValue(member.Name, out var entry) ||
            entry.PkgPath != "BGM.PAK" || entry.FileName != member.Name ||
            entry.Crypted != 0 || entry.Offset != member.Offset || entry.Size != member.Bytes)
            throw new InvalidDataException("Special Voice chapter no longer wins in its admitted BGM bank");
        string plain = $"bgm_{80 + member.Group:D3}.ogg";
        if (plain != member.Name && Wa2Resource.FileDic.ContainsKey(plain))
            throw new InvalidDataException("Special Voice primary plain-first resolution changed");
    }
    public void ValidateNamespace()
    {
        if (!NativePlayerMode.Enabled || OS.GetEnvironment("WA2_TRIAL_COMPONENT") != "special" ||
            CanonicalRoot() != _root)
            throw new InvalidOperationException("Special primary bank component/data owner changed");
        using var file = new FileStream(Path.Combine(_root, "BGM.PAK"), FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
        if (file.Length != ArchiveBytes) throw new InvalidDataException("Special BGM archive extent changed");
        byte[] index = new byte[IndexBytes]; file.ReadExactly(index);
        if (Convert.ToHexString(SHA256.HashData(index)).ToLowerInvariant() != IndexSha256)
            throw new InvalidDataException("Special BGM catalogue index differs from the admitted 140-member archive");
        foreach (var member in Members) RequireWinner(member);
        // This authenticates the exact index and global winners, NOT complete
        // Ogg payload hashes, original C8 construction or actual decoding.
    }
    public void RequireFiniteGroupTail(int group)
    {
        int count = NativeVoiceDramaPolicy.ChapterCount(group);
        var last = MemberFor(group, count - 1);
        // Source45fa17/45e4ba admits only filename byte8 in A..G. These
        // fixed names are lowercase; plain083 has 'o' at8, outside a..g.
        if (last.Name[8] >= 'a' && last.Name[8] <= 'g')
        {
            string following = $"bgm_{80 + group:D3}_{(char)('a' + count)}.ogg";
            if (Wa2Resource.FileDic.ContainsKey(following))
                throw new InvalidDataException("Special Voice group has an unadmitted following chapter");
        }
    }
    public AudioStreamOggVorbis Load(int group, int chapter)
    {
        ValidateNamespace();
        var member = MemberFor(group, chapter);
        var identity = EnhancedOriginalResources.Describe(member.Name);
        if (_cachedByName.TryGetValue(member.Name, out var retained))
        {
            if (identity == retained.Value.Identity && GodotObject.IsInstanceValid(retained.Value.Stream))
            {
                _cached.Remove(retained); _cached.AddLast(retained); _cacheHits++;
                return retained.Value.Stream;
            }
            RemoveCached(retained);
        }
        _cacheMisses++;
        // Reuse maintained bounded LAC member loader. GetOggStream also runs
        // TrialBgmSequence.Register's complete framing/CRC/rate/channel checks
        // when this current native composition service is enabled.
        if (Wa2Resource.GetOggStream(member.Name) is not AudioStreamOggVorbis stream)
            throw new InvalidDataException("Special Voice chapter did not decode as Vorbis");
        // Keep the exact namespace/winner checks on every request. A changed
        // archive extent/mtime creates a miss, just like original-resource
        // preparation; a change during loading prevents cache publication.
        if (identity != null && identity == EnhancedOriginalResources.Describe(member.Name) &&
            member.Bytes <= CacheMemberByteLimit)
        {
            while (_cached.Count > 0 && (_cached.Count >= CacheEntryLimit ||
                _cachedMemberBytes + member.Bytes > CacheMemberByteLimit)) RemoveCached(_cached.First);
            var node = _cached.AddLast(new Cached(identity, stream, member.Bytes));
            _cachedByName.Add(member.Name, node); _cachedMemberBytes += member.Bytes;
        }
        return stream;
    }
}
