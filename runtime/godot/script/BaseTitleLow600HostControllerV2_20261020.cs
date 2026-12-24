// SOURCE ONLY: isolated native Title ownership/deadline proposal, UNEXECUTED.
// No original clock/lifecycle or ordinary runtime activation follows.
// V2 adds an ownerless completed session and explicit first603 capability only;
// neither local session readiness nor HasOwner represents native weatherActive.
using System;
using System.Collections.Generic;
using Model=BaseTitleLow600CandidateV2_20261020;
using Inputs=BaseTitleLow600ConstructionInputsV1_20261020;
using Geometry=SpecialMode3Mask0GeometryCandidateV1;
using Packet=SpecialMode3Mask0CpuControllerCandidateV1_20261020.Packet;
using Descriptor=SpecialMode3Mask0CpuControllerCandidateV1_20261020.Descriptor;

public sealed class BaseTitleLow600HostControllerV2_20261020
{
    public sealed class OpenToken
    {
        public ulong Epoch {get;}
        internal OpenToken(ulong value){Epoch=value;}
    }
    public readonly record struct VisitResult(string Reason,Packet Packet,long DeadlineBefore,long DeadlineAfter,
        ulong Serial,ulong Epoch,bool Advanced);
    private readonly object gate=new object();
    private readonly Model.ICrtStream stream;
    private readonly Inputs inputs;
    private Model owner;
    private Model.StateFrame frame;
    private Descriptor[] projected=Array.Empty<Descriptor>();
    private Packet current;
    private OpenToken pending,completedSession;
    private bool waitingForFirst603,hasFirstArrivalTicket;
    private ulong firstArrivalTicket;
    private ulong epoch,generation,lastSerial;
    private bool hasSerial,active,visible,emitting,opening,faulted,overlay;
    private long lastSample=-1,nextDeadline;
    private bool deadlineArmed;
    public ulong AdvanceCalls {get;private set;}
    public ulong RequestCalls {get;private set;}
    public ulong SuccessfulAttachments {get;private set;}
    public ulong PacketReadCalls {get;private set;}
    public ulong CompletedNoRequestSessions {get;private set;}
    public ulong Epoch {get {lock(gate)return epoch;}}
    public ulong Generation {get {lock(gate)return generation;}}
    public bool HasOwner {get {lock(gate)return owner!=null&&active&&!faulted;}}
    public bool Opening {get {lock(gate)return opening;}}
    public bool Visible {get {lock(gate)return visible;}}
    public bool EmissionGate {get {lock(gate)return emitting;}}
    public bool OverlayPresent {get {lock(gate)return overlay;}}
    public bool Faulted {get {lock(gate)return faulted;}}
    public bool HasGlobalSerial {get {lock(gate)return hasSerial;}}
    public ulong LastGlobalSerial {get {lock(gate)return lastSerial;}}
    public long NextDeadline {get {lock(gate)return nextDeadline;}}
    public Model.StateFrame FrameForQualification {get {lock(gate)return frame;}}
    public bool WaitingForFirst603 {get {lock(gate)return waitingForFirst603&&
        completedSession!=null&&completedSession.Epoch==epoch&&!opening&&visible&&!faulted&&owner==null&&!active;}}
    internal ulong FirstArrivalTicketForQualification {get {lock(gate)return firstArrivalTicket;}}
    public bool IsCurrentSession(OpenToken token)
    {
        lock(gate)return token!=null&&ReferenceEquals(token,completedSession)&&token.Epoch==epoch&&
            !opening&&visible&&!faulted&&(waitingForFirst603||(owner!=null&&active));
    }

    public BaseTitleLow600HostControllerV2_20261020(Model.ICrtStream directCurrentStream)
    {
        Need(directCurrentStream!=null,"Direct existing process provider required");
        inputs=Inputs.CreateValidated();stream=directCurrentStream;
        current=MakeEmpty(); // No owner/provider State or Next needed.
    }
    // Reads are provider/model/clock silent; only diagnostic getter count changes.
    public Packet ReadCurrentPacket()
    {
        lock(gate){PacketReadCalls=checked(PacketReadCalls+1);return current;}
    }
    public bool IsExactDrawable(Packet candidate)
    {
        lock(gate)return ReferenceEquals(candidate,current)&&active&&visible&&emitting&&
            !faulted&&owner!=null&&candidate.HasOwner&&!candidate.Faulted;
    }
    private Packet MakeEmpty()=>new Packet(generation,hasSerial,lastSerial,false,faulted,false,
        0,0,Array.Empty<Descriptor>());
    private void Publish(bool advanced)
    {
        generation=checked(generation+1);
        current=active&&visible&&emitting&&!faulted&&owner!=null&&frame!=null
            ?new Packet(generation,hasSerial,lastSerial,true,false,advanced,frame.Tick,
                frame.UpdateNumber,projected)
            :MakeEmpty();
    }
    private void Remember(Model.StateFrame value)
    {
        Need(value!=null&&(value.RawMode==0x703||value.RawMode==0x603)&&value.DrawGroup==1&&
            value.Index==1&&value.CurrentTurbulence==0&&value.TargetTurbulence==0,
            "Fixed Base publication only");
        byte[] raw=value.Particle400Raw;Need(raw.Length==16000,"Whole immutable source400");
        var slots=value.ProspectiveWalkSurvivorIndices;
        var values=new Descriptor[slots.Count];int previous=-1;
        Need(slots.Count<=400,"Bounded actual visited survivors");
        for(int n=0;n<slots.Count;n++)
        {
            int slot=slots[n];Need(slot>previous&&slot>=0&&slot<400,"Unique ascending actual walk order");
            previous=slot;Geometry.Draw draw=Geometry.Decode(raw.AsSpan(slot*40,40));
            Need(draw.Depth>=248&&draw.Depth<=255,"Only attained low600 small geometry");
            values[n]=new Descriptor(slot,draw,1); // Authored neutral tag, never original target/layer.
        }
        frame=value;projected=values;
    }
    public OpenToken BeginOpen()
    {
        lock(gate)
        {
            // Detach references only. No model reset/Stop, State copy or RNG seed.
            epoch=checked(epoch+1);owner=null;frame=null;projected=Array.Empty<Descriptor>();
            active=false;visible=true;emitting=false;opening=true;faulted=false;overlay=false;
            completedSession=null;waitingForFirst603=false;hasFirstArrivalTicket=false;firstArrivalTicket=0;
            deadlineArmed=false;pending=new OpenToken(epoch);Publish(false);return pending;
        }
    }
    public bool CompleteReset(OpenToken token,long firstDeadlineMilliseconds)
    {
        Need(firstDeadlineMilliseconds>=0&&firstDeadlineMilliseconds<=int.MaxValue-16,
            "Controlled positive non-wrap deadline domain only");
        lock(gate)
        {
            if(!ReferenceEquals(token,pending)||token==null||token.Epoch!=epoch||!opening||!visible)return false;
            Need(firstDeadlineMilliseconds>=lastSample,"New opening never rewinds sampled clock domain");
            try
            {
                owner=new Model(0x703,200,0,5,stream,inputs.Zero400,Inputs.Zero400Sha256,
                    inputs.Drift,inputs.Constants,inputs.Fpcw,0);
                Remember(owner.View.CaptureSnapshot());
                RequestCalls=checked(RequestCalls+1);SuccessfulAttachments=checked(SuccessfulAttachments+1);
                completedSession=token;waitingForFirst603=false;
                active=true;opening=false;pending=null;nextDeadline=firstDeadlineMilliseconds;deadlineArmed=true;
                Publish(false);return true;
            }
            catch{DetachFault();throw;}
        }
    }
    // Presentation completion with NO weather request. No Model, snapshot,
    // provider State/Next access, request count or scheduler deadline is created.
    public bool CompleteResetWithoutRequest(OpenToken token)
    {
        lock(gate)
        {
            if(token==null||!ReferenceEquals(token,pending)||token.Epoch!=epoch||!opening||!visible||faulted)return false;
            Need(owner==null&&frame==null&&!active&&!deadlineArmed,"No-request completion requires the detached opening");
            try
            {
                completedSession=token;waitingForFirst603=true;opening=false;pending=null;
                CompletedNoRequestSessions=checked(CompletedNoRequestSessions+1);Publish(false);return true;
            }
            catch{DetachFault();throw;}
        }
    }
    // Capability only: the caller must separately qualify original case16,
    // low preset, sourceY136 and ORIGINAL Active0. Waiting/HasOwner is not that
    // predicate. An explicit caller-authorized first deadline avoids inventing
    // an animation delay or silently selecting a no-owner scheduler phase.
    public bool ApplyFirstSettled603(ulong expectedEpoch,ulong arrivalTicket,long firstAuthorizedDeadline)
    {
        lock(gate)
        {
            if(expectedEpoch!=epoch||!waitingForFirst603||hasFirstArrivalTicket||completedSession==null||
                completedSession.Epoch!=epoch||opening||!visible||faulted||owner!=null||active)return false;
            Need(firstAuthorizedDeadline>=0&&firstAuthorizedDeadline<=int.MaxValue-16&&firstAuthorizedDeadline>=lastSample,
                "Explicit finite non-rewinding first deadline required");
            // Claim once BEFORE any provider access. A fault never retries or
            // rewinds the process stream. The ticket has no clock semantics.
            hasFirstArrivalTicket=true;firstArrivalTicket=arrivalTicket;
            try
            {
                owner=new Model(0x603,200,0,5,stream,inputs.Zero400,Inputs.Zero400Sha256,
                    inputs.Drift,inputs.Constants,inputs.Fpcw,0);
                Remember(owner.View.CaptureSnapshot());
                RequestCalls=checked(RequestCalls+1);SuccessfulAttachments=checked(SuccessfulAttachments+1);
                waitingForFirst603=false;active=true;nextDeadline=firstAuthorizedDeadline;deadlineArmed=true;
                // Preserve desired presentation emission latched while waiting.
                Publish(false);return true;
            }
            catch{DetachFault();throw;}
        }
    }
    public Packet ApplyFixedRequest(int rawMode)
    {
        Need(rawMode==0x703||rawMode==0x603,"Only separately authorized fixed703/603 callbacks");
        lock(gate)
        {
            Need(active&&visible&&!faulted&&owner!=null,"Active Title owner required");
            try
            {
                Remember(owner.ApplyFixedTitleRequest(rawMode));RequestCalls=checked(RequestCalls+1);
                Publish(false);return current;
            }
            catch{DetachFault();throw;}
        }
    }
    public VisitResult Visit(ulong expectedEpoch,ulong serial,long sampledMilliseconds)
    {
        Need(sampledMilliseconds>=0&&sampledMilliseconds<=int.MaxValue-16,
            "Finite controlled non-wrap millisecond sample required");
        lock(gate)
        {
            Need(expectedEpoch==epoch,"Stale open-epoch ticket rejected before any provider operation");
            Need(!hasSerial||serial>=lastSerial,"Decreasing global visit ticket rejected");
            long before=nextDeadline;
            if(hasSerial&&serial==lastSerial)
                return new VisitResult("duplicate-global-serial",current,before,nextDeadline,serial,epoch,false);
            Need(active&&visible&&!faulted&&owner!=null&&deadlineArmed,"A live armed Title host is required");
            Need(sampledMilliseconds>=lastSample,"Controlled samples cannot decrease");
            // Claim the new serial before any model call. A failed call is not
            // retried and no shared provider is rewound or reseeded.
            hasSerial=true;lastSerial=serial;lastSample=sampledMilliseconds;
            if(sampledMilliseconds<nextDeadline)
                return new VisitResult("before-deadline",current,before,nextDeadline,serial,epoch,false);
            nextDeadline=checked(sampledMilliseconds+16); // PRE-update source fact; no catchup loop.
            try
            {
                AdvanceCalls=checked(AdvanceCalls+1);Remember(owner.AdvanceOneLogicalUpdate());Publish(true);
                return new VisitResult("one-deadline-admitted-update",current,before,nextDeadline,serial,epoch,true);
            }
            catch{DetachFault();throw;}
        }
    }
    public bool SetEmission(ulong expectedEpoch,bool value)
    {
        lock(gate)
        {
            if(expectedEpoch!=epoch||!visible||faulted||opening||completedSession==null||
                (!active&&!waitingForFirst603))return false;
            if(emitting==value)return true;
            emitting=value;Publish(false);return true; // No model/frame/provider access.
        }
    }
    public void SetMockOverlay(bool value)
    {lock(gate){overlay=value;}} // Ownership stays intact; no cadence inference.
    public bool RestartPresentation(ulong expectedEpoch)
    {
        lock(gate)
        {
            if(expectedEpoch!=epoch)return false;
            Detach(false);return true;
        }
    }
    public void Hidden(){lock(gate)Detach(false);}
    public void ExitedTree(){lock(gate)Detach(false);}
    private void Detach(bool error)
    {
        if(owner==null&&!opening&&!visible&&faulted==error)return; // Idempotent central invalidation.
        epoch=checked(epoch+1);owner=null;frame=null;projected=Array.Empty<Descriptor>();pending=null;
        completedSession=null;waitingForFirst603=false;hasFirstArrivalTicket=false;firstArrivalTicket=0;
        active=false;visible=false;emitting=false;opening=false;deadlineArmed=false;faulted=error;
        Publish(false);
    }
    private void DetachFault(){Detach(true);}
    private static void Need(bool condition,string message)
    {if(!condition)throw new ArgumentException(message);}
}
