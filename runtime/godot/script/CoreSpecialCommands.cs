// Independently authored boundary for original Japanese Special FNC 240..242.
// Evidence: native-special-commands-core-v1-original-01 (342 authored programs).
// These are measured diagnostic commands, not implemented visual/trophy systems.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

public static class CoreSpecialCommands
{
    public sealed record Warning(uint Function, string Name, int Argument)
    {
        public string Text => Name+"[ "+Argument.ToString(CultureInfo.InvariantCulture)+" ]";
        public bool RequiresAcknowledgement => true;
    }

    public static bool Handles(uint function) => function is 240 or 241 or 242;

    // The caller owns argument evaluation/tail consumption and result placement.
    // This host boundary must complete synchronously: the original MessageBoxA
    // blocks inside the wrapper, then dispatch continues within that same pump.
    // A host may not silently omit the warning. Result 0 does not depend on the
    // Windows response code, including a dialog-creation failure return of 0.
    public static Wa2Var Execute(uint function, IReadOnlyList<Wa2Var> arguments,
        Func<Warning,int> showModalWarning)
    {
        string name=function switch {
            240=>"EyeCatch",241=>"InfoAdditionalContent",242=>"Trophy",
            _=>throw new NotSupportedException("Not an observed Special diagnostic command")
        };
        if(showModalWarning is null)
            throw new InvalidOperationException("Original Special command requires a modal warning host");
        if(arguments.Count!=1||arguments[0].CmdType!=CmdType.VAR||arguments[0].ValType!=ValueType.INT)
            throw new NotSupportedException("Special diagnostic boundary requires one resolved integer argument");
        showModalWarning(new Warning(function,name,arguments[0].IntValue));
        return Wa2Var.CreateEmpty();
    }

    private static Wa2Var Copy(Wa2Var value) => new(){CmdType=value.CmdType,ValType=value.ValType,
        Value0=value.Value0,FloatValue=value.FloatValue,IntValue=value.IntValue};
    private static bool Equal(Wa2Var a,Wa2Var b) => a.CmdType==b.CmdType&&a.ValType==b.ValType&&
        a.Value0==b.Value0&&a.IntValue==b.IntValue&&
        BitConverter.SingleToUInt32Bits(a.FloatValue)==BitConverter.SingleToUInt32Bits(b.FloatValue);

    // Narrow candidate adapter for the measured immediate-int/empty-stack
    // domain. Generic dispatch should call Execute with its own owned frame.
    public static bool Invoke(Wa2Script owner,uint function,Func<Warning,int> showModalWarning)
    {
        if(!Handles(function))throw new NotSupportedException("Unknown Special diagnostic binding");
        if(showModalWarning is null)throw new InvalidOperationException("Missing modal warning host");
        var argument=owner.Args.Count==0?Wa2Var.CreateEmpty():Copy(owner.Args[^1]);
        if(argument.CmdType!=CmdType.VAR||argument.ValType!=ValueType.INT)
            throw new NotSupportedException("Unmeasured Special argument coercion in narrow adapter");
        if(owner.Args.Count>0)owner.Args.RemoveAt(owner.Args.Count-1);
        var retained=owner.Args.ConvertAll(Copy);
        var result=Execute(function,new[]{argument},showModalWarning);
        if(owner.Args.Count!=retained.Count)
            throw new InvalidDataException("Warning host changed retained operands");
        for(int i=0;i<retained.Count;i++)if(!Equal(owner.Args[i],retained[i]))
            throw new InvalidDataException("Warning host changed a retained operand");
        owner.Args.Add(result);
        return true;
    }
}
