// SPDX-License-Identifier: MIT
// Independently authored numeric-name adapter. Names are read from the user's
// hash-identified executable; no proprietary string table is embedded here.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Reflection.PortableExecutable;
using System.Buffers.Binary;

public static class TrialSpeaker
{
    private static string[] names;
    private static JapaneseTextSource[] sources;
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    public static string TextHash(string value) => Hash(Encoding.UTF8.GetBytes(value ?? ""));
    private static void Log(object row)
    {
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1") return;
        string folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        Directory.CreateDirectory(folder);
        System.IO.File.AppendAllText(Path.Combine(folder, "speakers.jsonl"), JsonSerializer.Serialize(row)+"\n");
    }
    private static void Initialize()
    {
        if (names != null) return;
        bool special = OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special";
        string file = special ? "WA2_Special.exe" : "WA2.exe";
        string expected = special ? "e1d8d784316c700418817ada175c808ce772dc5b42db01ac6340bd55437816eb" :
            "c395d93f74695d2bb7a4fb2fe30486a5d37715b4c30bf20451883569bba3990b";
        string path = Path.Combine(OS.GetEnvironment("WA2_TRIAL_DATA"), file);
        long length = new FileInfo(path).Length;
        if (length <= 0 || length > 32*1024*1024) throw new InvalidDataException("Speaker executable size is unsupported");
        byte[] data = System.IO.File.ReadAllBytes(path);
        if (Hash(data) != expected) throw new InvalidDataException("Unknown original executable for speaker names");
        using var pe = new PEReader(new MemoryStream(data, false));
        if (pe.PEHeaders.PEHeader.Magic != PEMagic.PE32 || pe.PEHeaders.PEHeader.ImageBase != 0x400000)
            throw new InvalidDataException("Unexpected speaker PE layout");
        int rva = special ? 0xbb340 : 0xbe348;
        var table = pe.GetSectionData(rva).GetContent(0, 32*4).ToArray();
        var result = new string[32];
        var encoded = new JapaneseTextSource[32];
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var encoding = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        for (int i=0; i<result.Length; i++)
        {
            uint pointer = BinaryPrimitives.ReadUInt32LittleEndian(table.AsSpan(i*4,4));
            if (pointer == 0) { result[i] = ""; encoded[i]=JapaneseTextSource.FromText(""); continue; }
            if (pointer < 0x400000) throw new InvalidDataException("Speaker pointer outside image");
            var block = pe.GetSectionData(checked((int)(pointer-0x400000)));
            var raw = block.GetContent(0, Math.Min(128, block.Length)).ToArray();
            int end = Array.IndexOf(raw, (byte)0);
            if (end < 0) throw new InvalidDataException("Speaker string exceeds measured bound");
            encoded[i]=JapaneseTextSource.FromBytes(raw.AsSpan(0,end).ToArray());
            result[i] = encoded[i].Text;
        }
        names = result;
        sources = encoded;
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") != "1")
        Log(new {kind="speaker_table", executable=file, executable_sha256=expected, count=names.Length,
            identities=names.Select((name,index) => new {index, utf8_sha256=TextHash(name)}).ToArray(),
            scope="Measured 32 table slots including nulls 26..29; out-of-range IDs are unsupported, not emulated"});
    }
    public static string Resolve(int id)
    {
        if (id == -1) return "";
        if (id < 0 || id >= 32) throw new InvalidDataException("Unverified numeric speaker ID: "+id);
        Initialize();
        return names[id];
    }
    public static bool Apply(Wa2EngineMain engine, Wa2Var argument, string command)
    {
        object value = argument.Get();
        string text = value is string explicitName ? explicitName :
            value is int id ? Resolve(id) : throw new InvalidDataException("Unverified speaker argument type");
        var source=value is string ? argument.GetTextSource(engine.Script) :
            value is int index && index>=0 ? sources[index] : JapaneseTextSource.FromText("");
        engine.AdvMain.NameLabel.AssignTextValue(text,source);
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") != "1")
        Log(new {kind="speaker_set", command, script=engine.Script?.ScriptName, cursor=engine.Script?.ScriptPos,
            numeric_id=value is int n ? (int?)n : null, utf8_sha256=TextHash(text),
            scope="Name text only; WN2 non-default styling and original update scheduling remain unverified"});
        return true;
    }
}
