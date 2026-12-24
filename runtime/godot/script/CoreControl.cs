// Independently authored from bounded original-code control measurements.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

public static class CoreControl
{
    // The original reuses indexed frame storage after reducing active depth.
    // Fields not written by a new frame header (notably Flag) retain their bits.
    // Weak ownership avoids extending a released script's lifetime.
    private static readonly ConditionalWeakTable<Wa2Script,List<JumpEntry>> Slots=new();
    public static JumpEntry[] CaptureSlots(Wa2Script owner)
    {
        var slots=Slots.GetOrCreateValue(owner);
        for(int i=0;i<owner.JumpEntrys.Count;i++)
            if(i==slots.Count)slots.Add(owner.JumpEntrys[i]);else slots[i]=owner.JumpEntrys[i];
        return slots.ToArray();
    }
    public static void RestoreSlots(Wa2Script owner,JumpEntry[] slots,int depth)
    {
        if(slots==null||slots.Length>15||depth<0||depth>slots.Length)throw new InvalidDataException("Invalid control slot storage");
        Slots.Remove(owner);Slots.Add(owner,slots.ToList());owner.JumpEntrys=slots.Take(depth).ToList();
    }
    private static JumpEntry Top(Wa2Script owner)
    {
        if(owner.JumpEntrys.Count==0)throw new InvalidDataException("Missing structured control frame");
        return owner.JumpEntrys[^1];
    }
    private static JumpEntry Push(Wa2Script owner,uint type)
    {
        if(owner.JumpEntrys.Count>=15)throw new InvalidDataException("Control depth exceeds measured bound");
        _=CaptureSlots(owner);var slots=Slots.GetOrCreateValue(owner);int depth=owner.JumpEntrys.Count;
        if(depth==slots.Count)slots.Add(new JumpEntry());
        var entry=slots[depth];entry.Type=type;owner.JumpEntrys.Add(entry);return entry;
    }
    private static int Condition(Wa2Script owner)
    {
        if(owner.Args.Count==0)throw new InvalidDataException("Missing control condition");
        object value=owner.Args[^1].Get(owner);
        int result=value is string?0:CoreExpressions.Int(value);
        owner.Args.RemoveAt(owner.Args.Count-1);return result;
    }
    public static bool Execute(Wa2Script owner,uint opcode)
    {
        JumpEntry entry;
        switch(opcode)
        {
            case 0:return true;
            case 1:owner.Exit=true;return true;
            case 2:
                entry=Push(owner,2);entry.PosArr[0]=owner.ReadU32();entry.Pos=owner.ReadU32();break;
            case 3:
                entry=Top(owner);
                if(entry.Flag!=0)owner.ScriptPos=entry.Pos;
                else{entry.Type=3;entry.PosArr[0]=owner.ReadU32();}
                break;
            case 4:entry=Top(owner);if(entry.Flag!=0)owner.ScriptPos=entry.Pos;break;
            case 5:
                entry=Push(owner,5);entry.Pos=owner.ReadU32();
                for(int i=0;i<3;i++)entry.PosArr[i]=owner.ReadU32();break;
            case 6:entry=Push(owner,6);entry.Pos=owner.ReadU32();break;
            case 7:
                entry=Push(owner,7);entry.Count=owner.ReadU32();
                if(entry.Count>64)throw new InvalidDataException("Switch width exceeds measured bound");
                for(int i=0;i<entry.Count;i++){entry.PosArr[i]=owner.ReadU32();entry.FlagArr[i]=owner.ReadU32();}
                entry.Pos=owner.ReadU32();break;
            case 8:
                // The original emits a debug-only notice and continues unchanged.
                Godot.GD.Print("WA2 control 8 debug notice");break;
            case 10:
                int found=owner.JumpEntrys.FindLastIndex(e=>e.Type is 5 or 6 or 7);
                if(found<0)throw new InvalidDataException("Break has no enclosing measured frame");
                owner.ScriptPos=owner.JumpEntrys[found].Pos;
                owner.JumpEntrys.RemoveRange(found+1,owner.JumpEntrys.Count-found-1);break;
            case 12:owner.ScriptPos=owner.ReadU32();break;
            case 13:
                entry=Top(owner);entry.Flag=Condition(owner);
                if(entry.Flag==0)owner.ScriptPos=entry.PosArr[0]!=0?entry.PosArr[0]:entry.Pos;break;
            case 14:
                entry=Top(owner);entry.Flag=Condition(owner);owner.ScriptPos=entry.Flag==0?entry.Pos:entry.PosArr[2];break;
            case 15:
                entry=Top(owner);entry.Flag=Condition(owner);if(entry.Flag==0)owner.ScriptPos=entry.Pos;break;
            case 16:
                entry=Top(owner);entry.Flag=Condition(owner);
                if(entry.Type!=7)throw new InvalidDataException("Switch condition has no switch frame");
                uint selected=entry.Pos;
                for(int i=0;i<entry.Count;i++)
                {
                    if(entry.FlagArr[i]==unchecked((uint)entry.Flag)){selected=entry.PosArr[i];break;}
                    if(entry.FlagArr[i]==0x80000000)selected=entry.PosArr[i];
                }
                owner.ScriptPos=selected;break;
            default:throw new NotSupportedException("Unmeasured control opcode "+opcode);
        }
        return true;
    }
}
