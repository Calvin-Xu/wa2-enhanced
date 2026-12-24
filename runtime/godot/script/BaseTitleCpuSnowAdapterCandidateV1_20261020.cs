// SOURCE ONLY: best-effort basic matching proposal, UNCOMPILED/UNEXECUTED.
// Retains V5 exact GPU restoration, lifecycle identity and process CRT ownership.
// Low600 and native semantic reset are bounded matching choices, not original RAM proof.
using Godot;
using System;
using Host=BaseTitleLow600HostControllerV2_20261020;
using Lifecycle=Wa2EngineMain.BaseTitleWeatherLifecycleObservation;
using Model=BaseTitleLow600CandidateV2_20261020;
using View=BaseTitleLow600ReadOnlyViewCandidateV1_20261020;

public sealed class BaseTitleCpuSnowAdapterCandidateV1_20261020
{
    private readonly TitleMenu title;
    private readonly AnimationPlayer animation;
    private readonly Host host;
    private readonly Wa2EngineMain engine;
    private Host.OpenToken pending,session;
    private Lifecycle resetObservation,ownedObservation;
    private Node2D facade;
    private View view;
    private Texture2D fullAtlas;
    private GpuParticles2D retainedGpu;
    private StringName retainedGpuName;
    private int retainedGpuIndex=-1;
    private bool disposed;
    private ulong presentationEpoch,globalVisitSerial;
    public bool HasOwner=>!disposed&&host.HasOwner&&OwnedLifecycleCurrent;
    public ulong Epoch=>host.Epoch;
    public bool WaitingForFirst603=>!disposed&&host.WaitingForFirst603&&ResetLifecycleCurrent;
    private bool ResetLifecycleCurrent=>resetObservation!=null&&resetObservation.CompletedReset&&
        resetObservation.Active==0&&resetObservation.RequestedKind==0&&
        ReferenceEquals(engine.BaseTitleWeatherLifecycle,resetObservation);
    private bool OwnedLifecycleCurrent=>ownedObservation!=null&&ownedObservation.Active==1&&
        ReferenceEquals(engine.BaseTitleWeatherLifecycle,ownedObservation);
    public bool IsCurrentSession(Host.OpenToken token)=>!disposed&&token!=null&&ReferenceEquals(token,session)&&
        host.IsCurrentSession(token)&&(host.HasOwner?OwnedLifecycleCurrent:ResetLifecycleCurrent);

    public BaseTitleCpuSnowAdapterCandidateV1_20261020(TitleMenu owner,AnimationPlayer player,
        Wa2EngineMain existingEngine)
    {
        Need(owner!=null&&player!=null&&existingEngine!=null,"Exact live Title/process engine required");
        title=owner;animation=player;engine=existingEngine;
        WeatherRandomStream existingProcessStream=engine.WeatherRandom;
        Need(existingProcessStream!=null,"Existing process stream required");
        // Calls go directly to the process-lived provider. No State assignment,
        // local seed, RNG clone or copy-back bridge exists.
        host=new Host(new Model.DirectCrtBridge(existingProcessStream.Next,()=>existingProcessStream.State));
    }
    private static void Need(bool value,string message)
    {if(!value)throw new InvalidOperationException(message);}
    public Host.OpenToken BeginOpen()
    {
        Need(!disposed,"A tree-exit disposed adapter cannot be reused");
        Retire(); // Restore any earlier exact GPU before recapturing this opening.
        Lifecycle observed=engine.BaseTitleWeatherLifecycle;
        Need(observed!=null&&observed.CompletedReset&&observed.Active==0&&observed.RequestedKind==0,
            "A completed semantic ResetWeather event is required; absence is not inactive authority");
        pending=host.BeginOpen();session=null;resetObservation=observed;ownedObservation=null;
        PublishIfLive();return pending;
    }
    private void PublishIfLive()
    {
        if(GodotObject.IsInstanceValid(view)&&view.IsInsideTree())view.PublishCurrent();
    }
    private static long Sample(ulong raw)
    {
        Need(raw<=(ulong)(int.MaxValue-16),"Only normal positive non-wrap Title-clock domain is proposed");
        return checked((long)raw);
    }
    private void InstallFreshPresentation(ulong capturedEpoch)
    {
        Need(!disposed&&facade==null&&retainedGpu==null&&title.IsInsideTree(),
            "Only a live unowned presentation may install a Base facade");
        Node previous=title.GetNode<Node>("GPUParticles2D");
        Need(previous is GpuParticles2D&&ReferenceEquals(previous.GetParent(),title)&&!previous.IsQueuedForDeletion(),
            "Capture the exact current original GPU, never a facade or queued node");
        var gpu=(GpuParticles2D)previous;
        Need(gpu.Texture is AtlasTexture,"Source weather tile must be an AtlasTexture");
        var tile=(AtlasTexture)gpu.Texture;
        Need(tile.Region==new Rect2(0,32,32,32)&&tile.Atlas!=null&&
            tile.Atlas.GetWidth()==64&&tile.Atlas.GetHeight()==128,"Exact declared full weather atlas and tile");
        fullAtlas=tile.Atlas;
        var script=GD.Load<Script>("res://script/base_title_snow_facade.gd");
        Need(script!=null,"Exact separately source-pinned facade script must be staged");
        Node2D next=null;
        try
        {
            next=new Node2D {Name="GPUParticles2D",Transform=Transform2D.Identity,
                Modulate=Colors.White,SelfModulate=Colors.White,ZIndex=gpu.ZIndex};
            next.SetScript(script);next.Set("emitting",false);
            Need(next.HasMethod("restart")&&next.HasSignal("emission_changed")&&next.HasSignal("restart_requested"),
                "Four existing animation tracks require the actual facade property/method/signals");
            var nextView=new View {Name="BaseTitleReadOnlySnow",Transform=Transform2D.Identity,
                TextureFilter=CanvasItem.TextureFilterEnum.Linear,TextureRepeat=CanvasItem.TextureRepeatEnum.Disabled,
                Modulate=Colors.White,SelfModulate=Colors.White,ZIndex=0};
            nextView.ConfigureOnce(host.ReadCurrentPacket,fullAtlas,1);next.AddChild(nextView);
            next.Connect("emission_changed",Callable.From<bool>(value=> {
                if(disposed||presentationEpoch!=capturedEpoch||!ReferenceEquals(facade,next))return;
                if(host.SetEmission(capturedEpoch,value))PublishIfLive();
            }));
            next.Connect("restart_requested",Callable.From(()=> {
                if(disposed||presentationEpoch!=capturedEpoch||!ReferenceEquals(facade,next))return;
                if(host.RestartPresentation(capturedEpoch))Retire();
            }));
            // The exact original GPU remains detached and owned, never freed or
            // recreated. Legacy configuration may replace it only after restore.
            retainedGpu=gpu;retainedGpuName=gpu.Name;retainedGpuIndex=gpu.GetIndex();
            facade=next;view=nextView;presentationEpoch=capturedEpoch;
            title.RemoveChild(gpu);title.AddChild(next);title.MoveChild(next,retainedGpuIndex);
            Need(ReferenceEquals(title.GetNodeOrNull<Node>("GPUParticles2D"),next)&&
                next.GetIndex()==retainedGpuIndex&&gpu.GetParent()==null,"Exact facade installation custody");
            animation.ClearCaches();
        }
        catch
        {
            // Once owned fields exist, CompleteResetCore's Retire restores the
            // original even after a partial detach/attach. Before that, only the
            // newly authored detached tree may be queued for destruction.
            if(!ReferenceEquals(facade,next)&&GodotObject.IsInstanceValid(next)&&next.GetParent()==null)
                next.QueueFree();
            throw;
        }
    }
    private void RestoreOriginalPresentation()
    {
        presentationEpoch=0; // Disable retained facade callbacks before any tree mutation.
        if(retainedGpu==null)
        {
            Need(facade==null&&view==null,"A facade must retain its exact detached original GPU");
            fullAtlas=null;return;
        }
        Need(!disposed&&title.IsInsideTree()&&GodotObject.IsInstanceValid(retainedGpu)&&
            !retainedGpu.IsQueuedForDeletion()&&retainedGpu.Name==retainedGpuName,
            "Restore only the live exact retained GPU into a live Title");
        Node originalParent=retainedGpu.GetParent();
        Need(originalParent==null||ReferenceEquals(originalParent,title),"Never reparent a foreign-owned GPU");
        if(GodotObject.IsInstanceValid(facade))
        {
            Node facadeParent=facade.GetParent();
            Need(facadeParent==null||ReferenceEquals(facadeParent,title),"Never remove a foreign-owned facade");
            if(ReferenceEquals(facadeParent,title))
            {
                Need(ReferenceEquals(title.GetNodeOrNull<Node>("GPUParticles2D"),facade)&&
                    facade.GetIndex()==retainedGpuIndex,"Exact owned facade name/index required before restore");
                title.RemoveChild(facade);
            }
            if(!facade.IsQueuedForDeletion())facade.QueueFree();
        }
        Need(retainedGpuIndex>=0&&retainedGpuIndex<=title.GetChildCount(),"Original sibling index must still exist");
        if(originalParent==null)
        {
            Need(title.GetNodeOrNull<Node>("GPUParticles2D")==null,"Do not replace an unrelated named child");
            title.AddChild(retainedGpu);
        }
        title.MoveChild(retainedGpu,retainedGpuIndex);
        Need(ReferenceEquals(title.GetNodeOrNull<Node>("GPUParticles2D"),retainedGpu)&&
            retainedGpu.GetIndex()==retainedGpuIndex,"Exact original GPU identity/name/index restored");
        animation.ClearCaches();
        // Relinquish ownership: the unchanged legacy path may now duplicate and
        // free this attached GPU. The next CPU opening recaptures its successor.
        facade=null;view=null;retainedGpu=null;retainedGpuIndex=-1;fullAtlas=null;
    }
    public bool CompleteResetWithoutRequest(Host.OpenToken token)=>CompleteResetCore(token,false,0);
    // Controlled capability only; ordinary Title does not call this selected703
    // route until its case4 request/deadline arrival is separately qualified.
    public bool CompleteResetWithExplicit703(Host.OpenToken token,long firstAuthorizedDeadline)=>
        CompleteResetCore(token,true,firstAuthorizedDeadline);
    private bool CompleteResetCore(Host.OpenToken token,bool selected703,long firstAuthorizedDeadline)
    {
        if(disposed||token==null||!ReferenceEquals(token,pending)||token.Epoch!=host.Epoch||
            !title.IsVisibleInTree()||!ResetLifecycleCurrent)return false;
        try
        {
            InstallFreshPresentation(token.Epoch);
            bool completed=selected703?host.CompleteReset(token,firstAuthorizedDeadline):host.CompleteResetWithoutRequest(token);
            if(!completed){Retire();return false;}
            pending=null;session=token;
            if(selected703&&!CommitFixedRequest(0x703))return false;
            PublishIfLive();return true;
        }
        catch{Retire();throw;}
    }
    private bool CommitFixedRequest(int rawKind)
    {
        // Host construction succeeded. Atomically compare the exact still-current
        // reset token before publishing semantic Active1; never call GPU SetWeather.
        if(!engine.TryCommitBaseTitleFixedWeatherRequest(resetObservation,rawKind,out var committed))
        {Retire();return false;}
        ownedObservation=committed;resetObservation=null;return true;
    }
    public int ApplyFixed603ThenVisit(ulong expectedEpoch,ulong arrivalTicket,
        long sampledMilliseconds,long firstAuthorizedDeadline)
    {
        if(disposed||session==null||expectedEpoch!=host.Epoch||!host.IsCurrentSession(session)||
            !host.WaitingForFirst603||!title.IsVisibleInTree()||!ResetLifecycleCurrent)return 0;
        Need(sampledMilliseconds>=0&&sampledMilliseconds<=int.MaxValue-16&&
            firstAuthorizedDeadline==sampledMilliseconds,"Explicit SAME sampled arrival/deadline capability required");
        try
        {
            if(!host.ApplyFirstSettled603(expectedEpoch,arrivalTicket,firstAuthorizedDeadline))return 0;
            if(!CommitFixedRequest(0x603))return 0;
            PublishIfLive();
            // Root static case16 applies request BEFORE the same-visit weather
            // attempt. This controlled capability does exactly that; it does NOT
            // establish outer418d90 ordinary clock admission or the next deadline.
            return VisitFromTitleProcess(checked((ulong)sampledMilliseconds));
        }
        catch{Retire();throw;}
    }
    public bool TryObserveOrdinaryArrival(ulong sampledMilliseconds,bool hasSourceY,float sourceY,out int advanced)
    {
        advanced=0;
        if(disposed||!host.WaitingForFirst603||!ResetLifecycleCurrent||!hasSourceY||!float.IsFinite(sourceY)||
            BitConverter.SingleToInt32Bits(sourceY)!=0x43080000)return false;
        // Ordinary observation found first136 on EnginePre with this exact
        // completed native reset identity. This is best-effort semantic mapping,
        // not a read of the original executable's global Active word.
        long samePreSample=Sample(sampledMilliseconds);
        ulong arrivalTicket=checked(globalVisitSerial+1);
        advanced=ApplyFixed603ThenVisit(host.Epoch,arrivalTicket,samePreSample,samePreSample);
        return true;
    }
    // The sole proposed ordinary caller is the separate engine TITLE branch.
    // No draw, postdraw, animation, replay accumulator or GPU callback calls it.
    public int VisitFromTitleProcess(ulong rawMilliseconds)
    {
        if(disposed||!host.HasOwner||!title.IsVisibleInTree())return 0;
        if(!OwnedLifecycleCurrent){Retire();return 0;}
        long now=Sample(rawMilliseconds);globalVisitSerial=checked(globalVisitSerial+1);
        try
        {
            var result=host.Visit(host.Epoch,globalVisitSerial,now);
            PublishIfLive();return result.Advanced?1:0;
        }
        catch{Retire();throw;}
    }
    public void Retire()
    {
        if(disposed)return;
        pending=null;session=null;resetObservation=null;ownedObservation=null;
        host.Hidden();PublishIfLive(); // Empty publication precedes facade removal/restoration.
        RestoreOriginalPresentation(); // Never fabricate engine Active0 on presentation retirement.
    }
    public void DisposeForTreeExit()
    {
        if(disposed)return;
        disposed=true;presentationEpoch=0;
        pending=null;session=null;resetObservation=null;ownedObservation=null;
        host.ExitedTree(); // No AddChild/restore while Title exits its tree.
        if(GodotObject.IsInstanceValid(retainedGpu)&&retainedGpu.GetParent()==null&&
            !retainedGpu.IsQueuedForDeletion())retainedGpu.QueueFree();
        // Attached nodes belong to Title's exiting tree, including a restored
        // legacy GPU. Never free or reparent any attached/foreign node here.
        retainedGpu=null;retainedGpuIndex=-1;facade=null;view=null;fullAtlas=null;
    }
    // This source seam is INTENTIONALLY INERT. Root's attributed source contract
    // requires case16 background float136 AND original signed weatherActive==0.
    // Static sourceY correspondence is known; ordinary arrival/clock is not.
    // Native semantic lifecycle tokens are proposals, not original memory reads.
    // Never use animation finish/emitting, every Open, or host.HasOwner as Active0.
    public bool ObserveUnmappedSettledArrival(int sourceLocalCase,int backgroundBinary32,int weatherActive)
    {
        if(sourceLocalCase!=16||backgroundBinary32!=0x43080000||weatherActive!=0)return false;
        return false; // No ApplyFixedTitleRequest(0x603), model/provider mutation or caller exists.
    }
}
