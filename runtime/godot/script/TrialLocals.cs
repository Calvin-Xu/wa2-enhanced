// SPDX-License-Identifier: MIT
// Independently modeled from original VM assignment/read experiments. Keep the
// legacy scalar fields for element zero and old research-save compatibility.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;

public sealed class TrialLocalData
{
    public int[] IntTail {get;set;}=new int[390];
    public int[] FloatTailBits {get;set;}=new int[390];
}
public static class TrialLocals
{
    public const bool Enabled=true;
    private const uint Magic=0x31494c54;
    private const uint MaxBytes=262144;
    public static ulong LastSavePosition {get;private set;}
    public sealed class SavedFrame
    {
        public string Name {get;set;}
        public uint Cursor {get;set;}
        public TrialLocalData Locals {get;set;}
    }
    private static void Validate(int variable,int element)
    {
        if(variable<0||variable>=52||element< -1||element>=16)
            throw new NotSupportedException($"Unmeasured local reference {variable}[{element}]");
    }
    public static object Read(Wa2Script script,int variable,int element)
    {
        Validate(variable,element);
        if(element==-1)return 0;
        int letter=variable%26;
        if(variable<26)return element==0?script.GloInts[letter]:script.TrialLocals.IntTail[letter*15+element-1];
        return element==0?script.GloFloats[letter]:BitConverter.Int32BitsToSingle(script.TrialLocals.FloatTailBits[letter*15+element-1]);
    }
    public static void Write(Wa2Script script,int variable,int element,object value)
    {
        Validate(variable,element);
        if(element==-1)return;
        if(value is not int && value is not float)throw new NotSupportedException("Unmeasured local value type");
        int letter=variable%26;
        if(variable<26)
        {
            if(value is float f&&(!float.IsFinite(f)||f<int.MinValue||(double)f>int.MaxValue))
                throw new NotSupportedException("Unmeasured float-to-int assignment range");
            int number=value is int n?n:(int)(float)value;
            if(element==0)script.GloInts[letter]=number;else script.TrialLocals.IntTail[letter*15+element-1]=number;
        }
        else
        {
            float number=value is float f?f:(float)(int)value;
            if(element==0)script.GloFloats[letter]=number;else script.TrialLocals.FloatTailBits[letter*15+element-1]=BitConverter.SingleToInt32Bits(number);
        }
    }
    public static void Save(Godot.FileAccess file,Wa2EngineMain e)
        => Save(new SceneSaveWriter(file),e);
    internal static void Save(SceneSaveWriter file,Wa2EngineMain e)
    {
        if(!Enabled)return;
        ValidateSave(e);
        var frames=e.ScriptStack.Select(s=>new SavedFrame{Name=s.ScriptName,Cursor=s.ScriptPos,Locals=s.TrialLocals}).ToArray();
        byte[] data=JsonSerializer.SerializeToUtf8Bytes(frames);
        if(data.Length>MaxBytes)throw new InvalidDataException("Local save budget");
        if (!file.IsMemoryBacked) LastSavePosition=file.GetPosition();
        file.Store32(Magic);file.Store32(1);file.Store32((uint)data.Length);file.StoreBuffer(data);
    }
    public static void ValidateSave(Wa2EngineMain e)
    {
        if(!Enabled)return;
        if(e.ScriptStack.Count>16||e.ScriptStack.Any(s=>s.TrialLocals?.IntTail?.Length!=390||s.TrialLocals.FloatTailBits?.Length!=390))
            throw new NotSupportedException("Unmeasured local save shape");
    }
    public static void Load(Godot.FileAccess file,Wa2EngineMain e)
        =>Load(new SceneSaveReader(file),e);
    public static void Load(SceneSaveReader file,Wa2EngineMain e)
    {
        if(!Enabled)return;
        ulong start=file.GetPosition();
        if(file.GetLength()-start<4||file.Get32()!=Magic){file.Seek(start);return;}
        if(file.GetLength()-file.GetPosition()<8||file.Get32()!=1)throw new InvalidDataException("Local save header");
        uint size=file.Get32();
        if(size>MaxBytes||size>file.GetLength()-file.GetPosition())throw new InvalidDataException("Local save length");
        var frames=JsonSerializer.Deserialize<SavedFrame[]>(file.GetBuffer(size));
        if(frames==null||frames.Length>16||frames.Length!=e.ScriptStack.Count)throw new InvalidDataException("Local save frames");
        var scripts=e.ScriptStack.ToArray();
        for(int i=0;i<frames.Length;i++)
        {
            var frame=frames[i];
            if(frame?.Locals?.IntTail?.Length!=390||frame.Locals.FloatTailBits?.Length!=390||
               frame.Name!=scripts[i].ScriptName||frame.Cursor!=scripts[i].ScriptPos)throw new InvalidDataException("Local save identity");
        }
        for(int i=0;i<frames.Length;i++)scripts[i].TrialLocals=frames[i].Locals;
    }
}
