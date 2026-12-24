// SPDX-License-Identifier: MIT
// Independently authored from retained Special460250,40F620,406AA0,429770.
// PRIVATE PURE SOURCE CANDIDATE: no native PCM acquisition or UI integration.
using System;

public static class NativeVoiceDramaMeterPolicy
{
    public const string ResourceName = "sys_00301.tga";
    public const int X = 24, Y = 688, Height = 8, InitialWidth = 4;
    public const int MaximumWindowBytes = 0x400;
    // Source copies up to1024 lock bytes, including any wrapped second span.
    // Its fixed interpretation is interleaved signed16 LE, fourbytes/frame.
    // Format/cursor/native decoding equivalence is NOT admitted by this method.
    public static void MeanAbsoluteStereo(ReadOnlySpan<byte> window, out uint left, out uint right)
    {
        if (window.Length > MaximumWindowBytes) throw new ArgumentOutOfRangeException(nameof(window));
        int frames = window.Length / 4; left = right = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            int offset = frame * 4;
            int l = (short)(window[offset] | (window[offset+1] << 8));
            int r = (short)(window[offset+2] | (window[offset+3] << 8));
            left += (uint)(l < 0 ? -l : l);
            right += (uint)(r < 0 ? -r : r);
        }
        if (frames != 0) { left /= (uint)frames; right /= (uint)frames; }
    }
    // Literal x86 low32-bit IMUL and logical-shift ordering in40F717..740.
    // This does not assert current raw globals or map native dB knobs to them.
    public static uint ApplyRawMixer(uint meanAbsolute, uint envelope, uint master, uint bgm)
    {
        uint value = unchecked(meanAbsolute * envelope) >> 8;
        value = unchecked(value * master);
        value = unchecked(value * bgm);
        return value >> 16;
    }
    // Current-ID branch uses signed add/division/truncation, then×4. No
    // invented width clamp; resource/sampler and real value bounds stay open.
    public static int CurrentIdWidth(int left, int right) =>
        unchecked((unchecked(left+right) / 200) * 4);
    // Separate5E42F4 fallback caller uses unsigned wrapped addition/division.
    public static uint FallbackWidth(uint left, uint right) =>
        unchecked((unchecked(left+right) / 200u) * 4u);
    public static bool CurrentIdBranch(int currentId) => currentId != -1;
}
