// SPDX-License-Identifier: MIT
// Independently authored native profile storage. No original save decoding.
using System;
using System.IO;
using System.Text.Json;

public sealed class PlayerProfileException : IOException
{
    public string Code { get; }
    public PlayerProfileException(string code) : base(code) { Code = code; }
}

/// <summary>A stable component directory owned by one live process.</summary>
public sealed class PlayerProfile : IDisposable
{
    public const string Schema = "wa2.native-player-profile.v1";
    private sealed record Metadata(string schema, string component, string data_directory);
    private readonly FileStream lease;
    public string Component { get; }
    public string DirectoryPath { get; }
    public string SavePath => Path.Combine(DirectoryPath, "save");
    public string DataPath { get; private set; }
    private bool disposed;

    public static string CanonicalDirectory(string path)
    {
        if (!Path.IsPathFullyQualified(path)) throw new PlayerProfileException("absolute_path_required");
        string full = Path.GetFullPath(path), current = Path.GetPathRoot(full);
        foreach (string part in full[ current.Length.. ].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, part);
            var info = new DirectoryInfo(current);
            if (info.LinkTarget != null)
                current = info.ResolveLinkTarget(true)?.FullName ?? throw new PlayerProfileException("broken_directory_link");
        }
        return Path.TrimEndingDirectorySeparator(current);
    }

    public static bool Overlap(string first, string second)
    {
        // Conservative also on case-sensitive volumes: do not risk writing into
        // data because the usual macOS volume compares paths case-insensitively.
        string a = CanonicalDirectory(first), b = CanonicalDirectory(second);
        string prefixA = Path.EndsInDirectorySeparator(a) ? a : a + Path.DirectorySeparatorChar;
        string prefixB = Path.EndsInDirectorySeparator(b) ? b : b + Path.DirectorySeparatorChar;
        return a.Equals(b, StringComparison.OrdinalIgnoreCase) ||
            a.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase) ||
            b.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase);
    }

    private static void NoLink(string path)
    {
        if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
            throw new PlayerProfileException("profile_link");
    }

    public static PlayerProfile Open(string root, string component)
    {
        if (component != "base" && component != "special") throw new PlayerProfileException("unknown_component");
        string canonical = CanonicalDirectory(root);
        Directory.CreateDirectory(canonical);
        string folder = Path.Combine(canonical, component);
        NoLink(folder);
        Directory.CreateDirectory(folder);
        string lockPath = Path.Combine(folder, "session.lock");
        NoLink(lockPath);
        FileStream lease;
        try { lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new PlayerProfileException("profile_in_use"); }
        try { return new PlayerProfile(component, folder, lease); }
        catch { lease.Dispose(); throw; }
    }

    private PlayerProfile(string component, string folder, FileStream lease)
    {
        Component = component; DirectoryPath = folder; this.lease = lease;
        NoLink(SavePath);
        string path = Path.Combine(folder, "profile.json");
        NoLink(path);
        if (!File.Exists(path)) return;
        if (new FileInfo(path).Length > 16384) throw new PlayerProfileException("profile_metadata_invalid");
        Metadata metadata;
        try { metadata = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(path)); }
        catch (JsonException) { throw new PlayerProfileException("profile_metadata_invalid"); }
        if (metadata == null || metadata.schema != Schema || metadata.component != component ||
            string.IsNullOrWhiteSpace(metadata.data_directory) || !Path.IsPathFullyQualified(metadata.data_directory))
            throw new PlayerProfileException("profile_metadata_invalid");
        DataPath = metadata.data_directory;
        if (Overlap(folder, DataPath)) throw new PlayerProfileException("profile_data_overlap");
    }

    /// <summary>Call after validating the original data. Never moves saves.</summary>
    public void SelectData(string path)
    {
        if (disposed) throw new ObjectDisposedException(nameof(PlayerProfile));
        string canonical = CanonicalDirectory(path);
        if (!Directory.Exists(canonical)) throw new PlayerProfileException("data_directory_missing");
        if (Overlap(DirectoryPath, canonical)) throw new PlayerProfileException("profile_data_overlap");
        NoLink(SavePath);
        // Refuse redirected individual save files too; the engine otherwise
        // opens its existing formats read/write. No saves are modified here.
        if (Directory.Exists(SavePath))
            foreach (string child in Directory.EnumerateFileSystemEntries(SavePath)) NoLink(child);
        Directory.CreateDirectory(SavePath);
        string target = Path.Combine(DirectoryPath, "profile.json");
        NoLink(target);
        if (DataPath == canonical && File.Exists(target)) return;
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new Metadata(Schema, Component, canonical));
        // Same-directory rename commits one complete version. A crash before
        // rename leaves the previous metadata and an ignored, retained pending
        // file; pending metadata is never silently promoted on the next launch.
        string pending = Path.Combine(DirectoryPath, "profile.pending-" + Guid.NewGuid().ToString("N"));
        using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(true);
        }
        File.Move(pending, target, true);
        DataPath = canonical;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; lease.Dispose();
        // Keep the lock inode: unlinking it allows another opener to lock a
        // different inode while an existing owner still has the old one open.
    }
}
