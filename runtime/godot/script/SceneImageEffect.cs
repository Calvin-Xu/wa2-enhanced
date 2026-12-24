// SPDX-License-Identifier: MIT
// Independently authored from original image API/update observations.
// Bounded domain: effects 1/12/17, positive durations, rate 60, active mode 1.
// The final draw uses two diffuse alpha arguments; presentation squares alpha.
using System;

public sealed class SceneImageEffect
{
    private int outgoingBaseAlpha=255;
    public int Effect { get; private set; }
    public int Duration { get; private set; }
    public int Elapsed { get; private set; }
    public bool Active { get; private set; }
    public bool PendingReset { get; private set; }
    public bool OldVisible { get; private set; }
    public int OldAlpha { get; private set; }
    public int IncomingAlpha { get; private set; } = 255;
    public int OldY { get; private set; }
    public int IncomingY { get; private set; }
    public float OldScale { get; private set; } = 1;
    public bool OldLinear { get; private set; }

    public static bool Supports(int effect) => effect is 1 or 12 or 17;

    public void Begin(int effect,int duration,int inheritedOutgoingAlpha=255)
    {
        if(!Supports(effect)||duration<=0||inheritedOutgoingAlpha<0||inheritedOutgoingAlpha>255)
            throw new NotSupportedException("Unmeasured image effect or duration");
        Effect=effect;Duration=duration;Elapsed=0;Active=true;PendingReset=false;
        outgoingBaseAlpha=inheritedOutgoingAlpha;
        OldVisible=true;OldAlpha=outgoingBaseAlpha;IncomingAlpha=255;OldY=IncomingY=0;
        OldScale=1;OldLinear=false;
    }

    public void Step()
    {
        if(!Active)
        {
            if(PendingReset){PendingReset=false;IncomingY=0;OldScale=1;}
            return;
        }
        if(++Elapsed>=Duration)
        {
            // Original completion clears the old descriptor and restores the
            // incoming alpha. Its last slide position survives until idle update.
            Active=false;PendingReset=true;OldVisible=false;OldAlpha=0;
            OldY=0;OldScale=0;OldLinear=false;IncomingAlpha=255;
            return;
        }
        int q=(int)(255L*Elapsed/Duration);
        IncomingAlpha=q;
        OldAlpha=Effect==17?q:outgoingBaseAlpha;
        if(Effect==12)
        {
            // Preserve observed float stores between extended arithmetic steps.
            float left=(float)(1-(double)Elapsed/Duration);
            float square=(float)((double)left*left);
            float growth=(float)(1-(double)square);
            OldScale=(float)(1+(double)growth);
            OldLinear=true;
        }
        if(Effect==17)
        {
            long left=256-q;
            IncomingY=(int)(720*left*left/65536);
            OldY=IncomingY-720;
        }
    }

    public object Observe() => new { effect=Effect,duration=Duration,elapsed=Elapsed,
        active=Active?1:0,pending_reset=PendingReset,old_visible=OldVisible,
        old_alpha=OldAlpha,incoming_alpha=IncomingAlpha,old_y=OldY,incoming_y=IncomingY,
        old_scale=OldScale,old_linear=OldLinear };
}
