// SPDX-License-Identifier: MIT
// Source-only native mode3/mask0 integration candidate. No new simulation math.
// Small/front routing retains the current port mapping, not original layer proof.
using Godot;
using System;
using System.Collections.Generic;
using Controller=SpecialMode3Mask0CpuControllerCandidateV3_20261020;
using Model=SpecialMode3Mask0StreamingCandidateV4_20261020;

public sealed class StoryMode3Mask0NativeAdapterV1_20261020 : IDisposable
{
    private readonly Controller controller;
    public StoryMode3ReadOnlyViewV1_20261020 Small { get; }
    public StoryMode3ReadOnlyViewV1_20261020 LargeMedium { get; }
    private bool disposed;
    public static bool Supports(int raw,int turbulence,int group,int index) =>
        (raw==3||raw==259)&&turbulence==0&&group==2&&index==0;

    // Prepare before the engine clears an old owner. This performs no Next,
    // clock read, tree mutation, global State write or original GPU mutation.
    public StoryMode3Mask0NativeAdapterV1_20261020(WeatherRandomStream stream,
        Texture2D atlas,int raw,int count,int speedX,int speedY,
        int turbulence,int group,int index)
    {
        if(!Supports(raw,turbulence,group,index))throw new ArgumentException("Supported whole mode3 input required");
        if(stream==null||atlas==null||!GodotObject.IsInstanceValid(atlas)||
            atlas.GetWidth()!=64||atlas.GetHeight()!=128)
            throw new ArgumentException("Existing process stream and full64x128 atlas required");
        controller=new Controller(new Model.DirectCrtBridge(stream.Next,()=>stream.State));
        controller.Replace(raw,Math.Clamp(count,0,400),speedX,speedY,turbulence,group,index);
        Small=new StoryMode3ReadOnlyViewV1_20261020 {Name="StorySnowSmall",TextureFilter=CanvasItem.TextureFilterEnum.Linear};
        LargeMedium=new StoryMode3ReadOnlyViewV1_20261020 {Name="StorySnowLargeMedium",TextureFilter=CanvasItem.TextureFilterEnum.Linear};
        Small.ConfigureOnce(()=>controller.CurrentPacket,atlas,1);
        LargeMedium.ConfigureOnce(()=>controller.CurrentPacket,atlas,10);
    }
    public void Attach(Node parent)
    {
        if(disposed||parent==null||!GodotObject.IsInstanceValid(parent))throw new InvalidOperationException("Live parent required");
        if(Small.GetParent()!=null||LargeMedium.GetParent()!=null)throw new InvalidOperationException("Attach once");
        try{parent.AddChild(Small);parent.AddChild(LargeMedium);Publish();}
        catch{Dispose();throw;}
    }
    public void Step(ulong logicalVisit)
    {
        if(disposed)return;
        try{controller.Step(logicalVisit);}
        finally{Publish();} // both consumers see a new fault packet too
    }
    public bool TryChange(int x,int y,int count,int group,int index,int turbulence)
    {
        if(disposed)throw new ObjectDisposedException(nameof(StoryMode3Mask0NativeAdapterV1_20261020));
        // Inspect the WHOLE request before applying any target. The caller
        // chooses legacy GPU fallback on false; no partial CPU mutation occurs.
        if((group!=-1000&&group!=2)||(index!=-1000&&index!=0)||
            (turbulence!=-1000&&turbulence!=0))return false;
        controller.ApplyWholeRequest(230,new int[]{x,y,count,group,index,turbulence});
        return true;
    }
    private void Publish()
    {
        Exception failure=null;
        try{Small.PublishCurrent();}catch(Exception e){failure=e;}
        try{LargeMedium.PublishCurrent();}catch(Exception e){failure??=e;}
        if(failure!=null)throw failure;
    }
    public void SetExistingLayerZ(int z,int characterZ)
    {
        // Preserve current port placement; neutral priority does not prove
        // original front/back or paired-descriptor target meaning.
        Small.ZIndex=Math.Min(z,characterZ-1);
        LargeMedium.ZIndex=Math.Max(z,characterZ+1);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        // Empty CURRENT identity first; never restore a stale geometry packet.
        try{controller.Clear();Publish();}
        finally{Retire(Small);Retire(LargeMedium);}
    }
    private static void Retire(Node2D view)
    {
        if(!GodotObject.IsInstanceValid(view))return;
        view.Hide();view.GetParent()?.RemoveChild(view);view.QueueFree();
    }
}
