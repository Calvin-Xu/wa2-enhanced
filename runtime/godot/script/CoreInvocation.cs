// SPDX-License-Identifier: MIT
// Per-owner command state. No live references to a different script's locals.
using System;
using System.Collections.Generic;
using System.IO;

public sealed class CoreInvocation
{
    public uint Function;
    public Wa2Var[] Arguments = Array.Empty<Wa2Var>();
    public Wa2Var Result;
    public string Wait = "";
    public bool InHandler;
    public int Polls;

    public static Wa2Var Copy(Wa2Var value) => new()
    {
        CmdType = value.CmdType, ValType = value.ValType, Value0 = value.Value0,
        IntValue = value.IntValue, FloatValue = value.FloatValue, TextValue = value.TextValue, EncodedText = value.EncodedText
    };

    public void SetResult(Wa2Var value)
    {
        if (Result != null) throw new InvalidOperationException("Command produced more than one result");
        if (value.CmdType != CmdType.VAR || ((int)value.ValType != 3 && (int)value.ValType != 4))
            throw new InvalidDataException("Command result outside observed return types");
        Result = Copy(value);
    }

    public List<Wa2Var> HandlerArguments()
    {
        // Transitional scene adapters may clear or remove their supplied list.
        // Neither operation can consume the interpreter's retained prefix or
        // mutate the persisted, already-materialized invocation arguments.
        var result = new List<Wa2Var>(Arguments.Length);
        foreach (var value in Arguments) result.Add(Copy(value));
        return result;
    }
}
