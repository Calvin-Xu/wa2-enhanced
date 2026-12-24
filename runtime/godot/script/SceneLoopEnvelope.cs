// SPDX-License-Identifier: MIT
// Authored from bounded original-executable experiments, not decompiled code.
// See native-audio-fade-fade-matrix-03.json and SCENE_AUDIO_POLICY.md.
using System;

public sealed class SceneLoopEnvelope
{
    public int Target { get; }
    public int Duration { get; }
    public int Elapsed { get; private set; }
    public int Gain { get; private set; }

    public SceneLoopEnvelope(int target, int rawDuration=-2, int rate=60, float scale=1)
    {
        if(target<0||target>256||rawDuration < -2||rate<1||rate>240||!float.IsFinite(scale)||scale<=0)
            throw new ArgumentOutOfRangeException("Unmeasured saved-loop envelope input");
        double length=(rawDuration == -2 ? 30 : rawDuration == -1 ? 15 : rawDuration)*(double)scale*rate/60;
        if(length>int.MaxValue)throw new ArgumentOutOfRangeException(nameof(rawDuration));
        Target=target;Duration=(int)length;
    }
    public int Step()
    {
        // The original applies the old counter, then advances it. Thus the
        // first update remains silent and update Duration+1 reaches Target.
        Gain=Duration<=0||Elapsed>=Duration ? Target : (int)((long)Target*Elapsed/Duration);
        if(Elapsed<Duration)Elapsed++;
        return Gain;
    }
    public static int VolumeDb100(int gain, int master, int se)
    {
        if(gain<0||gain>256||master<0||master>256||se<0||se>256)
            throw new ArgumentOutOfRangeException("Audio gain outside measured integer range");
        int effective=Math.Clamp((int)((long)gain*master*se/65536),0,255);
        if(effective==0)return -10000;
        float ratio=(float)((effective*10.0/255)/10);
        float log=(float)Math.Log10(ratio);
        return (int)((double)log*20*100);
    }
}
