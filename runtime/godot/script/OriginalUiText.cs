// SPDX-License-Identifier: MIT
// Measured metadata only. Japanese UI text is read from the user's executable,
// never executed or bundled. See docs/ORIGINAL_UI_RESEARCH.md and its catalog.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public enum OriginalUiMessage { LoadDone, SaveDone, LoadConfirm, OverwriteConfirm, QuickLoadConfirm, ResetOptionsConfirm }

public static class OriginalUiText
{
    private sealed record Entry(int BaseOffset, int SpecialOffset, int Bytes, string Sha256);
    private static readonly Entry[] Entries = {
        new(0xa1dc4,0x9ea64,31,"5532d33296d4e549c1eefb700ba810f3dd97f97d849f11721215851daf1666c0"),
        new(0xa1de4,0x9ea84,30,"b64fed605c284b38a9a03d5ec48368babb016607002a6c73df390658bac4c8de"),
        new(0xa1e10,0x9eab0,50,"63f41a738f6c63f2a8db9c28ff9f3ad05d6a45ddb99d68a6d9d76a9844730c0b"),
        new(0xa1e44,0x9eae4,52,"c18e81f05d5b764846c86f606b3cf5234e4a8156833720580c3e9dcd10107a9f"),
        new(0xa1f00,0x9eb98,50,"55c1556ca769dfc97888af971e16655775237ecbaddc0ec55ba91514fbb4a90e"),
        new(0xa1f34,0x9ebcc,50,"409413860eb8517664c1f278d0e91bb1d4c6e573980404ea71b8612119c5b546")
    };
    private static string root, component;
    private static string[] messages;
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    public static string[] ReadVerified(byte[] executable, string profile)
    {
        string expected = profile switch {
            "base" => "c395d93f74695d2bb7a4fb2fe30486a5d37715b4c30bf20451883569bba3990b",
            "special" => "e1d8d784316c700418817ada175c808ce772dc5b42db01ac6340bd55437816eb",
            _ => throw new InvalidDataException("Unknown original Japanese UI profile")
        };
        if(executable.Length > 2*1024*1024 || Hash(executable)!=expected)
            throw new InvalidDataException("Unrecognized Japanese game executable for UI text; the measured Extended Edition version is required.");
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding=Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
        var result=new string[Entries.Length];
        for(int i=0;i<Entries.Length;i++) {
            var entry=Entries[i];int offset=profile=="base"?entry.BaseOffset:entry.SpecialOffset;
            if(offset<0 || offset+entry.Bytes>=executable.Length || executable[offset+entry.Bytes]!=0)
                throw new InvalidDataException("Invalid original UI string boundary");
            var bytes=executable.AsSpan(offset,entry.Bytes);
            if(Hash(bytes)!=entry.Sha256)throw new InvalidDataException("Original UI string identity changed");
            string text=encoding.GetString(bytes);
            if(!text.StartsWith("<F20",StringComparison.Ordinal) || !text.EndsWith('>') ||
                !encoding.GetBytes(text).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Unknown original UI encoding or markup");
            result[i]=text;
        }
        return result;
    }

    public static void Initialize(string dataRoot,string profile)
    {
        string normalized=Path.GetFullPath(dataRoot);
        if(root==normalized && component==profile && messages!=null)return;
        string name=profile switch {"base"=>"WA2.exe","special"=>"WA2_Special.exe",
            _=>throw new InvalidDataException("Unknown original Japanese UI profile")};
        using var file=System.IO.File.OpenRead(Path.Combine(normalized,name));
        if(file.Length>2*1024*1024)throw new InvalidDataException("Unexpected original UI executable size");
        var bytes=new byte[(int)file.Length];file.ReadExactly(bytes);
        var verified=ReadVerified(bytes,profile);
        // Install only after every entry validates; failures retain prior cache.
        root=normalized;component=profile;messages=verified;
    }

    public static string Get(OriginalUiMessage role)
    {
        Initialize(Wa2Resource.ResPath,Godot.OS.GetEnvironment("WA2_TRIAL_COMPONENT"));
        if(!Enum.IsDefined(role))throw new ArgumentOutOfRangeException(nameof(role));
        return messages[(int)role];
    }

    public static bool IsCompletion(string text) => messages!=null &&
        (text==messages[(int)OriginalUiMessage.SaveDone] || text==messages[(int)OriginalUiMessage.LoadDone]);

    public static bool TryDescribe(string text,out string plain)
    {
        // Only data actually verified above may enter the original-font path.
        bool known=messages!=null && messages.Contains(text);
        plain=known?text[4..^1]:text;
        return known;
    }
}
