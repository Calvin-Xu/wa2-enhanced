// SPDX-License-Identifier: MIT
// Passive typed core observations. No result, cursor or state normalization is
// written back into the runtime. String payloads are represented by hashes.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

public static class CoreTraceState
{
    public static object Operand(Wa2Var value)
    {
        int kind=(int)value.CmdType,type=(int)value.ValType;
        if(kind==5)
        {
            if(type==3)return new {kind,type,integer=value.IntValue};
            if(type==4)return new {kind,type,bits=BitConverter.SingleToUInt32Bits(value.FloatValue)};
            if(type==5)
            {
                byte[] text=Encoding.UTF8.GetBytes(value.TextValue??throw new InvalidOperationException("Missing owned string"));
                return new {kind,type,utf8_sha256=Convert.ToHexString(SHA256.HashData(text)).ToLowerInvariant(),utf8_bytes=text.Length};
            }
        }
        if(kind is 1 or 2 or 3)return new {kind,type,index=value.IntValue};
        throw new InvalidOperationException("Unmeasured traced operand");
    }
    private static object Control(JumpEntry entry)
    {
        int used=entry.Type==7?(int)entry.Count:entry.Type==5?3:entry.Type is 2 or 3 or 6?1:0;
        return new {type=entry.Type,count=entry.Type==7?entry.Count:0,pos=entry.Pos,flag=entry.Flag,
            positions=entry.PosArr.Take(used).ToArray(),values=entry.Type==7?entry.FlagArr.Take(used).ToArray():Array.Empty<uint>()};
    }
    private static object Frame(Wa2Script script)
    {
        var locals=new List<object>();
        for(int variable=0;variable<52;variable++)for(int element=0;element<16;element++)
        {
            object value=TrialLocals.Read(script,variable,element);
            uint bits=value is int i?unchecked((uint)i):BitConverter.SingleToUInt32Bits((float)value);
            if(bits!=0)locals.Add(new {index=variable*16+element,bits});
        }
        return new {script=script.ScriptName,cursor=script.ScriptPos,exited=script.Exit,
            operands=script.Args.Select(Operand).ToArray(),locals=locals.ToArray(),controls=script.JumpEntrys.Select(Control).ToArray()};
    }
    public static object Observe(Wa2Script owner)
    {
        Wa2Script[] all=owner._engine.ScriptStack.ToArray();int index=Array.IndexOf(all,owner);
        if(index<0)throw new InvalidOperationException("Observed owner absent from live stack");
        return new {schema=1,frames=all.Skip(index).Select(Frame).ToArray(),globals=owner._engine.GameFlags,
            pending_replacement=TrialScriptReplacement.Capture(owner._engine) is {} replacement
                ?new {name=replacement.Name,label=replacement.Label}:null};
    }
    public static object ObserveActive(Wa2Script owner)
    {
        Wa2Script[] all=owner._engine.ScriptStack.ToArray();int index=Array.IndexOf(all,owner);
        if(index<0||all.Length>16||all.Distinct().Count()!=all.Length||owner._engine.Script!=all[0])
            throw new InvalidOperationException("Invalid complete observed frame chain");
        return new {schema=1,owner_index=index,frames=all.Select(Frame).ToArray(),globals=owner._engine.GameFlags,
            pending_replacement=TrialScriptReplacement.Capture(owner._engine) is {} replacement
                ?new {name=replacement.Name,label=replacement.Label}:null};
    }
}
