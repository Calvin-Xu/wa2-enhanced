// SPDX-License-Identifier: MIT
// UNEXECUTED additive pure candidate. No Godot/runtime wiring or state update.
// Independently authored from Root-attributed own-Special mode3 instructions
// and public native Title/generic-shader presentation source. Original code,
// atlas resources, profiles and private observations are not embedded here.
using System;
using System.Buffers.Binary;

/// <summary>
/// Decode one already-produced original-layout particle record for the narrow
/// own-Special mask0/turbulence0 domain. This does not generate particle state,
/// consume randomness, choose a render target, allocate a quota or draw pixels.
/// Root must independently authenticate the supplied record's provenance.
/// </summary>
public static class SpecialMode3Mask0GeometryCandidateV1
{
    /// <summary>
    /// Integer descriptor corner and full side length, original alpha byte and
    /// depth. Downstream normalized opacity is Alpha/255, never Alpha/256.
    /// The controlled D3D submission uses corner minus0.5; a Godot integer Rect
    /// uses this corner directly. Neither conversion establishes GPU parity.
    /// </summary>
    public readonly record struct Draw(int X, int Y, int Side, byte Alpha, short Depth);

    /// <summary>
    /// Fixed40-byte little-endian record: active/depth/constant256/constant0
    /// words at0/2/4/6; finite binary32 x/y/depth/vx/vy/anchorX/anchorY at12..36.
    /// Phase at8 and the preserved word at10 do not enter this turbulence0
    /// geometry projection. This method never changes any input record byte.
    /// </summary>
    public static Draw Decode(ReadOnlySpan<byte> record)
    {
        if(record.Length!=40)
            throw new ArgumentException("Exactly one40-byte particle record is required.",nameof(record));
        short active=BinaryPrimitives.ReadInt16LittleEndian(record.Slice(0,2));
        short depth=BinaryPrimitives.ReadInt16LittleEndian(record.Slice(2,2));
        short constant256=BinaryPrimitives.ReadInt16LittleEndian(record.Slice(4,2));
        short constant0=BinaryPrimitives.ReadInt16LittleEndian(record.Slice(6,2));
        if(active!=1 || constant256!=256 || constant0!=0)
            throw new ArgumentException("An active fixed-word mode3 record is required.",nameof(record));
        bool large=depth>=0 && depth<=15;
        bool medium=depth>=192 && depth<=239;
        bool small=depth>=248 && depth<=255;
        if(!large && !medium && !small)
            throw new ArgumentException("Depth is outside the attained fixed-mask0 reset classes.",nameof(record));

        float x=ReadFiniteBinary32(record,12);
        float y=ReadFiniteBinary32(record,16);
        float depth32=ReadFiniteBinary32(record,20);
        ReadFiniteBinary32(record,24);
        ReadFiniteBinary32(record,28);
        ReadFiniteBinary32(record,32);
        ReadFiniteBinary32(record,36);
        if(depth32!=depth)
            throw new ArgumentException("Binary32 depth must equal the signed depth word.",nameof(record));

        // Root attributes the original corner conversion to4749f0 calls in
        //40884f..408abe. A checked C# float-to-int conversion truncates toward
        //zero and refuses positions outside signed32; it does not floor them.
        int intX=checked((int)x);
        int intY=checked((int)y);

        // Original rawmask0 side: multiplier*(word4-depth32+1), multiplier2
        //through depth240 and4 above240. In this guarded attained domain all
        //operands/intermediates are small exact integers in binary32, so the
        //integer expression is exact and does not update simulation state.
        int side=checked((small?4:2)*(constant256-depth+1));
        int alpha=large?32:medium?128:checked(8*(256-depth)+32);
        if(side<=0 || alpha<=0 || alpha>255)
            throw new ArgumentException("Positive integer side and alpha byte are required.",nameof(record));
        return new Draw(intX,intY,side,checked((byte)alpha),depth);
    }

    private static float ReadFiniteBinary32(ReadOnlySpan<byte> record,int offset)
    {
        int bits=BinaryPrimitives.ReadInt32LittleEndian(record.Slice(offset,4));
        float value=BitConverter.Int32BitsToSingle(bits);
        if(!float.IsFinite(value))
            throw new ArgumentException("Every original binary32 field must be finite.",nameof(record));
        return value;
    }
}
