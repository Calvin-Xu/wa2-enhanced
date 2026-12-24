// SPDX-License-Identifier: MIT
using Godot;

// The original uses texture261 for background/characters and group0 weather,
// then descriptor1033 applies F/FB to that composed RGB. Bitmap overlays and
// the later weather groups draw to the outer target. UI remains outside it.
public sealed class SceneColorComposition
{
    public SubViewport Body { get; }
    public SubViewportContainer Presenter { get; }
    private readonly Wa2EngineMain engine;
    private readonly Viewport outer;

    public SceneColorComposition(Wa2EngineMain engine)
    {
        this.engine=engine;
        outer=engine.Viewport;
        var presenter=new SubViewportContainer {
            Name="SceneColorComposition", Size=new(1280,720), Stretch=true,
            MouseFilter=Control.MouseFilterEnum.Ignore,
            Material=new ShaderMaterial { Shader=GD.Load<Shader>("res://shader/scene_color.gdshader") }
        };
        Body=new SubViewport { Name="Body", Size=new(1280,720), TransparentBg=false,
            HandleInputLocally=false, RenderTargetUpdateMode=SubViewport.UpdateMode.Always };
        outer.AddChild(presenter);outer.MoveChild(presenter,0);presenter.AddChild(Body);
        Presenter=presenter;
        engine.BgTexture.Reparent(Body,false);engine.CharGroup.Reparent(Body,false);
        engine.MaskTexture.Reparent(Body,false);
        DisableObjectColor(engine.BgTexture);
        foreach(var character in engine.Chars)DisableObjectColor(character);
        // The upstream rain layer belongs to the background presentation.
        // Wider rain/effect semantics are still a separately measured domain.
        engine.Rain.Reparent(Body,false);
    }

    private static void DisableObjectColor(CanvasItem item)
    {
        if(item.Material is ShaderMaterial material)
            material.SetShaderParameter("apply_screen_color",false);
    }

    public void RouteWeather(CanvasItem item,int index)
    {
        if(item==null)return;
        Node parent=index==0?(engine.ImageWeatherBody??Body):outer;
        if(item.GetParent()!=parent)item.Reparent(parent,false);
    }
}
