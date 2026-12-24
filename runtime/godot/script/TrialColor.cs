// SPDX-License-Identifier: MIT
// Independently authored from bounded original-routine measurements.
// User AMP/image bytes are loaded at runtime; nothing proprietary is embedded.
using Godot;
using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Collections.Generic;

public static class TrialColor
{
    public const bool Enabled = true;
    public static int BackgroundChroma { get; private set; } = 256;
    public static int CharacterChroma { get; private set; } = 256;
    public static string BackgroundEffect { get; private set; } = "";
    public static string CharacterEffect { get; private set; } = "";
    public static string BackgroundCurve { get; private set; } = "";
    private static readonly Dictionary<string,byte[]> Curves=new(StringComparer.OrdinalIgnoreCase);
    private static readonly string[] TimeCurves={"","evening.amp","night.amp","indoor.amp"};
    private const uint SaveMagic=0x314c4354;
    public static object State()=>new {background_chroma=BackgroundChroma,character_chroma=CharacterChroma,
        background_effect=BackgroundEffect,character_effect=CharacterEffect,background_curve=BackgroundCurve};
    public static void Reset(){BackgroundChroma=CharacterChroma=256;BackgroundEffect=CharacterEffect=BackgroundCurve="";}
    public static void SetChroma(int value,int target)
    {
        if(!Enabled)return;
        if(target==0||target==1)BackgroundChroma=value;
        if(target==0||target==2)CharacterChroma=value;
    }
    public static void SetEffect(string value,int target)
    {
        if(!Enabled)return;
        value??="";
        if(target==0||target==1)BackgroundEffect=value;
        if(target==0||target==2)CharacterEffect=value;
    }
    public static void SelectBackground(string path,int type)
    {
        // Original CG/H image branches preserve the preceding background curve.
        if(Enabled&&type==0)BackgroundCurve=Path.ChangeExtension(path,".amp").ToLowerInvariant();
    }
    public static string CharacterPrimary(int time,Func<string,bool> exists)
    {
        if(BackgroundCurve!=""&&exists(BackgroundCurve))return BackgroundCurve;
        if(time<0||time>=TimeCurves.Length)throw new InvalidDataException("Unmeasured character time mode");
        return TimeCurves[time];
    }
    public static byte[] Curve(string path)
    {
        if(string.IsNullOrEmpty(path))return Array.Empty<byte>();
        if(Curves.TryGetValue(path,out var result))return result;
        result=Wa2Resource.LoadFileBuffer(path.ToLowerInvariant());
        if(result==null)throw new InvalidDataException("Required color curve is absent: "+path);
        if(result.Length!=256&&result.Length!=768&&result.Length!=1280)throw new InvalidDataException("Unmeasured AMP length");
        Curves[path]=result;return result;
    }
    public static byte[] Transform(byte[] input,int chroma,byte[] curve,bool rgba=true)
    {
        if(input.Length%4!=0||chroma<0||chroma>256)throw new InvalidDataException("Unmeasured color bounds");
        if(curve.Length!=0&&curve.Length!=256&&curve.Length!=768&&curve.Length!=1280)throw new InvalidDataException("Unmeasured AMP length");
        byte[] output=(byte[])input.Clone();int ri=rgba?0:2,bi=rgba?2:0;
        for(int i=0;i<output.Length;i+=4)
        {
            int r=output[i+ri],g=output[i+1],b=output[i+bi];
            if(chroma!=256)
            {
                int gray=(77*r+151*g+28*b)>>8;
                if(chroma==0)r=g=b=gray;
                else{int grayPart=(gray*(255-chroma))>>8;r=((r*chroma)>>8)+grayPart;g=((g*chroma)>>8)+grayPart;b=((b*chroma)>>8)+grayPart;}
            }
            if(curve.Length==256){r=curve[r];g=curve[g];b=curve[b];}
            else if(curve.Length==768){r=curve[r];g=curve[256+g];b=curve[512+b];}
            else if(curve.Length==1280){r=curve[curve[256+r]];g=curve[curve[512+g]];b=curve[curve[768+b]];}
            output[i+ri]=(byte)r;output[i+1]=(byte)g;output[i+bi]=(byte)b;
        }
        return output;
    }
    public static ImageTexture LoadBackground(string path)=>Load(path,BackgroundChroma,BackgroundEffect,"");
    public static ImageTexture LoadCharacter(string path)=>Load(path,CharacterChroma,
        CharacterPrimary(Wa2EngineMain.Engine.TimeMode,p=>Wa2Resource.FileDic.ContainsKey(p.ToLowerInvariant())),CharacterEffect);
    private static ImageTexture Load(string path,int chroma,string primary,string secondary)
    {
        path=path.ToLowerInvariant();byte[] raw=Wa2Resource.LoadFileBuffer(path);
        if(raw==null)return null; // Retain caller behavior for an absent image.
        using var image=EnhancedOriginalResources.ReadyTga(raw)??new Image();
        if(image.IsEmpty())
        {
            if(image.LoadTgaFromBuffer(raw)!=Error.Ok)throw new InvalidDataException("Scene TGA decode failed");
        }
        image.Convert(Image.Format.Rgba8);
        byte[] a=Curve(primary),b=Curve(secondary),pixels=Transform(image.GetData(),chroma,a);
        if(b.Length!=0)pixels=Transform(pixels,256,b);
        image.SetData(image.GetWidth(),image.GetHeight(),false,Image.Format.Rgba8,pixels);
        ImageTexture texture=ImageTexture.CreateFromImage(image);texture.ResourceName=path;
        EnhancedArtwork.Register(image,texture,path);
        string folder=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"),OS.GetEnvironment("WA2_TRIAL_RUN"));
        if(!NativePlayerMode.Enabled && Directory.Exists(folder))System.IO.File.AppendAllText(Path.Combine(folder,"colors.jsonl"),JsonSerializer.Serialize(new{
            kind="scene_color",path,chroma,primary,secondary,primary_sha256=TrialAssets.Hash(a),secondary_sha256=TrialAssets.Hash(b),
            decoded_rgba_sha256=TrialAssets.Hash(pixels),background_curve=BackgroundCurve})+"\n");
        return texture;
    }
    private static void WriteString(SceneSaveWriter file,string value)
    {
        byte[] b=Encoding.UTF8.GetBytes(value);if(b.Length>256)throw new InvalidDataException("Color save string bound");
        file.Store32((uint)b.Length);file.StoreBuffer(b);
    }
    private static string ReadString(SceneSaveReader file)
    {
        if(file.GetLength()-file.GetPosition()<4)throw new InvalidDataException("Short color save string length");
        uint n=file.Get32();if(n>256||file.GetLength()-file.GetPosition()<n)throw new InvalidDataException("Short color save string");
        return new UTF8Encoding(false,true).GetString(file.GetBuffer(n));
    }
    public static void Save(Godot.FileAccess file)
        => Save(new SceneSaveWriter(file));
    internal static void Save(SceneSaveWriter file)
    {
        if(!Enabled)return;
        file.Store32(SaveMagic);file.Store32(1);file.Store32((uint)BackgroundChroma);file.Store32((uint)CharacterChroma);
        WriteString(file,BackgroundEffect);WriteString(file,CharacterEffect);WriteString(file,BackgroundCurve);
    }
    public static void LoadSave(Godot.FileAccess file,Wa2EngineMain e)
        =>LoadSave(new SceneSaveReader(file),e);
    public static void LoadSave(SceneSaveReader file,Wa2EngineMain e)
    {
        if(!Enabled)return;
        ulong pos=file.GetPosition();
        if(file.GetLength()-pos<4||file.Get32()!=SaveMagic)
        {
            file.Seek(pos);Reset();SetEffect(e.EffectMode,0);
            if(e.BgInfo.Path.StartsWith("B",StringComparison.OrdinalIgnoreCase))SelectBackground(e.BgInfo.Path,0);
            GD.Print("Legacy native save lacks measured color state; defaults used, color fidelity unknown.");return;
        }
        if(file.GetLength()-file.GetPosition()<12||file.Get32()!=1)throw new InvalidDataException("Unknown/short color save extension");
        uint bg=file.Get32(),chr=file.Get32();if(bg>256||chr>256)throw new InvalidDataException("Color save chroma bound");
        string bgEffect=ReadString(file),chrEffect=ReadString(file),bgCurve=ReadString(file);
        BackgroundChroma=(int)bg;CharacterChroma=(int)chr;BackgroundEffect=bgEffect;CharacterEffect=chrEffect;BackgroundCurve=bgCurve;
    }
}
