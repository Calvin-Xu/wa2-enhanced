// SPDX-License-Identifier: MIT
// Independently authored from retained Base42a6d0/40ecf0 and direct data.
// SOURCE CANDIDATE ONLY: no I/O, engine, renderer, audio or profile mutation.
using System;
using System.Globalization;

public static class NativeCompletionMessagePolicy
{
    //42ab99/42b070 explicitly limit selector loops to FIVE. The longer
    // stack initializer in42a6d0 must not be exposed as extra selections.
    private static readonly int[] VoiceIds = { 4, 2, 1, 3, 5 };
    public const int SelectionCount = 5;
    public const int NormalRawShade = 64;
    public const int HoverRawShade = 128;
    public const int RawVoiceVolume = 255;
    public const int RawBgmRetirement = 120;

    public readonly record struct HitRect(int X, int Y, int Width, int Height);
    public static HitRect CardRect(int selection)
    {
        Validate(selection);
        return new(selection * 256, 29, 256, 646);
    }
    public static HitRect ExitRect => new(1164, 688, 56, 24);
    public static HitRect BackRect => new(1056, 624, 160, 40);

    public static int VoiceId(int selection)
    {
        Validate(selection);
        return VoiceIds[selection];
    }
    public static int NativeVoiceMessageIndex(int selection) => VoiceId(selection) - 1;
    public static string PortraitResource(int selection) =>
        "sys_072" + NativeVoiceMessageIndex(selection).ToString("D2",
            CultureInfo.InvariantCulture) + ".tga";

    public enum PortraitAction { Stay, ReturnToSelector, LeaveMode }
    public readonly record struct PortraitDecision(
        PortraitAction Action, bool RequestCancelCue, bool RequestChannelZeroStop);

    public static PortraitDecision DecidePortrait(bool exitActivated,
        bool rightActivated, bool backActivated, bool channelZeroHandleAbsent,
        int rawVoiceSetting4be028)
    {
        //42b36a Exit32 leaves the whole mode. It is not a Back-first action.
        if (exitActivated)
            return new(PortraitAction.LeaveMode, false, true);
        //42b3dd..42b464: right, natural channel retirement or Back33 returns
        // to selector.40ecf0(0,0,1) is exactly channel0handle==-1.
        if (!rightActivated && !channelZeroHandleAbsent && !backActivated)
            return new(PortraitAction.Stay, false, false);

        // Before stop,40ecf0(0,0,0)==0 exactly when raw voice-setting==1
        // and channel0 handle is present. Natural completion has no cue.
        bool cue = rawVoiceSetting4be028 == 1 && !channelZeroHandleAbsent;
        return new(PortraitAction.ReturnToSelector, cue, true);
    }

    public static int PortraitAlphaAfterCallback(int callbackCount)
    {
        if (callbackCount < 0)
            throw new ArgumentOutOfRangeException(nameof(callbackCount));
        // State5 increments before counter<<4;449d80 consumer clamps alpha.
        // No seconds, original callback cadence or unrelated mode timing claim.
        return callbackCount >= 16 ? 255 : callbackCount * 16;
    }

    public static string VoiceResourceBaseName(int selection) =>
        "9500_000" + NativeVoiceMessageIndex(selection).ToString(
            CultureInfo.InvariantCulture) + "_" + VoiceId(selection).ToString(
            "D2", CultureInfo.InvariantCulture);

    //43b290 stores these two packed ARGB words for EACH corner. These are
    //source memory descriptors, not a claim about final shader arithmetic.
    public readonly record struct CornerWords(uint AtLayerOffset1b,
        uint AtLayerOffset0b);
    public static CornerWords CardCorner(bool hovered, byte existingAlpha,
        bool resourceSlotIsNonNegative)
    {
        int raw = hovered ? HoverRawShade : NormalRawShade;
        //For the two exact caller shades: bound slot64=>128,128=>255;
        //negative resource slot bypasses that conversion. Additive RGB is0.
        int rgb = resourceSlotIsNonNegative ? (hovered ? 255 : 128) : raw;
        uint packed = ((uint)existingAlpha << 24) | ((uint)rgb << 16) |
            ((uint)rgb << 8) | (uint)rgb;
        return new CornerWords(packed, 0xff000000u);
    }

    private static void Validate(int selection)
    {
        if ((uint)selection >= SelectionCount)
            throw new ArgumentOutOfRangeException(nameof(selection));
    }
}
