// SPDX-License-Identifier: MIT
// Independently measured Japanese font-index format; glyph pixels remain user data.
// See research/fidelity/glyph-index-ranges-v1.json and docs/FIDELITY_GLYPH_MAP.md.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

public static class JapaneseGlyphMap
{
    public const int FallbackIndex = 7655;

    // First/last CP932 lookup unit and first atlas cell. Single-byte kana are
    // sign-extended by the original submission path. Gaps are intentional.
    private static readonly (int First, int Last, int Index)[] Ranges =
    {
        (0x0020, 0x007d, 0), (0x8140, 0x81ac, 139),
        (0x81b8, 0x81bf, 248), (0x81c8, 0x81ce, 256),
        (0x81da, 0x81fc, 263), (0x824f, 0x8258, 298),
        (0x8260, 0x8279, 308), (0x8281, 0x829a, 334),
        (0x829f, 0x82f1, 360), (0x8340, 0x8396, 443),
        (0x839f, 0x83b6, 530), (0x83bf, 0x83d6, 554),
        (0x8440, 0x8460, 578), (0x8470, 0x8491, 611),
        (0x849f, 0x84be, 645), (0x8740, 0x875d, 677),
        (0x875f, 0x8775, 707), (0x877e, 0x878f, 730),
        (0x889f, 0x88fc, 748), (0x8940, 0x89fc, 842),
        (0x8a40, 0x8afc, 1031), (0x8b40, 0x8bfc, 1220),
        (0x8c40, 0x8cfc, 1409), (0x8d40, 0x8dfc, 1598),
        (0x8e40, 0x8efc, 1787), (0x8f40, 0x8ffc, 1976),
        (0x9040, 0x90fc, 2165), (0x9140, 0x91fc, 2354),
        (0x9240, 0x92fc, 2543), (0x9340, 0x93fc, 2732),
        (0x9440, 0x94fc, 2921), (0x9540, 0x95fc, 3110),
        (0x9640, 0x96fc, 3299), (0x9740, 0x97fc, 3488),
        (0x9840, 0x9872, 3677), (0x989f, 0x98fc, 3728),
        (0x9940, 0x99fc, 3822), (0x9a40, 0x9afc, 4011),
        (0x9b40, 0x9bfc, 4200), (0x9c40, 0x9cfc, 4389),
        (0x9d40, 0x9dfc, 4578), (0x9e40, 0x9efc, 4767),
        (0x9f40, 0x9ffc, 4956), (0xe040, 0xe0fc, 5145),
        (0xe140, 0xe1fc, 5334), (0xe240, 0xe2fc, 5523),
        (0xe340, 0xe3fc, 5712), (0xe440, 0xe4fc, 5901),
        (0xe540, 0xe5fc, 6090), (0xe640, 0xe6fc, 6279),
        (0xe740, 0xe7fc, 6468), (0xe840, 0xe8fc, 6657),
        (0xe940, 0xe9fc, 6846), (0xea40, 0xeaa4, 7035),
        (0xf040, 0xf0c0, 7136), (0xfa40, 0xfafc, 7265),
        (0xfb40, 0xfbfc, 7454), (0xfc40, 0xfc4b, 7643),
        (0xffb1, 0xffdd, 94),
    };

    public static int Lookup(int unit)
    {
        if (unit < 0 || unit > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(unit));
        foreach (var range in Ranges)
            if (unit >= range.First && unit <= range.Last)
                return range.Index + unit - range.First;
        return FallbackIndex;
    }

    public static void Apply(IDictionary<char, int> fontMap)
    {
        var codec = Encoding.GetEncoding(932, EncoderFallback.ExceptionFallback,
            DecoderFallback.ExceptionFallback);
        foreach (var range in Ranges)
        {
            for (int unit = range.First; unit <= range.Last; unit++)
            {
                byte[] raw = unit <= 255 || (unit >= 0xffb1 && unit <= 0xffdd)
                    ? new[] { (byte)unit } : new[] { (byte)(unit >> 8), (byte)unit };
                try
                {
                    string glyph = codec.GetString(raw);
                    // Unicode aliases cannot identify an original byte spelling.
                    // Populate only canonical mappings; do not rewrite dialogue
                    // text or pretend the remaining alias domain is resolved.
                    if (glyph.Length == 1 && codec.GetBytes(glyph).SequenceEqual(raw))
                        fontMap[glyph[0]] = range.Index + unit - range.First;
                }
                catch (DecoderFallbackException) { }
                catch (EncoderFallbackException) { }
            }
        }
    }
}
