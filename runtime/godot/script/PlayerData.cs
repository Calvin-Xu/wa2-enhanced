// SPDX-License-Identifier: MIT
// Read-only installed-data preflight; large payloads remain decoded on demand.
using System;
using System.IO;
using System.Security.Cryptography;

public sealed class PlayerDataException : IOException
{
    public string Code { get; }
    public string Member { get; }
    public PlayerDataException(string code, string member = "") : base(code + ": " + member)
    { Code = code; Member = member; }
}

public static class PlayerData
{
    public static string Validate(string directory, string component)
    {
        if (component != "base" && component != "special") throw new PlayerDataException("unknown_component");
        string root = PlayerProfile.CanonicalDirectory(directory);
        if (!Directory.Exists(root)) throw new PlayerDataException("data_directory_missing");
        string executable = component == "base" ? "WA2.exe" : "WA2_Special.exe";
        if (!File.Exists(Path.Combine(root, executable))) throw new PlayerDataException("component_executable_missing", executable);
        Span<byte> header = stackalloc byte[16];
        foreach (var entry in PlayerDataCatalog.Entries)
        {
            if (entry.Component != component) continue;
            string file = Path.Combine(root, entry.Name);
            if (!File.Exists(file)) throw new PlayerDataException("data_file_missing", entry.Name);
            using var stream = File.OpenRead(file);
            if (stream.Length != entry.Bytes) throw new PlayerDataException("data_size_mismatch", entry.Name);
            stream.ReadExactly(header);
            if (!SHA256.HashData(header).AsSpan().SequenceEqual(Convert.FromHexString(entry.HeaderSha256)))
                throw new PlayerDataException("data_header_mismatch", entry.Name);
            if (entry.Digest.Length != 0)
            {
                stream.Position = 0;
                string hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
                if (hash != entry.Digest) throw new PlayerDataException("data_digest_mismatch", entry.Name);
            }
        }
        return root;
    }
}
