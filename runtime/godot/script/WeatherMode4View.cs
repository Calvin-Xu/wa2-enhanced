// SPDX-License-Identifier: MIT
// Measured mode-4 particle body rendering; scene compositing remains separate.
using Godot;
using System.Collections.Generic;

public partial class WeatherMode4View : Node2D
{
    public Texture2D Atlas;
    public WeatherMode4Model Model;
    public List<WeatherMode4Model.Draw> Particles = new();
    public override void _PhysicsProcess(double delta)
    {
        // One logical weather update per 60-Hz physics callback. Pausing this
        // node stops that clock; saving does not capture its particle cursor.
        if(Model==null)return;
        Particles=Model.Update();QueueRedraw();
    }
    public override void _Draw()
    {
        if (Atlas == null) return;
        foreach (var particle in Particles)
        {
            float alpha = System.Math.Clamp(particle.Alpha, 0, 255) / 255f;
            DrawTextureRectRegion(Atlas,
                new Rect2(new Vector2(particle.X, particle.Y), new Vector2(particle.Size, particle.Size)),
                new Rect2(0, 32, 32, 32), new Color(1, 1, 1, alpha), false, false);
        }
    }
}
