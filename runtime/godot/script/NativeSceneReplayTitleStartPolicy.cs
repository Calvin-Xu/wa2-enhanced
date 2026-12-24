// SPDX-License-Identifier: MIT
// Independently authored from retained Base426690/42642e and RGB setter/consumer.
// Pure transition policy; no engine, clocks, input, audio, drawing or profile writes.
using System;

/// <summary>
/// Own Title state8's bounded counter/color/request arithmetic. The host owns
/// source callback ordering, menu/title cleanup, ordinary9999 start and actual
/// native/Wine verification. This is not a whole Title program replacement.
/// </summary>
public static class NativeSceneReplayTitleStartPolicy
{
    public const int FadeCallbacks = 45;
    public const int RgbDivideCallbacks = 30;
    public const int NeutralSourceRgb = 128;
    public const int InitialRawMusicStop = 29;
    public const int FinalRawMusicStop = 0;

    public readonly record struct FadeFrame(
        int Counter, int SignedRgbArgument, byte StoredRgb,
        float RelativeRgbBrightness, int? RawMusicStop,
        int? SourceAuxiliaryArgument, bool CleanupOnFollowingCallback);

    /// <summary>
    /// Source-active requests must come through the authenticated24-row browser.
    /// This defensively preserves only its exact literal9999/fixed raw30 domain.
    /// It does not establish current SYS or provenance of an authored request.
    /// </summary>
    public static bool ValidRequest(NativeSceneReplayPolicy.EntryRequest request) =>
        request.Start && request.ReplayMode is >= 1 and <= 24 &&
        request.Script == NativeSceneReplayPolicy.DispatcherScript &&
        request.RawStopMusicDuration == NativeSceneReplayPolicy.SourceStopMusicRawDuration;

    /// <summary>
    /// Input is the previous state8 counter0..44, after the separate source menu
    /// cleanup callback. Source increments first, then divides signed128*c by30.
    /// Its 0x88888889 high-word sequence gives integer truncation in this domain.
    /// RGB setter clamps negatives to0; its mode0 consumer scales by stored/128.
    /// Native floating RGB modulation preserves the relative factor, not every
    /// integer per-vertex rounding or renderer/sampler/pixel detail.
    /// </summary>
    public static FadeFrame Advance(int previousCounter)
    {
        if (previousCounter is < 0 or >= FadeCallbacks)
            throw new ArgumentOutOfRangeException(nameof(previousCounter));
        int counter = previousCounter + 1;
        int signedRgb = NeutralSourceRgb - counter * NeutralSourceRgb / RgbDivideCallbacks;
        byte stored = (byte)Math.Clamp(signedRgb, 0, 255);
        return new(counter, signedRgb, stored, stored / (float)NeutralSourceRgb,
            counter == 1 ? InitialRawMusicStop :
                counter == FadeCallbacks ? FinalRawMusicStop : null,
            counter == 1 ? 0 : null,
            counter == FadeCallbacks);
    }

    /// <summary>
    /// Source state5's ordinary replay branch is EXACT kind3 AND load latch0.
    /// Original406db0(1) has scene/resource/state cleanup and a mode2 branch;
    /// do not rename it as an audio toggle or silently relax its integration.
    /// The native host may use its existing StartScript+OpenGame reset path,
    /// while retaining original auxiliary-state equivalence as a separate gate.
    /// </summary>
    public static bool CanStartAfterCleanup(
        NativeSceneReplayPolicy.EntryRequest request, int sourceStartKind,
        int sourceLoadReturnLatch, int completedFadeCounter) =>
        ValidRequest(request) && sourceStartKind == NativeSceneReplayPolicy.SourceTitleGameKind &&
        sourceLoadReturnLatch == 0 && completedFadeCounter == FadeCallbacks;

    public const int SourceCleanupAuxiliaryArgument = 1;
}
