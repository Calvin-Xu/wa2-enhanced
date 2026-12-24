// SPDX-License-Identifier: MIT
// Independently authored logical screen-color policy from original experiments.
// Inputs are game update ticks, not render frames or wall-clock tween progress.
using System;

public sealed class SceneScreenFade
{
    public bool Active { get; private set; }
    public int Duration { get; private set; }
    public int ReturnDuration { get; private set; }
    public int Elapsed { get; private set; }
    public bool ReturnToNeutral { get; private set; }
    readonly int[] start = {128,128,128};
    readonly int[] target = new int[3];
    readonly int[] current = {128,128,128};
    public int[] Current => (int[])current.Clone();
    public int[] Endpoint => (int[])start.Clone();

    public void Reset(int r=128,int g=128,int b=128)
    {
        Active=false;Duration=ReturnDuration=Elapsed=0;ReturnToNeutral=false;
        Array.Clear(target);
        int[] rgb={r,g,b};Array.Copy(rgb,start,3);Array.Copy(rgb,current,3);
    }
    // The original neutral initializer changes colors only. It does not cancel
    // an active phase, clear its counter, or replace its target.
    public void InitializeNeutral()
    { Array.Fill(start,128);Array.Fill(current,128); }

    public void Begin(bool flash,int lead,int tail,int r,int g,int b)
    {
        Active=true;Duration=lead;ReturnDuration=flash?tail:0;Elapsed=0;
        ReturnToNeutral=flash;target[0]=r;target[1]=g;target[2]=b;
        // Replacement restarts from the persisted phase endpoint, which can
        // differ from the last interpolated color.
        Array.Copy(start,current,3);
    }

    public static int EffectiveDuration(int raw,int rate,bool skip)
    {
        if(skip)return 0;
        int frames=raw==-1?15:raw==-2?30:raw;
        return unchecked(frames*rate)/60;
    }

    public void Step(int rate=60,bool skip=false)
    {
        if(!Active)return;
        int length=EffectiveDuration(Duration,rate,skip);
        if(Elapsed>=length)
        {
            Elapsed=0;Array.Copy(target,current,3);Array.Copy(target,start,3);
            if(ReturnToNeutral)
            { ReturnToNeutral=false;Duration=ReturnDuration;Array.Fill(target,128); }
            else Active=false;
            return;
        }
        Elapsed++;
        for(int i=0;i<3;i++)
            current[i]=unchecked(start[i]*(length-Elapsed))/length+
                unchecked(target[i]*Elapsed)/length;
    }

    public object Observe()=>new {active=Active?1:0,duration=Duration,
        return_duration=ReturnDuration,elapsed=Elapsed,return_to_neutral=ReturnToNeutral?1:0,
        start_r=start[0],start_g=start[1],start_b=start[2],
        target_r=target[0],target_g=target[1],target_b=target[2],
        current_r=current[0],current_g=current[1],current_b=current[2]};
}
