// SOURCE ONLY: inert private Godot view proposal, UNCOMPILED/UNWIRED.
// Host owns publication/redraw after updates AND Clear/fault/Replace. No clock,
// model/controller update, provider, target, scene or original layer mapping.
using Godot;
using System;
using Packet=SpecialMode3Mask0CpuControllerCandidateV3_20261020.Packet;

public sealed partial class StoryMode3ReadOnlyViewV1_20261020 : Node2D
{
    public const string ControllerSha256="d47da7a83f61a0479445255146a2e7cc73d8f00ca21caa97baac7bebf049fee5";
    private Func<Packet> readCurrent;
    private Texture2D atlas;
    private int neutralPriority;
    private bool configured;
    private Packet cached;
    public bool GodotRenderingOrOriginalLayerMappingAccepted=>false;
    public bool NaturalClockOrHostLifecycleAccepted=>false;

    // The delegate contract is READ-ONLY current publication only. Its closure
    // purity and serialized host scheduling remain future integration gates.
    // No owner/update operation is exposed to or invoked by this view.
    public void ConfigureOnce(Func<Packet> currentPublication,Texture2D textureAtlas,int priority)
    {
        if(configured)throw new InvalidOperationException("View configuration is fixed once");
        if(currentPublication==null||textureAtlas==null)
            throw new ArgumentNullException("Read-only publication and Atlas are required");
        if(priority!=1&&priority!=10)
            throw new ArgumentException("Only explicit neutral descriptor priority1or10");
        readCurrent=currentPublication;atlas=textureAtlas;neutralPriority=priority;configured=true;
    }

    // Host must call this after the one logical update and every lifecycle or
    // fault publication. QueueRedraw requests display only; it never advances.
    public void PublishCurrent()
    {
        if(!configured)throw new InvalidOperationException("Configure the inert view first");
        try{cached=readCurrent();}
        catch{cached=null;QueueRedraw();throw;}
        QueueRedraw();
    }

    private bool IsExactCurrent(Packet expected)
    {
        Packet now;
        try{now=readCurrent();}
        catch{cached=null;throw;}
        // A fault can keep Generation unchanged. Generation is deliberately
        // NOT a substitute for exact CURRENT object identity and flags.
        return expected!=null&&ReferenceEquals(expected,cached)&&
            ReferenceEquals(expected,now)&&now.HasOwner&&!now.Faulted;
    }

    public override void _Draw()
    {
        if(!configured||atlas==null||!GodotObject.IsInstanceValid(atlas))return;
        Packet expected=cached;
        if(!IsExactCurrent(expected))return;
        foreach(var descriptor in expected.Descriptors)
        {
            // Filter ONLY the supplied neutral descriptor tag. No depth-based
            // layer classification, sorting, all-active scan or quota exists.
            if(descriptor.NeutralPriority!=neutralPriority)continue;
            var draw=descriptor.Geometry;
            var destination=new Rect2(draw.X,draw.Y,draw.Side,draw.Side);
            var source=new Rect2(0,32,32,32);
            var color=new Color(1,1,1,draw.Alpha/255f);
            // Re-read immediately before EACH submission. A new current packet
            // skips cached geometry; host must publish/redraw that new packet.
            if(!IsExactCurrent(expected))return;
            DrawTextureRectRegion(atlas,destination,source,color,false,false);
        }
    }
}
