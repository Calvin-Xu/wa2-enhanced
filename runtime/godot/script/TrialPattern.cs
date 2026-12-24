// SPDX-License-Identifier: MIT
// Independently authored from the original setup/update and shader experiments.
// This maps supplied normalized progress; it does not establish frame cadence.
using Godot;
using System;

public static class TrialPattern
{
    public const bool Enabled = true;
    private static readonly float[] Gains={1,2,4,32};
    private static readonly float[] Coefficients={2,1.5f,1.25f,1.125f};
    public static void Append(Tween tween,Wa2Image image,int style,double duration)
    {
        // Godot 4.5's interpolation equation converts its time arguments to
        // real_t (float in this build). Read the double elapsed time instead
        // so a supplied 1/3 frame boundary does not quantize to 84/255.
        // Animator owns the wrapper until completion; avoid capturing a strong
        // reference back to the Tween from its own callable.
        var reference=new WeakReference<Tween>(tween);
        tween.TweenMethod(Callable.From<float>(_ => {
            if(!reference.TryGetTarget(out var current))throw new InvalidOperationException("Pattern tween lifetime");
            Apply(image,style,duration>0 ? current.GetTotalElapsedTime()/duration : 1);
        }),0f,1f,duration);
    }
    public static void Apply(Wa2Image image,int style,double progress)
    {
        if(style<0 || style>=4 || !double.IsFinite(progress))throw new ArgumentOutOfRangeException();
        int q=(int)Math.Floor(Math.Clamp(progress,0,1)*255);
        (image.Material as ShaderMaterial).SetShaderParameter("fead_weight",Gains[style]);
        // Godot's shaders represent original bias as 2*blend-1.
        image.SetBlend(q*Coefficients[style]/512);
    }
}
