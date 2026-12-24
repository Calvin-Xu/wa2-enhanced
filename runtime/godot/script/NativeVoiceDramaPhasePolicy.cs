// SPDX-License-Identifier: MIT
// Independently authored from retained Special429770 state2/state3 and Root
// projected static values. PRIVATE SOURCE CANDIDATE; no runtime qualification.
using System;

public static class NativeVoiceDramaPhasePolicy
{
    // Original40a9d0(-1) has a static/default fifteen-update path. Supplying
    // this default at native60Hz is a separate native scheduling policy.
    public const int DefaultUpdates = 15;
    private const double ScaleSlope = 0.10000000149011612;

    public readonly struct Sample
    {
        public readonly float Remainder, HeaderY, FooterY, ExitY, Scale;
        public readonly int Alpha, OverlayAlpha, UnderlayAlpha;
        public readonly bool Endpoint;
        internal Sample(float remainder, bool endpoint)
        {
            Remainder = remainder; Endpoint = endpoint;
            // The x87 caller keeps the initial zero for HeaderX. It does not
            // duplicate the negative Y into X. All positions below are F32.
            HeaderY = (float)(-32.0 * remainder);
            FooterY = (float)(664.0 + 32.0 * remainder);
            ExitY = (float)(688.0 + 32.0 * remainder);
            Scale = (float)(1.0 + ScaleSlope * remainder);
            double visible = 1.0 - remainder;
            Alpha = ByteAlpha(256.0 * visible);
            OverlayAlpha = ByteAlpha(128.0 * visible);
            UnderlayAlpha = ByteAlpha(256.0 * remainder);
        }
    }
    private static int ByteAlpha(double value) => Math.Clamp((int)value,0,255);
    // Counter increments BEFORE the source output. A supplied count zero is
    // the native initialization endpoint, not an observed original callback.
    // Duration0 follows the source direct terminal branch, without division.
    public static Sample Opening(int counter, int duration = DefaultUpdates)
    {
        if (counter < 0 || duration < 0) throw new ArgumentOutOfRangeException();
        bool endpoint = counter >= duration;
        float remainder = endpoint ? 0f : (float)((double)(duration-counter)/duration);
        return new Sample(remainder,endpoint);
    }
    public static Sample Closing(int counter, int duration = DefaultUpdates)
    {
        if (counter < 0 || duration < 0) throw new ArgumentOutOfRangeException();
        bool endpoint = counter >= duration;
        float remainder = endpoint ? 1f : (float)((double)counter/duration);
        return new Sample(remainder,endpoint);
    }
    // Source grouped scales pivot about the whole1280x720 canvas. They apply
    // only to listed layers, never a whole player/Title root transform.
    public static float ScaledX(float x, Sample sample) =>
        (float)(640.0 + ((double)x-640.0) * sample.Scale);
    public static float ScaledY(float y, Sample sample) =>
        (float)(360.0 + ((double)y-360.0) * sample.Scale);
}
