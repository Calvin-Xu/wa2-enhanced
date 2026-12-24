// SPDX-License-Identifier: MIT
// Native-only extension for the second bitmap scale axis omitted by old slots.
// Original independent rectangle restoration is measured separately; this is
// not an implementation or copy of the original Windows descriptor format.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

public static class SceneBitmapGeometry
{
    private const uint Magic=0x31535942; // BYS1
    private const uint Version=1;
    private const int Maximum=4096; // Native format budget, not an original limit.
    private static void Require(bool valid,string reason)
    {if(!valid)throw new InvalidDataException("Bitmap geometry: "+reason);}

    public static void ValidateSave(Wa2EngineMain e)
    {
        Require(e.BmpDict.Count<=Maximum,"count budget");
        foreach(var sprite in e.BmpDict.Values)
            Require(float.IsFinite(sprite.Scale.Y),"nonfinite Y scale");
    }
    public static void Save(Godot.FileAccess file,Wa2EngineMain e)
        => Save(new SceneSaveWriter(file),e);
    internal static void Save(SceneSaveWriter file,Wa2EngineMain e)
    {
        ValidateSave(e);
        file.Store32(Magic);file.Store32(Version);file.Store32((uint)e.BmpDict.Count);
        foreach(var pair in e.BmpDict.OrderBy(p=>p.Key))
        {file.Store32(unchecked((uint)pair.Key));file.StoreFloat(pair.Value.Scale.Y);}
    }
    // Both preflight and apply consume the same immutable presentation buffer.
    // An absent extension is a legacy slot: no historical Y value can be inferred.
    public static Dictionary<int,float> Read(SceneSaveReader r,IEnumerable<int> bitmapKeys)
    {
        var result=new Dictionary<int,float>();
        if(r.GetPosition()==r.GetLength())return result;
        Require(r.Get32()==Magic,"signature");Require(r.Get32()==Version,"version");
        uint count=r.Get32();var keys=new HashSet<int>(bitmapKeys);
        Require(count<=Maximum&&count==keys.Count,"key extent");
        // Later presentation extensions are validated by the caller after
        // this exact count. The complete preflight still rejects unknown tails.
        Require(r.GetLength()-r.GetPosition()>=count*8UL,"payload extent");
        for(uint i=0;i<count;i++)
        {
            int key=unchecked((int)r.Get32());float scale=r.GetFloat();
            Require(keys.Contains(key)&&result.TryAdd(key,scale),"unknown or duplicate key");
            Require(float.IsFinite(scale),"nonfinite Y scale");
        }
        return result;
    }
    public static void Load(SceneSaveReader r,Wa2EngineMain e)
    {
        var scales=Read(r,e.BmpDict.Keys);
        foreach(var pair in scales)
        {
            var sprite=e.BmpDict[pair.Key];
            sprite.Scale=new Vector2(sprite.Scale.X,pair.Value);
        }
    }
}
