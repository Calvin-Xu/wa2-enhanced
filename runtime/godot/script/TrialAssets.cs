// Independently authored adapter using the measured KCAP/LAC and TGA layouts.
// User data stays external. See tools/archives.py and phase1_fixtures.py for
// independent decoders/oracles. This does not assert original override semantics.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Collections.Generic;

public static class TrialAssets
{
    public const bool GraphicsHistory = true;
    private const int Limit = 128 * 1024 * 1024;
    private static string folder;
    private static readonly object logLock = new();
    private static readonly Dictionary<string, long> tableEnds = new();
    public static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
    public static void Log(object row)
    {
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1") return;
        lock (logLock) System.IO.File.AppendAllText(Path.Combine(folder, "direct-assets.jsonl"), JsonSerializer.Serialize(row)+"\n");
    }
    public static void Initialize()
    {
        folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") != "1") Directory.CreateDirectory(folder);
        string root = OS.GetEnvironment("WA2_TRIAL_DATA");
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException("WA2_TRIAL_DATA must name the installed component");
        Wa2Resource.ResPath = root.TrimEnd('/') + "/";
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        string[] names = OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special"
            ? new[] {"BGM.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK", "fnt.pak", "patch.pak"}
            : new[] {"BGM.PAK", "IC/BGM.PAK", "IC/bak.pak", "IC/grp.pak", "IC/char.pak", "IC/VOICE.PAK", "IC/SE.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK", "fnt.pak"};
        // Reuse the upstream index and precedence. Bound the index table before
        // its reader runs; validate every selected payload separately below.
        Span<byte> header = stackalloc byte[16];
        foreach (string name in names)
        {
            string path = Path.Combine(root, name);
            using var file = System.IO.File.OpenRead(path);
            file.ReadExactly(header);
            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header);
            uint count;
            long table;
            if (magic == 0x5041434b) { count = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]); table = 16L+44L*count; }
            else if (magic == 0x0043414c) { count = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]); table = 8L+40L*count; }
            else throw new InvalidDataException("Unknown archive header: " + name);
            if (count > 1000000 || table > file.Length) throw new InvalidDataException("Archive index exceeds file: " + name);
            tableEnds[name] = table;
            Wa2Resource.LoadPak(name);
        }
        Log(new {kind="initialized", component=OS.GetEnvironment("WA2_TRIAL_COMPONENT"), archives=names,
            members=Wa2Resource.FileDic.Count, scope="Upstream lookup order, plus fnt; Special patch-last remains a hypothesis"});
    }
    public static FileEntry Resolve(string path)
    {
        if (!path.StartsWith("res://assets/", StringComparison.Ordinal) || path.Contains("..") || path.Contains('\\'))
            throw new InvalidDataException("Unexpected virtual resource path");
        string name = Path.GetFileName(path).ToLowerInvariant();
        string[] candidates = name.EndsWith(".wa2tex")
            ? new[] {Path.ChangeExtension(name, ".tga"), Path.ChangeExtension(name, ".bmp")}
            : name.EndsWith(".wa2wav") ? new[] {Path.ChangeExtension(name, ".wav")} : Array.Empty<string>();
        return candidates.Select(n => Wa2Resource.FileDic.GetValueOrDefault(n)).FirstOrDefault(e => e != null)
            ?? throw new FileNotFoundException("No original member for " + path);
    }
    public static byte[] Read(FileEntry entry)
    {
        if (entry.Size > Limit || entry.Crypted > 1) throw new InvalidDataException("Unsupported member size/flag");
        using var stream = System.IO.File.OpenRead(Path.Combine(Wa2Resource.ResPath, entry.PkgPath));
        if (entry.Offset<tableEnds[entry.PkgPath] || (long)entry.Offset+entry.Size > stream.Length)
            throw new InvalidDataException("Member exceeds archive payload bounds");
        stream.Position = entry.Offset;
        byte[] stored = new byte[entry.Size];
        stream.ReadExactly(stored);
        bool graphics = GraphicsHistory && (entry.FileName.EndsWith(".tga", StringComparison.OrdinalIgnoreCase) ||
                                              entry.FileName.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase));
        return DecodeStored(stored, entry.Crypted, graphics);
    }
    public static byte[] DecodeStored(byte[] stored, uint flag, bool graphicsHistory=false)
    {
        if (stored.Length > Limit || flag > 1) throw new InvalidDataException("Unsupported member size/flag");
        if (flag == 0 || stored.Length == 0) return stored;
        if (stored.Length < 8 || BitConverter.ToUInt32(stored, 0) != stored.Length)
            throw new InvalidDataException("Compressed member size header mismatch");
        uint count = BitConverter.ToUInt32(stored, 4);
        if (count > Limit) throw new InvalidDataException("Decoded member exceeds limit");
        byte[] output = new byte[count], ring = new byte[4096];
        // Original graphics helper initializes this prefix to spaces. The
        // separate generic decoder initializes it to zero; retain that default.
        // A fresh zero tail is supplied here; stateful tail reads remain a gate.
        if(graphicsHistory)Array.Fill(ring,(byte)0x20,0,0xfee);
        int src = 8, dst = 0, write = 0xfee;
        while (dst < output.Length)
        {
            if (src == stored.Length) throw new InvalidDataException("Truncated LZSS control");
            byte flags = stored[src++];
            for (int bit=0; bit<8 && dst<output.Length; ++bit)
            {
                if (src >= stored.Length) throw new InvalidDataException("Truncated LZSS item");
                if ((flags & (1<<bit)) != 0)
                {
                    byte value = stored[src++]; output[dst++] = value; ring[write] = value; write = (write+1)&4095;
                }
                else
                {
                    if (src+2 > stored.Length) throw new InvalidDataException("Truncated LZSS match");
                    int lo=stored[src++], hi=stored[src++], read=lo|((hi&0xf0)<<4), length=(hi&15)+3;
                    if (dst+length > output.Length) throw new InvalidDataException("LZSS match exceeds output");
                    while (length-- > 0) { byte value=ring[read]; read=(read+1)&4095; output[dst++]=value; ring[write]=value; write=(write+1)&4095; }
                }
            }
        }
        if (src != stored.Length) throw new InvalidDataException("Unconsumed LZSS bytes");
        return output;
    }
    public static Image DecodeTga(byte[] raw)
    {
        // A full256-entry palette admits every possible8-bit index. Keep all
        // other formats/layouts, including indexed RLE and depth0, unchanged.
        if (raw.Length<18 || !BitConverter.IsLittleEndian || raw[1]!=1 || raw[2]!=1 ||
            raw[16]!=8 || raw[7]!=32 || BitConverter.ToUInt16(raw,3)!=0 ||
            BitConverter.ToUInt16(raw,5)!=256)
            return DecodeTgaGeneric(raw);
        int width=BitConverter.ToUInt16(raw,12),height=BitConverter.ToUInt16(raw,14);
        int count=checked(width*height);
        if (count==0 || count>Limit/4 || (raw[17]&0xc0)!=0)
            throw new InvalidDataException("Unsupported TGA layout");
        int palette=18+raw[0],src=palette+256*4;
        if (src>raw.Length) throw new InvalidDataException("Truncated TGA palette");
        byte[] rgba=new byte[count*4];
        if (src+count>raw.Length) throw new InvalidDataException("TGA packet bounds");
        Span<uint> colors=stackalloc uint[256];
        for (int i=0;i<256;i++)
        {
            uint bgra=BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(palette+i*4,4));
            colors[i]=(bgra&0xff00ff00u)|((bgra&0xffu)<<16)|((bgra>>16)&0xffu);
        }
        Span<uint> pixels=MemoryMarshal.Cast<byte,uint>(rgba);
        bool top=(raw[17]&32)!=0,right=(raw[17]&16)!=0;
        for (int y=0;y<height;y++)
        {
            ReadOnlySpan<byte> input=raw.AsSpan(src+y*width,width);
            Span<uint> output=pixels.Slice((top?y:height-1-y)*width,width);
            if (right)
                for (int x=0;x<width;x++) output[width-1-x]=colors[input[x]];
            else
                for (int x=0;x<width;x++) output[x]=colors[input[x]];
        }
        return Image.CreateFromData(width,height,false,Image.Format.Rgba8,rgba);
    }
    private static Image DecodeTgaGeneric(byte[] raw)
    {
        if (raw.Length < 18) throw new InvalidDataException("Short TGA header");
        int width=BitConverter.ToUInt16(raw,12), height=BitConverter.ToUInt16(raw,14);
        int count=checked(width*height), type=raw[2], bits=raw[16] == 0 ? 32 : raw[16];
        int mapFirst=BitConverter.ToUInt16(raw,3), mapCount=BitConverter.ToUInt16(raw,5), mapBits=raw[7];
        bool indexed=type==1 || type==9, grey=type==3 || type==11, rle=type>=9;
        if (count == 0 || count > Limit/4 || (raw[17]&0xc0)!=0 ||
            !(type==1 || type==2 || type==3 || type==9 || type==10 || type==11) ||
            (indexed && (raw[1]!=1 || (bits!=8 && bits!=16) || (mapBits!=24 && mapBits!=32))) ||
            (!indexed && (raw[1]!=0 || (grey ? bits!=8 : bits!=24 && bits!=32))))
            throw new InvalidDataException("Unsupported TGA layout");
        int palette=18+raw[0], src=checked(palette+(indexed ? mapCount*(mapBits/8) : 0));
        if (src > raw.Length) throw new InvalidDataException("Truncated TGA palette");
        byte[] rgba = new byte[count*4];
        int cursor=0;
        void Pixel(int input)
        {
            int x=cursor%width, y=cursor/width;
            if ((raw[17]&32)==0) y=height-1-y;
            if ((raw[17]&16)!=0) x=width-1-x;
            int dst=(y*width+x)*4, p=input;
            if (indexed)
            {
                int index=bits==8 ? raw[p] : BitConverter.ToUInt16(raw,p);
                if (index<mapFirst || index>=mapFirst+mapCount) throw new InvalidDataException("TGA palette index");
                p=palette+(index-mapFirst)*(mapBits/8);
            }
            rgba[dst] = grey ? raw[p] : raw[p+2];
            rgba[dst+1] = grey ? raw[p] : raw[p+1];
            rgba[dst+2] = raw[p];
            rgba[dst+3] = (indexed ? mapBits : bits)==32 ? raw[p+3] : (byte)255;
            cursor++;
        }
        while (cursor<count)
        {
            int run=1; bool repeat=false;
            if (rle) { if (src>=raw.Length) throw new InvalidDataException("Truncated TGA packet"); int tag=raw[src++]; run=(tag&127)+1; repeat=(tag&128)!=0; }
            if (cursor+run>count || src+(repeat ? 1 : run)*(bits/8)>raw.Length) throw new InvalidDataException("TGA packet bounds");
            if (repeat) { for(int i=0;i<run;i++) Pixel(src); src+=bits/8; }
            else for(int i=0;i<run;i++) { Pixel(src); src+=bits/8; }
        }
        return Image.CreateFromData(width, height, false, Image.Format.Rgba8, rgba);
    }
    public static Resource Load(string path)
    {
        FileEntry entry = Resolve(path);
        byte[] data = Read(entry);
        // Guard before constructing a diagnostic row: Log itself cannot avoid
        // eagerly copying/hashing large pixel arrays passed as its arguments.
        bool diagnostics = OS.GetEnvironment("WA2_NATIVE_PLAYER") != "1";
        string rawHash = diagnostics ? Hash(data) : null;
        Resource result;
        if (path.EndsWith(".wa2tex", StringComparison.OrdinalIgnoreCase))
        {
            using Image image = entry.FileName.EndsWith(".tga") ? DecodeTga(data) : new Image();
            if (entry.FileName.EndsWith(".bmp"))
            {
                if (image.LoadBmpFromBuffer(data)!=Error.Ok) throw new InvalidDataException("BMP decode failed");
                image.Convert(Image.Format.Rgba8);
            }
            result = ImageTexture.CreateFromImage(image);
            if (diagnostics) Log(new {kind="texture", path, archive=entry.PkgPath, member=entry.FileName, decoded_sha256=rawHash,
                width=image.GetWidth(), height=image.GetHeight(), pixels_sha256=Hash(image.GetData())});
        }
        else
        {
            result = AudioStreamWav.LoadFromBuffer(data) ?? throw new InvalidDataException("WAV decode failed");
            TrialAudio.Register((AudioStream)result, entry.FileName, data);
            if (diagnostics) Log(new {kind="audio", path, archive=entry.PkgPath, member=entry.FileName, decoded_sha256=rawHash,
                seconds=((AudioStream)result).GetLength()});
        }
        result.ResourceName = entry.FileName;
        return result;
    }
    public static string VirtualPath(string path) => Path.ChangeExtension(path,
        path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? ".wa2tex" : ".wa2wav");
}
