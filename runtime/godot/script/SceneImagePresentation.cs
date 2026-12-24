// SPDX-License-Identifier: MIT
// Measured two-body image presentation. This opt-in adapter is restricted by
// its host to settled backgrounds and the separately measured base character
// cohort. Other effect/character/weather domains keep their existing fallback.
using Godot;
using System;
using System.Linq;

public sealed class SceneImagePresentation
{
    public static bool Enabled => System.Environment.GetEnvironmentVariable("WA2_TRIAL_IMAGE_EFFECTS") == "1";
    public readonly SceneImageEffect Policy = new();
    private readonly Viewport outer;
    private readonly SubViewport body;
    private readonly SubViewport incomingBody;
    private readonly SubViewportContainer presenter;
    private readonly SubViewportContainer incomingPresenter;
    private readonly Material normalMaterial;
    private readonly ShaderMaterial oldMaterial;
    private readonly ShaderMaterial incomingMaterial;
    private readonly Wa2Image background;
    private Wa2Image oldBackground;
    private Material oldBackgroundMaterial;
    private Action<bool> completed;
    private bool updateCharacters;
    private bool completionApplied;
    private Node liveCharacters;
    private Control outgoingCharacters;
    private readonly System.Collections.Generic.List<Material> outgoingCharacterMaterials=new();
    private readonly SubViewport.ClearMode originalClearMode;
    private ulong measuredCharacterGroup,measuredCharacterTexture;

    public bool CanReplaceCharacters=>liveCharacters!=null&&Policy.Effect==1&&Policy.Duration==30;
    public bool OwnsMeasuredCharacter(Node group,Wa2Image image)=>
        measuredCharacterGroup!=0&&group.GetInstanceId()==measuredCharacterGroup&&
        image.GetCurTexture()?.GetInstanceId()==measuredCharacterTexture;

    private static Wa2Image CloneVisual(Wa2Image source,Material material,string name)=>new() {
        Name=name,Size=source.Size,Position=source.Position,Scale=source.Scale,Rotation=source.Rotation,
        PivotOffset=source.PivotOffset,Color=source.Color,Modulate=source.Modulate,
        SelfModulate=source.SelfModulate,ZIndex=source.ZIndex,ZAsRelative=source.ZAsRelative,
        TextureFilter=source.TextureFilter,MouseFilter=Control.MouseFilterEnum.Ignore,
        Visible=source.Visible,Material=material};

    private void CloneCharacters(Node characters)
    {
        if(characters==null)return;
        var control=(Control)characters;
        outgoingCharacters=new Control {Name="ImageOutgoingCharacters",Size=control.Size,
            Position=control.Position,Scale=control.Scale,Rotation=control.Rotation,PivotOffset=control.PivotOffset,
            ZIndex=control.ZIndex,ZAsRelative=control.ZAsRelative,Modulate=control.Modulate,
            SelfModulate=control.SelfModulate,TextureFilter=control.TextureFilter,
            MouseFilter=Control.MouseFilterEnum.Ignore,Visible=control.Visible};
        body.AddChild(outgoingCharacters);
        foreach(Node child in characters.GetChildren())
        {
            if(child is not Wa2Image image)throw new NotSupportedException("Character child type");
            if(!image.Visible||image.GetCurTexture()==null)continue;
            if(image.GetNextTexture()!=null)throw new NotSupportedException("Unsettled character visual");
            Material material=(Material)image.Material.Duplicate(false);outgoingCharacterMaterials.Add(material);
            outgoingCharacters.AddChild(CloneVisual(image,material,"ImageOutgoing"+image.Name));
        }
    }

    private void ClearCharacterClones()
    {
        if(outgoingCharacters==null)return;
        outgoingCharacters.Hide();
        foreach(Node child in outgoingCharacters.GetChildren())if(child is CanvasItem item)item.Material=null;
        foreach(Material material in outgoingCharacterMaterials)material.Dispose();outgoingCharacterMaterials.Clear();
        outgoingCharacters.QueueFree();outgoingCharacters=null;
    }

    public bool Active => Policy.Active;
    public bool Busy => Active || Policy.PendingReset;
    public Node WeatherBody => completionApplied ? incomingBody : body;

    public SceneImagePresentation(Viewport outer, SubViewport body,
        SubViewportContainer presenter, Wa2Image background)
    {
        this.outer=outer;this.body=body;this.presenter=presenter;this.background=background;
        if(outer is not SubViewport target)throw new NotSupportedException("Outer viewport type");
        originalClearMode=target.RenderTargetClearMode;
        normalMaterial=presenter.Material;
        oldMaterial=FinalMaterial(body);
        incomingBody=new SubViewport {Name="Body",Size=new(1280,720),TransparentBg=false,
            HandleInputLocally=false,RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled};
        incomingPresenter=new SubViewportContainer {Name="SceneImageIncoming",Size=new(1280,720),Stretch=true,
            MouseFilter=Control.MouseFilterEnum.Ignore,Visible=false};
        outer.AddChild(incomingPresenter);
        outer.MoveChild(incomingPresenter,outer.GetChildren().IndexOf(presenter)+1);
        incomingPresenter.AddChild(incomingBody);
        incomingMaterial=FinalMaterial(incomingBody);
        incomingPresenter.Material=incomingMaterial;
    }

    private static ShaderMaterial FinalMaterial(SubViewport viewport)
    {
        var material=new ShaderMaterial {Shader=GD.Load<Shader>("res://shader/scene_image_effect.gdshader")};
        material.SetShaderParameter("source_nearest",viewport.GetTexture());
        material.SetShaderParameter("source_linear",viewport.GetTexture());
        return material;
    }

    public void Begin(Texture2D texture,int effect,int duration,bool updateCharacters,
        Vector2 offset,Vector2 scale,Action<bool> completed,Node characters=null,Action prepareCharacters=null)
    {
        if(!SceneImageEffect.Supports(effect)||duration<=0||texture==null)
            throw new NotSupportedException("Unmeasured image presentation inputs");
        if(characters!=null&&(characters is not Control||effect!=1||duration!=30||!updateCharacters||
            prepareCharacters==null||offset!=Vector2.Zero||scale!=Vector2.One))
            throw new NotSupportedException("Unmeasured character presentation inputs");
        int inheritedAlpha=255;
        if(Busy)
        {
            if(!CanReplaceCharacters||characters==null)
                throw new InvalidOperationException("Image interruption requires separate original evidence");
            inheritedAlpha=Active?Policy.IncomingAlpha:255;
            // The selected incoming body becomes outgoing. Discard the prior
            // outgoing body and its completion callback without completing it.
            Normalize();
        }
        // Duplicate(0) creates a native ColorRect without the managed script.
        // Copy only the measured drawable's visual properties explicitly.
        oldBackgroundMaterial=(Material)background.Material.Duplicate(false);
        oldBackground=new Wa2Image {Name="ImageOutgoingBackground",Size=background.Size,
            Position=background.Position,Scale=background.Scale,Rotation=background.Rotation,
            PivotOffset=background.PivotOffset,Color=background.Color,Modulate=background.Modulate,
            SelfModulate=background.SelfModulate,ZIndex=background.ZIndex,ZAsRelative=background.ZAsRelative,
            TextureFilter=background.TextureFilter,MouseFilter=Control.MouseFilterEnum.Ignore,
            Visible=background.Visible,Material=oldBackgroundMaterial};
        body.AddChild(oldBackground);body.MoveChild(oldBackground,0);
        CloneCharacters(characters);
        background.Reparent(incomingBody,false);
        if(characters!=null)
        {
            characters.Reparent(incomingBody,false);liveCharacters=characters;prepareCharacters();
            measuredCharacterGroup=characters.GetInstanceId();
            measuredCharacterTexture=characters.GetChildren().OfType<Wa2Image>()
                .Single(image=>image.GetCurTexture()!=null).GetCurTexture().GetInstanceId();
        }
        else measuredCharacterGroup=measuredCharacterTexture=0;
        background.SetCurTexture(texture);background.SetNextTexture(null);background.SetMaskTexture(null);
        background.SetCurOffset(offset);background.SetCurScale(scale);background.SetBlend(0);
        this.updateCharacters=updateCharacters;this.completed=completed;completionApplied=false;
        incomingBody.RenderTargetUpdateMode=SubViewport.UpdateMode.Always;
        presenter.Material=oldMaterial;presenter.Show();incomingPresenter.Show();
        // The measured character finals can both be partially transparent.
        // Original D3D draws retain their previous destination in this domain.
        if(characters!=null)((SubViewport)outer).RenderTargetClearMode=SubViewport.ClearMode.Never;
        Policy.Begin(effect,duration,inheritedAlpha);ApplyFinals();
    }

    public void ApplyMotion(Vector2 oldScale,Vector2 oldPivot,Vector2 oldOffset,
        Vector2 selectedScale,Vector2 selectedPivot,Vector2 selectedOffset)
    {
        if(!Busy)return;
        oldBackground.SetCurScale(oldScale);oldBackground.SetCurOffset(oldOffset);
        ((ShaderMaterial)oldBackground.Material).SetShaderParameter("cur_pivot",oldPivot);
        background.SetCurScale(selectedScale);background.SetCurOffset(selectedOffset);
        ((ShaderMaterial)background.Material).SetShaderParameter("cur_pivot",selectedPivot);
    }

    private void ApplyFinals()
    {
        presenter.Visible=Policy.OldVisible;
        oldMaterial.SetShaderParameter("vertex_alpha",Policy.OldAlpha/255f);
        oldMaterial.SetShaderParameter("shift_y",(float)Policy.OldY);
        oldMaterial.SetShaderParameter("zoom",Policy.OldScale);
        oldMaterial.SetShaderParameter("linear_sample",Policy.OldLinear);
        incomingMaterial.SetShaderParameter("vertex_alpha",Policy.IncomingAlpha/255f);
        incomingMaterial.SetShaderParameter("shift_y",(float)Policy.IncomingY);
        incomingMaterial.SetShaderParameter("zoom",1f);
        incomingMaterial.SetShaderParameter("linear_sample",false);
    }

    public bool Step()
    {
        if(!Busy)return false;
        bool wasActive=Active;
        Policy.Step();ApplyFinals();
        if(wasActive&&!Active)
        {
            completionApplied=true;
            completed?.Invoke(updateCharacters);
        }
        if(!Busy){Normalize();return true;}
        return false;
    }

    private void Normalize()
    {
        background.Reparent(body,false);body.MoveChild(background,0);
        if(liveCharacters!=null){liveCharacters.Reparent(body,false);liveCharacters=null;}
        ClearCharacterClones();
        ((SubViewport)outer).RenderTargetClearMode=originalClearMode;
        if(oldBackground!=null)
        {
            oldBackground.Hide();oldBackground.Material=null;
            oldBackgroundMaterial.Dispose();oldBackgroundMaterial=null;
            oldBackground.QueueFree();oldBackground=null;
        }
        incomingPresenter.Hide();incomingBody.RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled;
        presenter.Material=normalMaterial;presenter.Show();
        completionApplied=false;completed=null;
    }

    public void Reset()
    {
        if(oldBackground!=null)Normalize();
        // Finish only the presentation policy when a validated load/reset
        // discards the previous scene. This does not advance particles/scripts.
        while(Policy.Active)Policy.Step();
        if(Policy.PendingReset)Policy.Step();
        measuredCharacterGroup=measuredCharacterTexture=0;
    }

    public object Observe()=>new {enabled=Enabled,active=Active,busy=Busy,
        completion_applied=completionApplied,policy=Policy.Observe(),
        background_parent=background.GetParent()?.Name.ToString(),
        character_parent=liveCharacters?.GetParent()?.Name.ToString(),
        outgoing_characters=outgoingCharacters?.GetChildCount()??0,
        clear_mode=((SubViewport)outer).RenderTargetClearMode.ToString(),
        outgoing_presented=presenter.Visible,incoming_presented=incomingPresenter.Visible};
}
