// SOURCE ONLY: private V3 lazy-Ending0 composition, UNCOMPILED/UNEXECUTED.
// Literal V2 donor 1041a4202385d70c224b3700e59531d0bebe6821949cceb30267dacd8a8135dd.
// Root-attributed controlled empty/64-update facts; no actual outcome read.
// No Godot/engine hook, natural clock/wait policy, index2 or lifecycle activation.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Model=SpecialMode3Mask0StreamingCandidateV4_20261020;
using Inputs=SpecialMode3Mask0ConstructionInputsCandidateV2_20261020;
using Geometry=SpecialMode3Mask0GeometryCandidateV1;

public sealed class SpecialMode3Mask0CpuControllerCandidateV3_20261020
{
    public const string FrozenModelSha256="07654305d397503bf7bde7e9f841eb660a11b033c072634cb7e2dc6ab7e7ac80";
    public const string FrozenInputsSha256="78f4628f816f215256567004ad5cde5aa7e7cc8b4441e2f96de2eea4fe7cc48c";
    public const string FrozenGeometrySha256="0bba03443c1823597b8c4e5b5563550a6209c9d725df46fa4933d16951628c01";

    // Neutral descriptor partition only: these values are NOT target/layer or
    // original primary/secondary mappings and cause no draw or target selection.
    public readonly record struct Descriptor(int Slot,Geometry.Draw Geometry,int NeutralPriority);

    public sealed class Packet
    {
        public ulong Generation { get; }
        public bool HasLogicalVisit { get; }
        public ulong LogicalVisitSerial { get; }
        public bool HasOwner { get; }
        public bool Faulted { get; }
        public bool ModelAdvancedForPacket { get; }
        public uint Tick { get; }
        public ulong OwnerUpdateNumber { get; }
        public IReadOnlyList<Descriptor> Descriptors { get; }
        public bool RenderingOrOriginalContextMappingAccepted=>false;
        public bool ClockOrOriginalLifecycleAccepted=>false;
        private readonly Descriptor[] descriptors;
        internal Packet(ulong generation,bool hasVisit,ulong visit,bool hasOwner,
            bool faulted,bool advanced,uint tick,ulong updates,Descriptor[] values)
        {
            Generation=generation;HasLogicalVisit=hasVisit;LogicalVisitSerial=visit;
            HasOwner=hasOwner;Faulted=faulted;ModelAdvancedForPacket=advanced;
            Tick=tick;OwnerUpdateNumber=updates;
            descriptors=(Descriptor[])values.Clone();
            Descriptors=new ReadOnlyCollection<Descriptor>(descriptors);
        }
        public Descriptor[] CopyDescriptors()=>(Descriptor[])descriptors.Clone();
    }

    private readonly object gate=new object();
    private readonly Model.ICrtStream sharedStream;
    private readonly Inputs prepared;
    private Model owner;
    private Packet current;
    private ulong generation,lastVisit;
    private bool hasVisit,faulted;
    private bool endingRequested;

    public SpecialMode3Mask0CpuControllerCandidateV3_20261020(Model.ICrtStream stream)
    {
        Need(stream!=null,"An existing direct shared stream is required");
        // Mathematical generation/hash validation happens before any owner or
        // stream operation. A mismatch refuses; no fallback/patched table.
        prepared=Inputs.CreateValidated();
        sharedStream=stream;current=Empty(false);
    }
    public SpecialMode3Mask0CpuControllerCandidateV3_20261020(
        Func<int> next,Func<uint> readState)
        :this(new Model.DirectCrtBridge(next,readState)) { }

    // Packet readers never touch owner, stream, frame, geometry or visit state.
    public Packet CurrentPacket { get {lock(gate)return current;} }
    public bool EndingRequested { get {lock(gate)return endingRequested;} }
    public bool OriginalEnding0OrNaturalWaitAccepted=>false;

    // Qualification only: immutable frame/copy getters, no owner/Step/stream
    // authority escapes. Render consumers still receive CurrentPacket only.
    internal Model.StateFrame CaptureOwnerStateForQualification()
    {
        lock(gate)return LiveEndingFrame();
    }
    private Model.StateFrame LiveEndingFrame()
    {
        Need(!faulted&&owner!=null,"Live nonfaulted index0 owner required");
        Model.StateFrame frame=owner.View.CaptureSnapshot();
        Need(frame.Index==0,"Ending0 proposal only supports live index0");
        return frame;
    }

    // Root-attributed request0 writes count0/Ending1. It does not immediately
    // republish geometry, stop the owner, draw, clear or call CRT Next.
    public Packet RequestEnding0()
    {
        lock(gate)
        {
            _=LiveEndingFrame();
            if(endingRequested)return current;
            try{owner.SetCount(0);endingRequested=true;return current;}
            catch{DetachFaulted();throw;}
        }
    }
    // Check ONLY the physical0..<Population active-word prefix, matching the
    // attributed original helper. Do not substitute all400 ActiveIndices.
    // Host chooses polling/Step cadence; this API establishes no natural wait.
    public bool PollEnding0()
    {
        lock(gate)
        {
            Model.StateFrame frame=LiveEndingFrame();
            if(!endingRequested)return false;
            byte[] raw=frame.Particle400Raw;
            Need(raw.Length==16000&&frame.Population>=0&&frame.Population<=400,
                "Bounded physical active-word prefix");
            for(int slot=0;slot<frame.Population;slot++)
                if((raw[slot*40]|raw[slot*40+1]<<8)!=0)return false;
            // Existing managed Clear publishes empty and retires this owner;
            // this does not implement original descriptor/resource releases.
            _=Clear();return true;
        }
    }


    private Packet Empty(bool hasOwner)=>new Packet(generation,hasVisit,lastVisit,
        hasOwner,faulted,false,0,0,Array.Empty<Descriptor>());
    private static void PreflightConstructor(int rawMode,int count,int turbulence,int group,int index)
    {
        Need(rawMode==3||rawMode==259,"Only raw3/259, effective mask0");
        Need(count>=0&&count<=400,"Constructor count0..400 only");
        Need(turbulence==0,"Constructor turbulence0 only");
        Need(group==2,"Constructor group2 only");
        Need(index==0,"Constructor index0 only; index2/legacy-index1999 unsupported");
    }

    public Packet Replace(int rawMode,int count,int speedX,int speedY,
        int turbulence=0,int group=2,int index=0)
    {
        lock(gate)
        {
            PreflightConstructor(rawMode,count,turbulence,group,index);
            ulong nextGeneration=checked(generation+1);
            // Prepare all defensive buffers before touching an old owner or
            // constructing a new one. Model construction may read State only;
            // no seed/copy/writeback/Next is supplied by this controller.
            byte[] zero=prepared.Zero400,drift=prepared.Drift;
            IReadOnlyDictionary<int,byte[]> constants=prepared.Constants;
            Model replacement=new Model(rawMode,count,speedX,speedY,sharedStream,
                zero,Inputs.Zero400Sha256,drift,constants,prepared.Fpcw,turbulence);
            // If validation/new construction throws, the prior owner and packet
            // remain current. There is no rollback of the external provider.
            if(owner!=null)owner.Stop();
            owner=replacement;generation=nextGeneration;faulted=false;endingRequested=false;
            current=Empty(true);return current;
        }
    }

    private readonly record struct Request(int Id,int X,int Y,int Count,int Group,int Index,int Turbulence);
    private static Request PreflightRequest(int id,IReadOnlyList<int> arguments)
    {
        Need(arguments!=null,"Whole integer request required");
        Need(id==174||id==230,"Only whole request174 or230");
        int expected=id==174?5:6;
        Need(arguments.Count==expected,"Exact whole request argument count");
        int[] a=new int[expected];for(int i=0;i<expected;i++)a[i]=arguments[i];
        int turbulence=id==174?0:a[5];
        Need(turbulence==-1000||turbulence==0,"Only ignored/zero turbulence");
        Need(a[3]==-1000||a[3]==2,"Only ignored/group2");
        Need(a[4]==-1000||a[4]==0,"Only ignored/index0; index2/legacy-index1999 unsupported");
        // Count accepts EVERY signed integer except the ignore sentinel, with
        // model setter clamp0..400. Count1999 is400, not legacy index1999.
        return new Request(id,a[0],a[1],a[2],a[3],a[4],turbulence);
    }
    public void ApplyWholeRequest(int id,IReadOnlyList<int> arguments)
    {
        // Unsupported WHOLE requests refuse before ANY model mutation, State
        // getter, RNG operation or partial setter application.
        Request request=PreflightRequest(id,arguments);
        lock(gate)
        {
            Need(!faulted&&owner!=null,"Live nonfaulted owner required");
            try
            {
                // Root-attributed exact original wrapper forwarding order.
                // Each model setter preserves ignore-1000 independently.
                owner.SetSpeedX(request.X);owner.SetSpeedY(request.Y);
                owner.SetTurbulence(request.Turbulence);owner.SetCount(request.Count);
                owner.SetDrawGroup(request.Group);owner.SetIndex(request.Index);
                // No geometry republish. Targets affect the NEXT explicit visit;
                // duplicate visits retain the same packet in this generation.
            }
            catch
            {
                DetachFaulted();throw;
            }
        }
    }

    public Packet Step(ulong logicalVisitSerial)
    {
        lock(gate)
        {
            Need(!hasVisit||logicalVisitSerial>=lastVisit,"Visit serial cannot decrease");
            if(hasVisit&&logicalVisitSerial==lastVisit)return current;
            Need(!faulted,"Faulted controller requires Clear/Replace before a new visit");
            // Claim the serial BEFORE advance. A partial failure cannot rerun
            // this owner/update or rewind/reseed a shared provider.
            hasVisit=true;lastVisit=logicalVisitSerial;
            if(owner==null){current=Empty(false);return current;}
            try
            {
                Model.StateFrame frame=owner.AdvanceOneLogicalUpdate();
                current=Project(frame);return current;
            }
            catch
            {
                DetachFaulted();throw;
            }
        }
    }

    private Packet Project(Model.StateFrame frame)
    {
        Need((frame.RawMode==3||frame.RawMode==259)&&frame.CurrentTurbulence==0&&
             frame.TargetTurbulence==0&&frame.DrawGroup==2&&frame.Index==0,
             "Only fixed mask0/turbulence0/group2/index0 descriptor projection");
        byte[] raw=frame.Particle400Raw;
        Need(raw.Length==400*40,"Full bounded400-record source snapshot");
        var slots=frame.ProspectiveWalkSurvivorIndices;
        Need(slots.Count<=400,"Bounded actual walk-survivor projection");
        var values=new Descriptor[slots.Count];bool[] seen=new bool[400];
        for(int n=0;n<slots.Count;n++)
        {
            int slot=slots[n];
            Need(slot>=0&&slot<400&&!seen[slot],"Unique bounded actual visited slot");
            seen[slot]=true;
            // Preserve actual walk order. Never substitute all active records,
            // a packed prefix, layer quotas, sorting or a second simulation.
            Geometry.Draw draw=Geometry.Decode(raw.AsSpan(slot*40,40));
            int neutralPriority=draw.Depth>=248&&draw.Depth<=255?1:10;
            values[n]=new Descriptor(slot,draw,neutralPriority);
        }
        return new Packet(generation,hasVisit,lastVisit,true,false,true,
            frame.Tick,frame.UpdateNumber,values);
    }

    private void DetachFaulted()
    {
        if(owner!=null)owner.Stop();
        owner=null;faulted=true;endingRequested=false;current=Empty(false);
    }
    public Packet Clear()
    {
        lock(gate)
        {
            ulong nextGeneration=checked(generation+1);
            if(owner!=null)owner.Stop();
            owner=null;generation=nextGeneration;faulted=false;endingRequested=false;
            // Global visit memo is NOT reset. Duplicate Step after Clear or
            // Replace returns THIS new empty generation without State/Next.
            current=Empty(false);return current;
        }
    }
    private static void Need(bool condition,string message)
    {if(!condition)throw new InvalidOperationException(message);}
}
