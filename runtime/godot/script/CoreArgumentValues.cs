// Independently authored from bounded original pre-handler observations.
// Integration and serialization of TextValue remain the caller's responsibility.
using System;
using System.Collections.Generic;
using System.IO;

public static class CoreArgumentValues
{
    public static Wa2Var Materialize(Wa2Script owner, Wa2Var operand, int declaredType, string defaultString = null)
    {
        if (owner == null) throw new ArgumentNullException(nameof(owner));
        Wa2Var value = Resolve(owner, operand ?? Wa2Var.CreateEmpty());
        int type = (int)value.ValType;
        switch (declaredType)
        {
            case 3:
            case 7:
                if (type == 5) throw new InvalidDataException("String supplied to a numeric argument");
                if (type == 4)
                {
                    value.IntValue = IntegerFromFloat(value.FloatValue);
                    value.ValType = (ValueType)3;
                }
                break;
            case 4:
                if (type == 5) throw new InvalidDataException("String supplied to a floating argument");
                if (type == 3)
                {
                    value.FloatValue = value.IntValue;
                    value.ValType = (ValueType)4;
                }
                break;
            case 5:
                if (type != 5) throw new InvalidDataException("Numeric value supplied to a string argument");
                if (value.IntValue == -1)
                    value.TextValue = defaultString ?? throw new InvalidDataException("String default marker has no declared default");
                break;
            case 6:
                break; // Resolution occurs, but the evaluated type is preserved.
            default:
                throw new InvalidDataException("Unmeasured declared argument type " + declaredType);
        }
        return value;
    }

    public static int IntegerFromFloat(float value)
    {
        if (!float.IsFinite(value)) return 0;
        // Original conversion retains the low32 bits of a truncated signed64
        // value. Its indefinite signed64 result outside that range has low32=0.
        double wide = value;
        if (wide >= 9223372036854775808.0 || wide < -9223372036854775808.0) return 0;
        return unchecked((int)(long)wide);
    }

    public static int IntegerBuiltin(Wa2Var value)
    {
        return (int)value.ValType switch
        {
            3 => value.IntValue,
            4 => IntegerFromFloat(value.FloatValue),
            5 => 0,
            _ => throw new InvalidDataException("Unmeasured integer builtin input")
        };
    }

    public static float FloatBuiltin(Wa2Var value)
    {
        return (int)value.ValType switch
        {
            3 => value.IntValue,
            4 => value.FloatValue,
            5 => 0.0f,
            _ => throw new InvalidDataException("Unmeasured float builtin input")
        };
    }

    public static float SinDegrees(float degrees)
    {
        if (!float.IsFinite(degrees)) throw new InvalidDataException("Unmeasured nonfinite sine input");
        float radians = (float)((double)degrees * 0.01745329238474369);
        return (float)Math.Sin(radians);
    }

    public static Wa2Var[] Consume(Wa2Script owner, List<Wa2Var> operands,
                                  IReadOnlyList<int> declaredTypes, IReadOnlyList<string> defaults = null)
    {
        if (operands == null || declaredTypes == null) throw new ArgumentNullException();
        if (defaults != null && defaults.Count != declaredTypes.Count)
            throw new InvalidDataException("Argument default count mismatch");
        var arguments = new Wa2Var[declaredTypes.Count];
        for (int i = arguments.Length - 1; i >= 0; --i)
        {
            var operand = Wa2Var.CreateEmpty();
            if (operands.Count > 0)
            {
                operand = operands[^1];
                operands.RemoveAt(operands.Count - 1);
            }
            arguments[i] = Materialize(owner, operand, declaredTypes[i], defaults?[i]);
        }
        return arguments;
    }

    private static Wa2Var Resolve(Wa2Script owner, Wa2Var operand)
    {
        if (operand.CmdType == CmdType.VAR)
        {
            int type = (int)operand.ValType;
            if (type != 3 && type != 4 && type != 5)
                throw new InvalidDataException("Unmeasured immediate argument type " + type);
            return new Wa2Var { CmdType = CmdType.VAR, ValType = operand.ValType,
                Value0 = operand.Value0, IntValue = operand.IntValue,
                FloatValue = operand.FloatValue, TextValue = operand.TextValue, EncodedText = operand.EncodedText };
        }
        object resolved = operand.Get(owner);
        if (resolved is int integer)
            return new Wa2Var { CmdType = CmdType.VAR, ValType = (ValueType)3, IntValue = integer };
        if (resolved is float floating)
            return new Wa2Var { CmdType = CmdType.VAR, ValType = (ValueType)4, FloatValue = floating };
        if (resolved is string text)
            return new Wa2Var { CmdType = CmdType.VAR, ValType = (ValueType)5, TextValue = text, EncodedText = operand.GetTextSource(owner) };
        throw new InvalidDataException("Unmeasured resolved argument value");
    }
}
