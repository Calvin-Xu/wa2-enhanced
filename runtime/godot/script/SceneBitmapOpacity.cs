// SPDX-License-Identifier: MIT
// Preserve low nonzero object alpha without Godot's inherited-modulation cull.
using System;
using Godot;

public static class SceneBitmapOpacity
{
    public static float Read(CanvasItem item) => item.Modulate.A * item.SelfModulate.A;

    public static void Set(CanvasItem item, float alpha)
    {
        Color inherited = item.Modulate;
        inherited.A = 1;
        item.Modulate = inherited;
        Color own = item.SelfModulate;
        own.A = Math.Clamp(alpha, 0, 1);
        item.SelfModulate = own;
    }

    public static void Fade(AnimatorMgr animator, CanvasItem item, float duration, float target)
    {
        Set(item, Read(item));
        Tween tween = animator.CreateTween();
        animator.AddAnimator(new Animator(tween, duration));
        tween.TweenProperty(item, "self_modulate:a", Math.Clamp(target, 0, 1), duration);
    }
}
