// SPDX-License-Identifier: MIT
// Promoted from experiments/godot_reuse/TrialBgmSequence.cs for ordinary native play.
// Independently authored measured BGM composition. No proprietary code or media.
using Godot;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;

public static class TrialBgmSequence
{
    public const bool Enabled=true; // Required maintained intro/loop composer.
    private sealed record Info(long Frames,int Rate,int Channels);
    private static readonly ConditionalWeakTable<AudioStream,Info> metadata=new();
    private static readonly uint[] crc=MakeCrc();

    private static uint[] MakeCrc()
    {
        var result=new uint[256];
        for(int i=0;i<256;i++) {uint v=(uint)i<<24;for(int j=0;j<8;j++)v=(v<<1)^((v&0x80000000)!=0?0x04c11db7u:0);result[i]=v;}
        return result;
    }

    private static Info ReadInfo(byte[] bytes)
    {
        if(bytes==null || bytes.Length<58 || bytes.Length>64*1024*1024)throw new InvalidDataException("BGM Ogg extent");
        int offset=0,pages=0,rate=0,channels=0;uint serial=0;long frames=0;bool pending=false,eos=false;
        while(offset<bytes.Length)
        {
            var d=bytes.AsSpan(offset);
            if(d.Length<27 || !d[..5].SequenceEqual("OggS\0"u8))throw new InvalidDataException("BGM Ogg header");
            int flags=d[5],count=d[26],body=27+count;
            if(body>d.Length || (flags&~7)!=0 || eos || ((flags&1)!=0)!=pending || ((flags&2)!=0)!=(pages==0))
                throw new InvalidDataException("BGM Ogg framing");
            uint current=BinaryPrimitives.ReadUInt32LittleEndian(d[14..]);
            if(pages==0)serial=current;
            if(current!=serial || BinaryPrimitives.ReadUInt32LittleEndian(d[18..])!=pages)
                throw new InvalidDataException("BGM Ogg stream/sequence");
            int end=body;bool complete=false;
            for(int i=0;i<count;i++){end+=d[27+i];pending=d[27+i]==255;complete|=!pending;}
            if(end>d.Length)throw new InvalidDataException("BGM Ogg truncated page");
            uint sum=0;for(int i=0;i<end;i++)sum=(sum<<8)^crc[(sum>>24)^(i>=22&&i<26?0u:d[i])];
            if(sum!=BinaryPrimitives.ReadUInt32LittleEndian(d[22..]))throw new InvalidDataException("BGM Ogg CRC");
            long granule=BinaryPrimitives.ReadInt64LittleEndian(d[6..]);
            if(granule < -1 || (!complete && granule!=-1) || (granule>=0 && granule<frames))throw new InvalidDataException("BGM Ogg granule");
            if(granule>=0)frames=granule;
            if(pages==0)
            {
                // Supported WA2 identification shape; do not infer a general
                // Vorbis packet parser from the observed first-page layout.
                if(count!=1 || d[27]!=30 || !d.Slice(body,7).SequenceEqual("\x01vorbis"u8) ||
                   BinaryPrimitives.ReadUInt32LittleEndian(d[(body+7)..])!=0 || d[body+29]!=1)
                    throw new InvalidDataException("Unsupported BGM Vorbis identification");
                channels=d[body+11];rate=checked((int)BinaryPrimitives.ReadUInt32LittleEndian(d[(body+12)..]));
            }
            eos=(flags&4)!=0;offset+=end;pages++;
        }
        if(!eos || pending || frames<=0 || rate!=48000 || channels!=2 || frames>rate*3600L)
            throw new InvalidDataException("Unsupported BGM extent/rate/channels");
        return new Info(frames,rate,channels);
    }

    public static void Register(AudioStream stream,string member,byte[] bytes)
    {
        if(!Enabled || stream==null || !member.StartsWith("bgm_",StringComparison.OrdinalIgnoreCase))return;
        metadata.Add(stream,ReadInfo(bytes));
    }

    public static void EnsureLoaded()
    {
        if(ClassDB.ClassExists("WA2IntroLoopStream"))return;
        var status=GDExtensionManager.LoadExtension("res://addons/wa2_audio/wa2_audio.gdextension");
        if(status!=GDExtensionManager.LoadStatus.Ok && status!=GDExtensionManager.LoadStatus.AlreadyLoaded)
            throw new InvalidOperationException("BGM extension load: "+status);
        if(!ClassDB.ClassExists("WA2IntroLoopStream"))throw new InvalidOperationException("BGM extension class missing");
    }

    private static void EnsureRateAdapterLoaded()
    {
        if(ClassDB.ClassExists("WA2RateIntroLoopStream"))return;
        var status=GDExtensionManager.LoadExtension("res://addons/wa2_audio_rate/wa2_audio_rate.gdextension");
        if(status!=GDExtensionManager.LoadStatus.Ok && status!=GDExtensionManager.LoadStatus.AlreadyLoaded)
            throw new InvalidOperationException("BGM rate adapter extension load: "+status);
        if(!ClassDB.ClassExists("WA2RateIntroLoopStream"))throw new InvalidOperationException("BGM rate adapter class missing");
    }

    public static void Play(Wa2BgmAudio player,int id,bool loop,int volume)
    {
        var single=Wa2Resource.GetOggStream(string.Format("BGM_{0:D3}.OGG", id));
        var first=single ?? Wa2Resource.GetOggStream(string.Format("BGM_{0:D3}_A.OGG", id));
        var second=single ?? Wa2Resource.GetOggStream(string.Format("BGM_{0:D3}_B.OGG", id));
        if(first is not AudioStreamOggVorbis sourceA || second is not AudioStreamOggVorbis sourceB)
            throw new InvalidDataException("BGM composition requires Ogg streams");
        // Resource caching must not share per-owner Loop settings. The Vorbis
        // packet sequence can remain shared; duplicate only the stream wrappers.
        var a=(AudioStreamOggVorbis)sourceA.Duplicate();
        var b=(AudioStreamOggVorbis)sourceB.Duplicate();
        if(!loop) {a.Loop=false;b.Loop=false;player.SetLoopStream(null);player.PlaySound(a,false,0,volume);return;}
        if(!metadata.TryGetValue(sourceA,out var ai) || !metadata.TryGetValue(sourceB,out var bi))
            throw new InvalidDataException("BGM composition requires validated Ogg streams");
        // CoreAudio uses the current device's nominal mixer rate; the project
        // preference cannot force 48 kHz. Keep the measured old path at 48 kHz,
        // otherwise resample the continuous canonical composition as one stream.
        bool adaptRate=AudioServer.GetMixRate()!=48000;
        if(adaptRate)EnsureRateAdapterLoaded();else EnsureLoaded();
        a.Loop=true;b.Loop=true;
        var composed=(AudioStream)ClassDB.Instantiate(adaptRate?"WA2RateIntroLoopStream":"WA2IntroLoopStream").AsGodotObject();
        composed.Call("configure",a,b,ai.Frames,ai.Rate);composed.Call("set_priming",2);
        if(adaptRate)
        {
            var validation=composed.Call("validate_output").AsGodotDictionary();
            if(!validation["valid"].AsBool())
                throw new InvalidOperationException("BGM rate adapter refused: "+validation["reason"].AsString());
            GD.Print(JsonSerializer.Serialize(new {kind="bgm_rate_adapter",source_rate=ai.Rate,
                mixer_rate=validation["mix_rate"].AsDouble(),child_rate_scale=validation["child_rate_scale"].AsDouble(),
                child_increment=validation["child_increment"].AsInt64()}));
        }
        TrialAudio.RegisterSequence(composed,a,b,ai.Frames,bi.Frames,ai.Rate);
        player.SetLoopStream(null);player.PlaySound(composed,true,0,volume);
    }

    public static void Verify()
    {
        if(!Enabled)throw new InvalidOperationException("Composition is not enabled");
        string folder=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"),OS.GetEnvironment("WA2_TRIAL_RUN"));
        using var oracle=JsonDocument.Parse(System.IO.File.ReadAllText(Path.Combine(folder,"ogg-bgm-metadata.json")));
        var expected=new Dictionary<string,JsonElement>();
        foreach(var row in oracle.RootElement.GetProperty("rows").EnumerateArray())
        {var m=row.GetProperty("metadata");expected[m.GetProperty("sha256").GetString()]=m;}
        int checkedCount=0,rejected=0;
        foreach(var key in new List<string>(Wa2Resource.FileDic.Keys))
        {
            if(!key.StartsWith("bgm_",StringComparison.OrdinalIgnoreCase)||!key.EndsWith(".ogg",StringComparison.OrdinalIgnoreCase))continue;
            byte[] data=Wa2Resource.LoadFileBuffer(key);var actual=ReadInfo(data);
            var hash=Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
            if(!expected.TryGetValue(hash,out var want) || actual.Frames!=want.GetProperty("declared_frames").GetInt64() ||
               actual.Rate!=want.GetProperty("sample_rate").GetInt32() || actual.Channels!=want.GetProperty("channels").GetInt32())
                throw new InvalidDataException("BGM metadata disagreement: "+key);
            checkedCount++;
            if(checkedCount==1)
            {
                foreach(int offset in new[]{0,5,6,14,18,22,data.Length-1})
                {data[offset]^=1;try{ReadInfo(data);throw new Exception("Bad BGM accepted");}catch(InvalidDataException){rejected++;}finally{data[offset]^=1;}}
                try{ReadInfo(data[..^1]);throw new Exception("Truncated BGM accepted");}catch(InvalidDataException){rejected++;}
            }
        }
        if(checkedCount==0 || rejected!=8)throw new InvalidDataException("Incomplete BGM fixture");
        System.IO.File.WriteAllText(Path.Combine(folder,"bgm-metadata-result.json"),JsonSerializer.Serialize(new{checkedCount,rejected,passed=true}));
    }
}
