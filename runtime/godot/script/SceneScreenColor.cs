// SPDX-License-Identifier: MIT
// Native presentation extension. Original save slices establish endpoint RGB
// persistence; this is not the original Windows slot's binary representation.
using Godot;
using System.IO;
using System.Linq;

public static class SceneScreenColor
{
    private const uint Magic=0x31464353; // SCF1
    private const uint Version=1;
    private static void Require(bool valid,string why)
    {if(!valid)throw new InvalidDataException("Screen color: "+why);}

    public static void ValidateSave(Wa2EngineMain e)
    {
        Require(!e.ScreenFade.Active,"active phase is not a legal save boundary");
        int[] rgb=e.ScreenFade.Endpoint;
        Require(rgb.All(v=>v>=0&&v<=255),"unsupported channel range");
        Require(rgb.SequenceEqual(e.ScreenFade.Current),"unsettled endpoint");
    }
    public static void Save(Godot.FileAccess file,Wa2EngineMain e)
        => Save(new SceneSaveWriter(file),e);
    internal static void Save(SceneSaveWriter file,Wa2EngineMain e)
    {
        ValidateSave(e);file.Store32(Magic);file.Store32(Version);
        foreach(int v in e.ScreenFade.Endpoint)file.Store32((uint)v);
    }
    public static int[] Read(SceneSaveReader r)
    {
        // Historical native slots omitted this state. Their original tint
        // cannot be recovered; retain their explicit neutral-load behavior.
        if(r.GetPosition()==r.GetLength())return new[]{128,128,128};
        Require(r.GetLength()-r.GetPosition()==20,"payload extent");
        Require(r.Get32()==Magic,"signature");Require(r.Get32()==Version,"version");
        int[] rgb=new int[3];
        for(int i=0;i<3;i++){uint v=r.Get32();Require(v<=255,"channel range");rgb[i]=(int)v;}
        return rgb;
    }
    public static void Load(SceneSaveReader r,Wa2EngineMain e)
    {
        int[] rgb=Read(r);
        // Inactive counters/targets are not persisted. A following command
        // begins from this endpoint, as measured in both original binaries.
        e.ScreenFade.Reset(rgb[0],rgb[1],rgb[2]);
        e.SetFBColor(new Color(rgb[0]/255f,rgb[1]/255f,rgb[2]/255f));
    }
}
