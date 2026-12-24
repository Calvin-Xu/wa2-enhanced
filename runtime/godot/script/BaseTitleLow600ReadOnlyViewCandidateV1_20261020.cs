// SOURCE ONLY: separate Base low600 fixed-index1 view, UNCOMPILED/UNWIRED.
// Root static contract717c68 qualifies descending unique survivor slots only
// within common order4163. No ordinary Title/global layer or target claim.
// Host owns publication/redraw after updates AND lifecycle/fault publications.
// No model/controller update, provider, clock or source-scene assignment.
using Godot;
using System;
using Packet=SpecialMode3Mask0CpuControllerCandidateV1_20261020.Packet;
using Descriptor=SpecialMode3Mask0CpuControllerCandidateV1_20261020.Descriptor;

public sealed partial class BaseTitleLow600ReadOnlyViewCandidateV1_20261020 : Node2D
{
    public const string ControllerSha256="ac2ce99455d8fb8802b99d56fc6a92b57308b7341d0ac0b74f176d0f4d3e0d30";
    private Func<Packet> readCurrent;
    private Texture2D atlas;
    private int neutralPriority;
    private bool configured;
    private Packet cached;
    private Descriptor[] ordered=Array.Empty<Descriptor>();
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
        if(priority!=1)
            throw new ArgumentException("Base fixed-index1 view accepts neutral tag1 only");
        readCurrent=currentPublication;atlas=textureAtlas;neutralPriority=priority;configured=true;
    }

    // Host must call this after the one logical update and every lifecycle or
    // fault publication. QueueRedraw requests display only; it never advances.
    public void PublishCurrent()
    {
        if(!configured)throw new InvalidOperationException("Configure the inert view first");
        try
        {
            Packet next=readCurrent();
            Descriptor[] prepared=PrepareDescending(next);
            cached=next;ordered=prepared;
        }
        catch{cached=null;ordered=Array.Empty<Descriptor>();QueueRedraw();throw;}
        QueueRedraw();
    }

    // Copy only the actual immutable publication, never scan a model pool.
    // Packet lacks original index/order metadata: the fixed Base host/delegate
    // source binding remains mandatory; neutral tags do not establish a layer.
    private static Descriptor[] PrepareDescending(Packet packet)
    {
        if(packet==null||!packet.HasOwner||packet.Faulted)return Array.Empty<Descriptor>();
        Descriptor[] values=packet.CopyDescriptors();
        if(values.Length>400)throw new ArgumentException("At most400 actual survivors");
        var seen=new bool[400];
        foreach(var descriptor in values)
        {
            int slot=descriptor.Slot;
            if(slot<0||slot>=400||seen[slot])
                throw new ArgumentException("Unique actual survivor slots0..399 required");
            seen[slot]=true;
            if(descriptor.NeutralPriority!=1||descriptor.Geometry.Depth<248||descriptor.Geometry.Depth>255)
                throw new ArgumentException("Only attained Base low600 neutral1 geometry");
        }
        Array.Sort(values,(a,b)=>b.Slot.CompareTo(a.Slot));
        return values;
    }

    private bool IsExactCurrent(Packet expected)
    {
        Packet now;
        try{now=readCurrent();}
        catch{cached=null;ordered=Array.Empty<Descriptor>();throw;}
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
        foreach(var descriptor in ordered)
        {
            // Only actual unique survivor slots, descending within4163. This
            // neutral tag is neither an original layer nor a target mapping.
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
