// SPDX-License-Identifier: MIT
// Independently modeled from the original embedded CRT print matrix.
using System;
using System.Globalization;
using System.IO;
using System.Numerics;

public static class CorePrintValue
{
    public static string Format(Wa2Var value)
    {
        if(value.CmdType!=CmdType.VAR)throw new InvalidDataException("print requires a materialized value");
        string text=(int)value.ValType switch {
            3=>value.IntValue.ToString(CultureInfo.InvariantCulture),
            4=>Float(value.FloatValue),
            5=>value.TextValue??throw new InvalidDataException("Unowned print text"),
            _=>throw new InvalidDataException("Unsupported materialized print type")
        };
        return "print["+text+"]";
    }
    public static string Float(float value)
    {
        uint bits=BitConverter.SingleToUInt32Bits(value);
        bool negative=(bits&0x80000000)!=0;uint magnitude=bits&0x7fffffff;
        string sign=negative?"-":"";
        if(magnitude==0x7f800000)return sign+"1.#INF00";
        if(magnitude>0x7f800000)
        {
            if(bits==0xffc00000)return "-1.#IND00";
            return sign+((magnitude&0x400000)!=0?"1.#QNAN0":"1.#SNAN0");
        }
        // The legacy formatter retains at most 17 significant decimal digits,
        // pads its fixed fractional precision to six, and rounds half away
        // from zero. Modern .NET Single F6 differs on all three boundaries.
        string number=Math.Abs((double)value).ToString("G17",CultureInfo.InvariantCulture);
        string[] parts=number.Split('E','e');int exponent=parts.Length==2?int.Parse(parts[1],CultureInfo.InvariantCulture):0;
        int dot=parts[0].IndexOf('.');int fraction=dot<0?0:parts[0].Length-dot-1;
        BigInteger coefficient=BigInteger.Parse(parts[0].Replace(".",""),CultureInfo.InvariantCulture);
        int scale=exponent-fraction+6;
        if(scale>=0)coefficient*=BigInteger.Pow(10,scale);
        else
        {
            BigInteger divisor=BigInteger.Pow(10,-scale);
            coefficient=BigInteger.DivRem(coefficient,divisor,out var remainder);
            if(remainder*2>=divisor)coefficient++;
        }
        string digits=coefficient.ToString(CultureInfo.InvariantCulture).PadLeft(7,'0');
        return sign+digits[..^6]+"."+digits[^6..];
    }
}
