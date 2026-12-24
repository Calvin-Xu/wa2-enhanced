// SPDX-License-Identifier: MIT
// Independently authored from bounded behavioral evidence, not decompiled code.
using System;

/// <summary>Original EE base menu rules with bundled IC present.
/// See docs/NATIVE_TITLE_POLICY.md. These flags are not fabricated on entry.
/// </summary>
public readonly record struct NativeTitlePolicy(
    bool ChapterSelection, bool Coda, bool CgAndReplay, bool VoiceMessages)
{
    public static NativeTitlePolicy Read(Func<int, int> flag)
    {
        bool selection = flag(0) != 0;
        int routes = 1;
        foreach (int index in new[] { 20, 21, 22, 23, 24, 25, 30, 31, 32, 33 })
            routes &= flag(index);
        return new(selection, selection && flag(5) != 0,
            selection && flag(3) != 0, selection && routes != 0);
    }
}
