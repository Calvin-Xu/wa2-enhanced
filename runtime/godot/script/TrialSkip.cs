// SPDX-License-Identifier: MIT
// Behavior measured independently in both original Japanese executables.
// Unknown policy/save meanings stay explicit; this is not a Windows save codec.
using System;

public sealed class TrialSkip
{
    public const bool Enabled=true;
    public int Counter {get;internal set;} // Internal setter is used only by authored-state controls.
    public int Mode {get;private set;}
    public int ModeArgument {get;private set;}
    public int Policy;
    public void SetCounter(int value)=>Counter=Math.Max(0,value);
    public void BeforeMessage(){if(Enabled)SetCounter(Counter-1);}
    public void SetDemo(int mode,int argument){Mode=mode;ModeArgument=argument;}
    public int Decision(Wa2EngineMain e)
    {
        if(e.CurMessageIdx==-1)return 0;
        if(e.CurMessageIdx<0||e.CurMessageIdx>4095||e.ScriptIdx<0)
            throw new NotSupportedException("Read decision outside measured line/slot bounds");
        // The original also reads the next slot's first bit at line 4095.
        // Bound the resulting address to the actual native system-save region.
        int next=e.CurMessageIdx+1;
        long offset=(long)e.ScriptIdx*512+next/8;
        if(offset<0||offset>=0x80000||e.SysSav==null||offset>=(long)e.SysSav.GetLength())
            throw new InvalidOperationException("Read decision requires its system-save bitmap");
        e.SysSav.Seek((ulong)offset);
        bool read=(e.SysSav.Get8()&(0x80>>(next%8)))!=0;
        return read||Policy!=0?1:Counter!=0?2:0;
    }
    public bool Query(Wa2EngineMain e,bool includeDemo)
    {
        if(!includeDemo&&Mode!=0)return false;
        if(Mode==0&&e.SkipDisable){e.SkipMode=false;return false;}
        if(!e.Skipping&&!e.SkipMode)return false;
        if(Mode==0&&((int)e.Prefs.GetConfig("msg_cut_optin")&1)!=0)return true;
        return Decision(e)!=0;
    }
}
