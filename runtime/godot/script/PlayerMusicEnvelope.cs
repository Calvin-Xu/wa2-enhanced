// SPDX-License-Identifier: MIT
// Independently authored from measured music-record arithmetic. No original code.
// Production normal-gameplay policy; broader query/skip clock parity is deferred.
using System;

public sealed class PlayerMusicEnvelope
{
    public enum Stage { Idle, Settled, Starting, Stopping, Changing }
    public Stage State { get; private set; }
    public bool Active => State != Stage.Idle;
    public int Current { get; private set; }
    public int Target { get; private set; }
    public int Initial { get; private set; }
    public int Duration { get; private set; }
    public int Elapsed { get; private set; }

    public static int ClampVolume(int volume) => Math.Clamp(volume, 0, 255);
    public static int PreparationDuration(int rawDuration) => rawDuration == -2 ? 0 : rawDuration;
    public static int RetirementDuration(int rawDuration) => rawDuration == -2 ? 15 : rawDuration;

    public void Start(int volume, int preparedDuration)
    {
        Target = ClampVolume(volume);
        Current = Initial = preparedDuration > 0 ? 0 : Target;
        Duration = Math.Max(1, preparedDuration);
        Elapsed = 0;
        State = Stage.Starting;
    }

    public void Retarget(int volume, int rawDuration)
    {
        if (!Active) return;
        Target = ClampVolume(volume);
        Initial = Current;
        Duration = Math.Max(1, rawDuration);
        Elapsed = 0;
        State = Stage.Changing;
    }

    public void Stop(int rawDuration)
    {
        if (!Active) return;
        Target = 0;
        Initial = Current;
        Duration = Math.Max(1, rawDuration);
        Elapsed = 0;
        State = Stage.Stopping;
    }

    // Exactly one admitted normal gameplay update. Interpolate at the OLD
    // counter with integer truncation, then increment; complete on the next visit.
    // True asks the owning player to stop and release its current stream.
    public bool Step()
    {
        if (!Active || State == Stage.Settled) return false;
        if (Elapsed < Duration)
        {
            long weighted = (long)Initial * (Duration - Elapsed) + (long)Target * Elapsed;
            Current = (int)(weighted / Duration);
            Elapsed++;
            return false;
        }
        if (State == Stage.Stopping)
        {
            State = Stage.Idle;
            return true;
        }
        Current = Target;
        State = Stage.Settled;
        return false;
    }

    public void Reset()
    {
        State = Stage.Idle;
        Current = Target = Initial = Duration = Elapsed = 0;
    }
}
