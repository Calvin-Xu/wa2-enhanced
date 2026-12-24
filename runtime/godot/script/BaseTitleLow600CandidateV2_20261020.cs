// SPDX-License-Identifier: MIT
// SOURCE ONLY, UNCOMPILED/UNEXECUTED isolated Base Title low600 proposal.
// Exact arithmetic/update donor: Special V4,37106/SHA256
// 07654305d397503bf7bde7e9f841eb660a11b033c072634cb7e2dc6ab7e7ac80.
// Fixed requests raw0x703/0x603/count200/speeds0,5/turbulence0/group1/index1,
// injected current stream/FPCW037f. No private original outcomes are inputs.
// Low600 reset chronology follows native_title_mode3.gdshader and its source
// provenance; copied Special motion/rounding remains an untested Base hypothesis.
// Only the two fixed requests below are proposed; no renderer, clock, Godot,
// original execution or activation. Root-attributed semantic contract only.
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Security.Cryptography;

public sealed class BaseTitleLow600CandidateV2_20261020
{
    public const string DonorSha256="07654305d397503bf7bde7e9f841eb660a11b033c072634cb7e2dc6ab7e7ac80";
    public const string DriftSha256="14263a2bfb2bc3dd1906e46baeebfeacb34ba005d3de661381ab8750629e0588";
    public const string Zero400Sha256="f85f2c34eb2843d2aa5951ee6e8e76985655b2e3ae2cbdd76bdfd654ecf19997";
    public const int RecordBytes=40,ArrayRecords=400;
    public const int ResetEventBound=721,RetirementEventBound=400;
    public int RawMode=>rawMode;
    public int TargetCount=>ReadPublishedFrame().TargetCount;
    public int TargetSpeedX=>ReadPublishedFrame().TargetSpeedX;
    public int TargetSpeedY=>ReadPublishedFrame().TargetSpeedY;
    public int ProposedAdmissionPeriod=>ReadPublishedFrame().ProposedAdmissionPeriod;
    public int MaxResetEventsPerUpdate=>ResetEventBound;
    public bool AdmissionPeriodAccepted=>false;
    public bool CommandsSharedStreamOrRetirementAccepted=>false;

    // Direct narrow bridge for a future host binding:
    // new DirectCrtBridge(nativeWeatherRandom.Next,()=>nativeWeatherRandom.State).
    // No state copy, State setter, writeback, seed or reseed method exists.
    public interface ICrtStream
    {
        uint State { get; }
        int Next();
    }
    public sealed class DirectCrtBridge : ICrtStream
    {
        private readonly Func<int> next;
        private readonly Func<uint> readState;
        public DirectCrtBridge(Func<int> next,Func<uint> readState)
        {
            Need(next!=null&&readState!=null,"Direct shared stream delegates required");
            this.next=next;this.readState=readState;
        }
        public uint State=>readState();
        public int Next()=>next();
    }
    // Deterministic standalone default for future isolated comparisons only.
    // Creation may seed a NEW stream; an existing injected stream is never seeded.
    public sealed class DeterministicCrtStream : ICrtStream
    {
        public uint State { get; private set; }
        public DeterministicCrtStream(uint seed){State=seed;}
        public int Next()
        {
            State=unchecked(State*0x343fdu+0x269ec3u);
            return (int)((State>>16)&0x7fffu);
        }
    }

    public interface IReadOnlyState
    {
        StateFrame CaptureSnapshot();
    }
    private sealed class ReadOnlyState : IReadOnlyState
    {
        private readonly BaseTitleLow600CandidateV2_20261020 owner;
        public ReadOnlyState(BaseTitleLow600CandidateV2_20261020 value){owner=value;}
        public StateFrame CaptureSnapshot()=>owner.ReadPublishedFrame();
    }
    public sealed class ResetEvent
    {
        public int OrdinalWithinUpdate { get; }
        public ulong CumulativeOrdinal { get; }
        public string Kind { get; }
        public uint Tick { get; }
        public ulong UpdateNumber { get; }
        public int Index { get; }
        public bool InitialField { get; }
        private readonly byte[] beforeRaw40,afterRaw40;
        public byte[] BeforeRaw40=>(byte[])beforeRaw40.Clone();
        public byte[] AfterRaw40=>(byte[])afterRaw40.Clone();
        public uint CrtStateBefore { get; }
        public uint CrtStateAfter { get; }
        public ulong CrtBefore { get; }
        public ulong CrtAfter { get; }
        public int CrtCalls=>checked((int)(CrtAfter-CrtBefore));
        internal ResetEvent(int ordinal,ulong cumulative,string kind,uint tick,ulong update,int index,bool initial,
            byte[] before,byte[] after,uint stateBefore,uint stateAfter,ulong callsBefore,ulong callsAfter)
        {
            OrdinalWithinUpdate=ordinal;CumulativeOrdinal=cumulative;Kind=kind;Tick=tick;UpdateNumber=update;
            Index=index;InitialField=initial;beforeRaw40=(byte[])before.Clone();afterRaw40=(byte[])after.Clone();
            CrtStateBefore=stateBefore;CrtStateAfter=stateAfter;CrtBefore=callsBefore;CrtAfter=callsAfter;
        }
    }
    public sealed class RetirementEvent
    {
        public int OrdinalWithinUpdate { get; }
        public ulong CumulativeOrdinal { get; }
        public uint Tick { get; }
        public ulong UpdateNumber { get; }
        public int Index { get; }
        public int TargetCount { get; }
        public int PopulationBefore { get; }
        public int PopulationAfter { get; }
        public uint StreamStateBefore { get; }
        public uint StreamStateAfter { get; }
        public ulong OwnerCallsBefore { get; }
        public ulong OwnerCallsAfter { get; }
        private readonly byte[] beforeRaw40,afterRaw40;
        public byte[] BeforeRaw40=>(byte[])beforeRaw40.Clone();
        public byte[] AfterRaw40=>(byte[])afterRaw40.Clone();
        internal RetirementEvent(int ordinal,ulong cumulative,uint tick,ulong update,
            int index,int count,int beforePopulation,int afterPopulation,byte[] before,
            byte[] after,uint stateBefore,uint stateAfter,ulong callsBefore,ulong callsAfter)
        {
            Need(index>=count&&beforePopulation>0&&afterPopulation==beforePopulation-1,
                "Prospective retirement count/slot identity");
            Need(before.Length==40&&after.Length==40&&U16(before,0)==1&&U16(after,0)==0,
                "Retirement clears active word");
            for(int i=2;i<40;i++)Need(before[i]==after[i],"Retirement preserves remaining38 bytes");
            Need(callsBefore==callsAfter,"Retirement issues no owner CRT Next");
            OrdinalWithinUpdate=ordinal;CumulativeOrdinal=cumulative;Tick=tick;UpdateNumber=update;
            Index=index;TargetCount=count;PopulationBefore=beforePopulation;PopulationAfter=afterPopulation;
            StreamStateBefore=stateBefore;StreamStateAfter=stateAfter;
            OwnerCallsBefore=callsBefore;OwnerCallsAfter=callsAfter;
            beforeRaw40=(byte[])before.Clone();afterRaw40=(byte[])after.Clone();
        }
    }
    public sealed class StateFrame
    {
        public string Schema=>"wa2.private-base-title-low600-candidate-v2-frame.v1";
        public int Active=>1;
        public int Mode=>RawMode&255;
        public int Mask=>RawMode&0xe00;
        public int Ending=>0;
        public uint Tick { get; }
        public ulong UpdateNumber { get; }
        public int Population { get; }
        private readonly byte[] particle400Raw;
        public byte[] Particle400Raw=>(byte[])particle400Raw.Clone();
        public string Particle400Sha256 { get; }
        // Prefix through Population, NOT an assertion that it is a packed active prefix.
        public string PopulationPrefixSha256 { get; }
        public IReadOnlyList<int> ActiveIndices { get; }
        public int ActiveSlotCount=>ActiveIndices.Count;
        public IReadOnlyList<int> ProspectiveWalkSurvivorIndices { get; }
        public uint CrtState { get; }
        public ulong OwnerCrtCalls { get; }
        public string CrtCallScope=>"Calls issued by this owner only; foreign stream use is not counted";
        public ulong CumulativeResets { get; }
        public ulong CumulativeRetirements { get; }
        public IReadOnlyList<ResetEvent> ResetEvents { get; }
        public IReadOnlyList<RetirementEvent> RetirementEvents { get; }
        public int RightWraps { get; }
        public int LeftWraps { get; }
        public int RawMode { get; }
        public int InitialPopulationFlag { get; }
        public int TargetCount { get; }
        public int TargetSpeedX { get; }
        public int TargetSpeedY { get; }
        public uint CurrentSpeedXBits { get; }
        public uint CurrentSpeedYBits { get; }
        public int CurrentTurbulence { get; }
        public int TargetTurbulence { get; }
        public int DrawGroup { get; }
        public int Index { get; }
        public int ProposedAdmissionPeriod { get; }
        public bool AdmissionPeriodAccepted=>false;
        public bool CommandsSharedStreamOrRetirementAccepted=>false;
        public bool NumericalAcceptance=>false;
        public bool RuntimeRenderingOrCadenceAcceptance=>false;
        internal StateFrame(uint tick,ulong update,int population,byte[] state,uint crtState,
            ulong calls,ulong cumulativeResets,ulong cumulativeRetirements,
            List<ResetEvent> events,List<RetirementEvent> retirements,List<int> survivors,
            int right,int left,int rawMode,int initialPopulationFlag,int count,int targetX,int targetY,
            uint currentXBits,uint currentYBits,int turbulence,int targetTurbulence,
            int group,int index,int period)
        {
            Need(population>=0&&population<=ArrayRecords,"Bounded sparse Population loop bound");
            RawMode=rawMode;InitialPopulationFlag=initialPopulationFlag;TargetCount=count;TargetSpeedX=targetX;TargetSpeedY=targetY;
            CurrentSpeedXBits=currentXBits;CurrentSpeedYBits=currentYBits;
            CurrentTurbulence=turbulence;TargetTurbulence=targetTurbulence;DrawGroup=group;Index=index;
            ProposedAdmissionPeriod=period;Tick=tick;UpdateNumber=update;Population=population;
            particle400Raw=(byte[])state.Clone();Particle400Sha256=Hash(particle400Raw);
            PopulationPrefixSha256=Hash(Slice(particle400Raw,0,population*RecordBytes));
            var active=new List<int>();
            for(int i=0;i<ArrayRecords;i++)
            {
                ushort word=U16(particle400Raw,i*RecordBytes);
                Need(word==0||word==1,"Zero/one active-word domain, no packed-prefix requirement");
                if(word!=0)active.Add(i);
            }
            ActiveIndices=active.AsReadOnly();
            ProspectiveWalkSurvivorIndices=new List<int>(survivors).AsReadOnly();
            CrtState=crtState;OwnerCrtCalls=calls;CumulativeResets=cumulativeResets;
            CumulativeRetirements=cumulativeRetirements;
            ResetEvents=new List<ResetEvent>(events).AsReadOnly();
            RetirementEvents=new List<RetirementEvent>(retirements).AsReadOnly();
            RightWraps=right;LeftWraps=left;
        }
    }

    // Reduced exact rational. Denominator is positive; zero is always 0/1.
    // Bounds are enforced at the binary arithmetic boundary, not approximated.
    private readonly struct Q : IComparable<Q>
    {
        public readonly BigInteger N, D;
        public Q(BigInteger numerator, BigInteger denominator)
        {
            Need(!denominator.IsZero,"Nonzero rational denominator");
            if(denominator.Sign<0){numerator=-numerator;denominator=-denominator;}
            if(numerator.IsZero){N=BigInteger.Zero;D=BigInteger.One;return;}
            if(denominator.IsOne){N=numerator;D=BigInteger.One;return;}
            if(BigInteger.IsPow2(denominator))
            {
                // For a positive2^k denominator, gcd is exactly the shared
                // power of two. Preserve the reduced signed rational without
                // a general GCD or large division. Chunking retains arbitrary
                // BigInteger shift counts as well as the bounded runtime domain.
                BigInteger shared=BigInteger.Min(BigInteger.TrailingZeroCount(BigInteger.Abs(numerator)),
                    denominator.GetBitLength()-1);
                while(shared>0)
                {
                    int shift=(int)BigInteger.Min(shared,int.MaxValue);
                    numerator>>=shift;denominator>>=shift;shared-=shift;
                }
                N=numerator;D=denominator;return;
            }
            var gcd=BigInteger.GreatestCommonDivisor(BigInteger.Abs(numerator),denominator);
            N=numerator/gcd;D=denominator/gcd;
        }
        public Q(BigInteger integer):this(integer,BigInteger.One) { }
        public static implicit operator Q(int value) => new Q(value);
        public static Q operator +(Q a,Q b)=>a.D==b.D?new Q(a.N+b.N,a.D):new Q(a.N*b.D+b.N*a.D,a.D*b.D);
        public static Q operator -(Q a,Q b)=>a.D==b.D?new Q(a.N-b.N,a.D):new Q(a.N*b.D-b.N*a.D,a.D*b.D);
        public static Q operator -(Q a)=>new Q(-a.N,a.D);
        public static Q operator *(Q a,Q b)=>new Q(a.N*b.N,a.D*b.D);
        public static Q operator /(Q a,Q b)=>new Q(a.N*b.D,a.D*b.N);
        public int CompareTo(Q b)=>D==b.D?N.CompareTo(b.N):(N*b.D).CompareTo(b.N*D);
        public static bool operator <(Q a,Q b)=>a.CompareTo(b)<0;
        public static bool operator >(Q a,Q b)=>a.CompareTo(b)>0;
        public static bool operator <=(Q a,Q b)=>a.CompareTo(b)<=0;
        public static bool operator >=(Q a,Q b)=>a.CompareTo(b)>=0;
        public static bool operator ==(Q a,Q b)=>a.N==b.N&&a.D==b.D;
        public static bool operator !=(Q a,Q b)=>!(a==b);
        public override bool Equals(object other)=>other is Q q&&this==q;
        public override int GetHashCode()=>HashCode.Combine(N,D);
    }

    private static void Need(bool condition,string message)
    {
        if(!condition)throw new ArgumentException(message);
    }
    private static string Hash(byte[] value)=>Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
    private static byte[] Slice(byte[] source,int offset,int length)
    {
        var result=new byte[length];Buffer.BlockCopy(source,offset,result,0,length);return result;
    }
    private static bool AllZero(byte[] raw,int start=0)
    {
        for(int i=start;i<raw.Length;i++)if(raw[i]!=0)return false;
        return true;
    }
    private static ushort U16(byte[] raw,int offset)=>(ushort)(raw[offset]|raw[offset+1]<<8);
    private static short I16(byte[] raw,int offset)=>unchecked((short)U16(raw,offset));
    private static void Put16(byte[] raw,int offset,int value)
    {
        raw[offset]=unchecked((byte)value);raw[offset+1]=unchecked((byte)(value>>8));
    }
    private static void Put32(byte[] raw,int offset,uint value)
    {
        for(int i=0;i<4;i++)raw[offset+i]=unchecked((byte)(value>>(8*i)));
    }
    private static Q Pow2(int exponent)=>exponent>=0
        ?new Q(BigInteger.One<<exponent):new Q(BigInteger.One,BigInteger.One<<-exponent);
    private static Q Abs(Q value)=>value.N.Sign<0?-value:value;
    private static int Exponent(Q positive)
    {
        Need(positive>0,"Positive rational exponent");
        long difference=positive.N.GetBitLength()-positive.D.GetBitLength();
        Need(difference>=int.MinValue&&difference<=int.MaxValue,"Bounded exponent representation");
        int exponent=(int)difference;
        if(positive<Pow2(exponent))exponent--;
        return exponent;
    }

    // Precision53 is only for the cited Python reset helper's binary64 steps.
    // Motion uses precision64; Store32 independently rounds to precision24.
    private static Q RoundBinary(Q value,int precision)
    {
        Need(precision==24||precision==53||precision==64,"Explicit finite precision");
        if(value.N.IsZero)return new Q(0);
        int sign=value.N.Sign;
        Q magnitude=Abs(value);
        int exponent=Exponent(magnitude);
        Need(exponent>=-512&&exponent<=512,"Bounded normal intermediate exponent");
        // A dyadic already fitting this precision is unchanged by RN-even.
        // Keep the existing exponent/domain guard before this exact shortcut.
        // Integer powers of two can have a large numerator but one significant bit.
        if(BigInteger.IsPow2(magnitude.D)&&
            magnitude.N.GetBitLength()-BigInteger.TrailingZeroCount(magnitude.N)<=precision)
            return value;
        Q quantum=Pow2(exponent-precision+1);
        Q scaled=magnitude/quantum;
        BigInteger integer=BigInteger.DivRem(scaled.N,scaled.D,out var remainder);
        BigInteger twice=remainder*2;
        if(twice>scaled.D||(twice==scaled.D&&!integer.IsEven))integer++;
        return new Q(sign*integer)*quantum;
    }
    private static Q Decode(byte[] raw,int precision,int exponentBits,int bias)
    {
        int width=precision==24?4:8;
        Need(raw!=null&&raw.Length==width,"Explicit IEEE operand width");
        Need((precision==24&&exponentBits==8&&bias==127)||
             (precision==53&&exponentBits==11&&bias==1023),"Fixed IEEE encoding");
        BigInteger bits=new BigInteger(raw,isUnsigned:true,isBigEndian:false);
        int fractionBits=precision-1;
        BigInteger sign=bits>>(fractionBits+exponentBits);
        int exponent=(int)((bits>>fractionBits)&((BigInteger.One<<exponentBits)-1));
        BigInteger trailing=bits&((BigInteger.One<<fractionBits)-1);
        Need(exponent!=(1<<exponentBits)-1,"No NaN/infinite input");
        if(exponent==0)
        {
            Need(trailing.IsZero&&sign.IsZero,"No subnormal/negative-zero input");
            return new Q(0);
        }
        Q value=new Q((BigInteger.One<<fractionBits)+trailing)*Pow2(exponent-bias-fractionBits);
        return sign.IsZero?value:-value;
    }
    private static Q F32(byte[] raw)=>Decode(raw,24,8,127);
    private static byte[] Store32(Q value)
    {
        Q rounded=RoundBinary(value,24);
        if(rounded.N.IsZero)return new byte[4];
        int exponent=Exponent(Abs(rounded));
        Need(exponent>=-126&&exponent<=127,"No binary32 subnormal/overflow result");
        Q significand=Abs(rounded)/Pow2(exponent-23);
        Need(significand.D.IsOne,"Exact rounded binary32 significand");
        BigInteger integer=significand.N;
        Need(integer>=(BigInteger.One<<23)&&integer<(BigInteger.One<<24),"Normalized binary32 significand");
        uint bits=(rounded.N.Sign<0?1u<<31:0u)|((uint)(exponent+127)<<23)|
            (uint)(integer-(BigInteger.One<<23));
        var raw=new byte[4];Put32(raw,0,bits);return raw;
    }
    private static Q Stored32(Q value)=>F32(Store32(value));
    private static void PutFloat(byte[] raw,int offset,Q value)=>Buffer.BlockCopy(Store32(value),0,raw,offset,4);
    private static Q Q64(Q value)=>RoundBinary(value,64);
    private static Q Q53(Q value)=>RoundBinary(value,53);

    private sealed class Context
    {
        public readonly short[] Drift;
        public readonly Q Inv4096, Div10, Div40, Height720;
        public Q SpeedX,SpeedY;
        public Context(byte[] driftRaw,IReadOnlyDictionary<string,byte[]> constants,
            int currentSpeedX,int currentSpeedY,ushort fpcw)
        {
            Need(fpcw==0x037f,"Explicit controlled precision64/RN FPCW037f");
            Need(driftRaw!=null&&driftRaw.Length==512,"Exactly256 packed little-endian int16 drift values");
            byte[] drift=(byte[])driftRaw.Clone();
            Need(Hash(drift)==DriftSha256,"Root-declared measured drift identity");
            Drift=new short[256];for(int i=0;i<256;i++)Drift[i]=I16(drift,2*i);
            Need(constants!=null&&constants.Count==4,"Exactly four semantic typed operands; no Base address claim");
            string[] roles={"Inv4096F64","Div10F64","Div40F64","Height720F32"};
            Q[] expected={new Q(1,4096),new Q(10),new Q(40),new Q(720)};
            var decoded=new Q[4];
            for(int i=0;i<4;i++)
            {
                Need(constants.TryGetValue(roles[i],out var supplied)&&supplied!=null,"Required semantic typed operand role");
                byte[] raw=(byte[])supplied.Clone();int width=i==3?4:8;
                Need(raw.Length==width,"Explicit operand width");
                decoded[i]=i==3?F32(raw):Decode(raw,53,11,1023);
                Need(decoded[i]==expected[i],"Fixed mathematical operand value required; Base comparison remains open");
            }
            Inv4096=decoded[0];Div10=decoded[1];Div40=decoded[2];Height720=decoded[3];
            // Constructor integer current speeds use an explicit RN-even32 store;
            // approach is separate in Common; exceptional float domains refuse.
            SpeedX=Stored32(new Q(currentSpeedX));SpeedY=Stored32(new Q(currentSpeedY));
        }
        // Root-attributed common407583..407680: target FILD/FST32 first,
        // changed current FST32/reload, then clamp overshoot to target RN32.
        private static Q ApproachOne(Q current,Q target)
        {
            if(current<target)
            {
                Q changed=Stored32(Q64(current+1));
                return changed>target?target:changed;
            }
            if(current>target)
            {
                Q changed=Stored32(Q64(current-1));
                return changed<target?target:changed;
            }
            return current;
        }
        public void Approach(int targetX,int targetY)
        {
            SpeedX=ApproachOne(SpeedX,Stored32(new Q(targetX)));
            SpeedY=ApproachOne(SpeedY,Stored32(new Q(targetY)));
        }
    }
    private sealed class Fields
    {
        public short Depth;
        public ushort Phase;
        public readonly Dictionary<int,Q> Values=new Dictionary<int,Q>();
    }
    private static Fields Record(byte[] raw,bool fresh)
    {
        Need(raw!=null&&raw.Length==RecordBytes,"Full40-byte record");
        Need(U16(raw,0)==1,"Selected active slot word exactly1");
        var result=new Fields{Depth=I16(raw,2),Phase=U16(raw,8)};
        Need(result.Depth>=0&&result.Depth<=255&&(!fresh||result.Phase<=255),"Fixed depth and unsigned16 phase; fresh phase0..255");
        Need(U16(raw,4)==256&&U16(raw,6)==0,"Fixed mode3 words+4/+6");
        foreach(int offset in new[]{12,16,20,24,28,32,36})result.Values[offset]=F32(Slice(raw,offset,4));
        Need(result.Values[20]==result.Depth,"Depth32 equals signed depth word");
        // Negative constructor Y speed can move above the authored4096 window
        // indefinitely. Coordinates/anchors retain Decode's finite-normal/+zero
        // checks without an arbitrary geometric cutoff. IEEE exceptional states
        // remain explicitly unsupported rather than normalized or clamped.
        foreach(int offset in new[]{24,28})Need(result.Values[offset]>=new Q(1,2)&&result.Values[offset]<=32,"Positive bounded MASK0 velocity inputs");
        if(fresh)
            Need(result.Values[12]==result.Values[32]&&result.Values[16]==result.Values[36],"Fresh reset coordinate/anchor mirrors");
        return result;
    }

    private sealed class Runner
    {
        private readonly ICrtStream stream;
        public uint State=>stream.State;
        public ulong Calls;
        public readonly List<ResetEvent> Events=new List<ResetEvent>();
        public readonly int MaxEvents;
        public uint CurrentTick;
        public ulong CurrentUpdate;
        public ulong ResetOrdinal;
        public Runner(ICrtStream stream,int maxEvents){Need(stream!=null,"Injected or new standalone stream required");this.stream=stream;MaxEvents=maxEvents;}
        public void BeginUpdate(uint tick,ulong update)
        {
            Events.Clear();CurrentTick=tick;CurrentUpdate=update;
        }
        private int Draw()
        {
            int value=stream.Next();Calls=checked(Calls+1);
            Need(value>=0&&value<=32767,"Direct stream Next must return15-bit CRT value");
            return value;
        }
        private static Q Fractional(int randomValue,int denominatorBound)
        {
            int remainder=randomValue%denominatorBound;
            // Python remainder/100.0 and +1.0 are separate binary64 operations.
            Q stored=Stored32(Q53(Q53(new Q(remainder)/100)+1));
            return Stored32(Q53(stored*new Q(1,2)));
        }
        public byte[] Reset(byte[] before,string kind,uint tick,int index,bool initialField)
        {
            Need(before!=null&&before.Length==RecordBytes,"Full40-byte pre-reset record");
            Need((kind=="initial_fill"||kind=="scheduled_birth"||kind=="vertical_recycle")&&
                initialField==(kind=="initial_fill"),"Fixed source reset origin and initial-field flag");
            Need(index>=0&&index<ArrayRecords&&tick==CurrentTick&&CurrentUpdate>0,"Current streaming-update reset slot identity");
            Need(Events.Count<MaxEvents,"Bounded current-update reset event count");
            uint stateBefore=State;ulong callsBefore=Calls;
            int selector=Draw()%32,depth;Q vx,vy;
            if(selector==0)
            {
                depth=Draw()%16;
                // Preserve both random draws and stores even though overwritten.
                vx=Fractional(Draw(),(64-depth)*100);vy=Fractional(Draw(),(64-depth)*100);
                vx=Stored32(Draw()%8+10);vy=Stored32(Draw()%8+10);
                // Fixed low600: bit200 replaces the large branch with medium.
                // Its three draws occur before bit400 forces the small branch.
                depth=Draw()%48+192;vx=Stored32(Draw()%4+5);vy=Stored32(Draw()%4+5);
            }
            else if(selector<=2)
            {
                depth=Draw()%48+192;vx=Stored32(Draw()%4+5);vy=Stored32(Draw()%4+5);
            }
            // All paths end in the small branch: shader burns8/3/0 preceding
            // draws for selector0/1..2/3..31. Preserve the overwritten arithmetic
            // above as well as the exact draw order; no expected outcomes enter.
            depth=Draw()%8+248;
            vx=Fractional(Draw(),(256-depth)*100);vy=Fractional(Draw(),(256-depth)*100);
            Q x=Stored32(Draw()%(4*(576-depth))-2*(256-depth));
            Q y=initialField?Stored32(Draw()%(4*(436-depth))-2*(256-depth)):
                Stored32(-(Draw()%100)-2*(256-depth));
            Q depthFloat=Stored32(depth);int phase=Draw()%256;
            byte[] after=(byte[])before.Clone();
            Put16(after,0,1);Put16(after,2,depth);Put16(after,4,256);Put16(after,6,0);Put16(after,8,phase);
            PutFloat(after,12,x);PutFloat(after,16,y);PutFloat(after,20,depthFloat);
            PutFloat(after,24,vx);PutFloat(after,28,vy);PutFloat(after,32,x);PutFloat(after,36,y);
            Need(U16(after,10)==U16(before,10),"Untouched word+10 retained");
            Record(after,true);
            Events.Add(new ResetEvent(Events.Count,ResetOrdinal,kind,tick,CurrentUpdate,index,initialField,before,after,
                stateBefore,State,callsBefore,Calls));
            ResetOrdinal=checked(ResetOrdinal+1);
            return after;
        }
    }
    private sealed class StepResult
    {
        public readonly byte[] Raw40;
        public readonly bool RightWrap,LeftWrap,Retired;
        public readonly byte[] BeforeRetirement;
        public StepResult(byte[] raw,bool right,bool left,bool retired=false,byte[] beforeRetirement=null)
        {Raw40=raw;RightWrap=right;LeftWrap=left;Retired=retired;BeforeRetirement=beforeRetirement;}
    }
    private static StepResult Step(byte[] raw,Context c,int slot,int currentCount,Func<byte[],byte[]> resetCallback)
    {
        Fields record=Record(raw,false);var f=record.Values;
        byte[] moved=(byte[])raw.Clone();int driftIndex=(record.Phase+64)&255;
        Q wave=Q64(new Q(c.Drift[driftIndex])*f[24]);
        wave=Q64(wave*c.Inv4096);wave=Q64(wave*c.SpeedY);wave=Q64(wave/c.Div40);
        Q basis=Q64(f[24]*c.SpeedX);basis=Q64(basis/c.Div10);
        Q x=Q64(Q64(wave+basis)+f[12]);PutFloat(moved,12,x);
        Q dy=Q64(f[28]*c.SpeedY);dy=Q64(dy/c.Div10);
        PutFloat(moved,16,Q64(dy+f[16]));
        bool yReset=F32(Slice(moved,16,4))>c.Height720;
        if(yReset)
        {
            // Root-attributed408574 active skip and retirement: after computed
            // Y>720, slot>=count clears ONLY active word, with no wrap/phase.
            if(slot>=currentCount)
            {
                byte[] before=(byte[])moved.Clone();Put16(moved,0,0);
                return new StepResult(moved,false,false,true,before);
            }
            byte[] beforeReset=(byte[])moved.Clone();byte[] after=resetCallback(beforeReset);
            Record(after,true);Need(U16(after,10)==U16(beforeReset,10),"Reset preserves untouched word+10");
            moved=(byte[])after.Clone();
        }
        int depth=I16(moved,2);Q width=2*(896-depth);
        x=F32(Slice(moved,12,4));bool right=x>=width;
        if(right)
        {
            // Root-attributed4086a5 CMP Count,slot; signed JG wraps.
            // Otherwise retire before right wrap, preserving computed XY/phase.
            if(slot>=currentCount)
            {
                byte[] before=(byte[])moved.Clone();Put16(moved,0,0);
                return new StepResult(moved,false,false,true,before);
            }
            PutFloat(moved,12,Q64(x-width));
        }
        x=F32(Slice(moved,12,4));bool left=x<4*depth-1024;
        if(left)
        {
            // Root-attributed4086ff CMP Count,slot; signed JG wraps.
            // Otherwise retire before left wrap, preserving computed XY/phase.
            if(slot>=currentCount)
            {
                byte[] before=(byte[])moved.Clone();Put16(moved,0,0);
                return new StepResult(moved,false,false,true,before);
            }
            PutFloat(moved,12,Q64(x+width));
        }
        int phaseBeforeIncrement=U16(moved,8);Put16(moved,8,(phaseBeforeIncrement+1)&0xffff);
        return new StepResult(moved,right,left);
    }

    // Prospective count helper only: Root-attributed shape407530->474930,
    // sqrt then FST32/min1, exact precision64 100/divisor, truncate and max4.
    // Unchanged prospective V2 helper body; this V3 command source is not accepted.
    private static int ProposeAdmissionPeriod(int count)
    {
        float root=MathF.Sqrt(count);
        Need(float.IsFinite(root)&&root>=0,"Finite nonnegative proposed sqrt");
        if(root<1f)root=1f;
        var raw=new byte[4];Put32(raw,0,unchecked((uint)BitConverter.SingleToInt32Bits(root)));
        Q quotient=Q64(new Q(100)/F32(raw));
        int truncated=checked((int)(quotient.N/quotient.D));
        return Math.Max(4,truncated);
    }

    private readonly object gate=new object();
    private readonly byte[] state;
    private readonly Context context;
    private readonly Runner runner;
    private readonly IReadOnlyState readOnlyView;
    private StateFrame published;
    private int rawMode;
    private int count,targetSpeedX,targetSpeedY,admissionPeriod;
    private int currentTurbulence,targetTurbulence=0,drawGroup=1,indexMetadata=1;
    private readonly List<RetirementEvent> retirements=new List<RetirementEvent>();
    private readonly List<int> walkSurvivors=new List<int>();
    private int population,lastRight,lastLeft;
    private uint tick;
    private ulong updateNumber,retirementOrdinal;
    private bool initialize,faulted;
    public IReadOnlyState View=>readOnlyView;

    // Default comparisons create a NEW private deterministic stream. The
    // injected-stream overload below never uses a seed or writes its State.
    public BaseTitleLow600CandidateV2_20261020(int rawMode,int count,int currentSpeedX,int currentSpeedY,
        uint seedU32,byte[] zeroArray,string zeroSha256,byte[] driftRaw,
        IReadOnlyDictionary<string,byte[]> constants,ushort fpcw=0x037f,int constructorTurbulence=0)
        :this(rawMode,count,currentSpeedX,currentSpeedY,new DeterministicCrtStream(seedU32),
            zeroArray,zeroSha256,driftRaw,constants,fpcw,constructorTurbulence) { }

    public BaseTitleLow600CandidateV2_20261020(int rawMode,int count,int currentSpeedX,int currentSpeedY,
        ICrtStream sharedStream,byte[] zeroArray,string zeroSha256,byte[] driftRaw,
        IReadOnlyDictionary<string,byte[]> constants,ushort fpcw=0x037f,int constructorTurbulence=0)
    {
        Need((rawMode==0x703||rawMode==0x603)&&count==200&&currentSpeedX==0&&currentSpeedY==5,
             "Only fixed Base raw703/603/count200/current speeds0,5 proposal");
        Need(constructorTurbulence==0,"Only constructor turbulence0 is proposed");
        Need(sharedStream!=null,"Injected current stream required; never seed, replace or write it");
        this.rawMode=rawMode;this.count=count;targetSpeedX=currentSpeedX;targetSpeedY=currentSpeedY;
        initialize=(rawMode&0x100)!=0;admissionPeriod=ProposeAdmissionPeriod(count);
        Need(zeroArray!=null&&zeroArray.Length==ArrayRecords*RecordBytes,"Exactly zero400 initial array");
        state=(byte[])zeroArray.Clone();Need(AllZero(state),"Authenticated exact zero400 initial array");
        Need(zeroSha256==Zero400Sha256&&Hash(state)==zeroSha256,"Root-authenticated zero-array digest join required");
        context=new Context(driftRaw,constants,currentSpeedX,currentSpeedY,fpcw);
        runner=new Runner(sharedStream,ResetEventBound);
        readOnlyView=new ReadOnlyState(this);PublishCurrentFrame();
    }
    // Root-attributed fixed request contract: both703 and603 force reset(1),
    // then set this same narrow domain without a random call or stream write.
    // Global observation ordinals/counters are retained separately from the
    // original per-request Tick/Population/flags, which are reset to zero.
    public StateFrame ApplyFixedTitleRequest(int requestedRawMode)
    {
        Need(requestedRawMode==0x703||requestedRawMode==0x603,
            "Only fixed703/603 requests; unsupported requests do not mutate");
        lock(gate)
        {
            if(faulted)throw new InvalidOperationException("Streaming owner is faulted");
            try
            {
                Array.Clear(state,0,state.Length);
                rawMode=requestedRawMode;count=200;targetSpeedX=0;targetSpeedY=5;
                context.SpeedX=Stored32(new Q(0));context.SpeedY=Stored32(new Q(5));
                currentTurbulence=0;targetTurbulence=0;drawGroup=1;indexMetadata=1;
                tick=0;population=0;lastRight=0;lastLeft=0;
                initialize=(requestedRawMode&0x100)!=0;admissionPeriod=ProposeAdmissionPeriod(count);
                runner.BeginUpdate(0,updateNumber);retirements.Clear();walkSurvivors.Clear();
                PublishCurrentFrame();return published;
            }
            catch
            {
                // A provider State failure may occur while publishing. Never
                // roll back/rewind the existing stream or retry a faulted owner.
                faulted=true;throw;
            }
        }
    }
    private static uint FloatBits(Q value)
    {
        byte[] raw=Store32(value);
        return unchecked((uint)(raw[0]|raw[1]<<8|raw[2]<<16|raw[3]<<24));
    }
    private void PublishCurrentFrame()
    {
        published=new StateFrame(tick,updateNumber,population,state,runner.State,runner.Calls,
            runner.ResetOrdinal,retirementOrdinal,runner.Events,retirements,walkSurvivors,lastRight,lastLeft,
            rawMode,initialize?0x100:0,count,targetSpeedX,targetSpeedY,FloatBits(context.SpeedX),FloatBits(context.SpeedY),
            currentTurbulence,targetTurbulence,drawGroup,indexMetadata,admissionPeriod);
    }
    private StateFrame ReadPublishedFrame()
    {
        lock(gate)
        {
            if(faulted)throw new InvalidOperationException("Faulted streaming owner has no accepted frame");
            return published;
        }
    }
    // Only the future logical-update authority receives this owner. View clients
    // receive IReadOnlyState and have no update/RNG operation in that interface.
    // Host calls exactly once per chosen logical update; no rate is selected here.
    public StateFrame AdvanceOneLogicalUpdate()
    {
        lock(gate)
        {
            if(faulted)throw new InvalidOperationException("Streaming owner is faulted");
            try
            {
                // Root-attributed common speed/turbulence update precedes tick.
                context.Approach(targetSpeedX,targetSpeedY);
                if(currentTurbulence<targetTurbulence)currentTurbulence=checked(currentTurbulence+1);
                updateNumber=checked(updateNumber+1);tick=unchecked(tick+1);
                runner.BeginUpdate(tick,updateNumber);retirements.Clear();walkSurvivors.Clear();
                admissionPeriod=ProposeAdmissionPeriod(count);
                if(initialize)
                {
                    Need(population==0,"Fresh initial fill occurs exactly once");
                    int initialRecords=4*count/5;
                    for(int slot=0;slot<initialRecords;slot++)
                    {
                        byte[] after=runner.Reset(Slice(state,slot*RecordBytes,RecordBytes),"initial_fill",tick,slot,true);
                        Buffer.BlockCopy(after,0,state,slot*RecordBytes,RecordBytes);
                    }
                    population=initialRecords;initialize=false;
                }
                if(population<count&&tick%admissionPeriod==0)
                {
                    // Sparse stale slots are legitimate after count reduction.
                    // Append/reset the actual bytes at Population, not zeros.
                    int slot=population;byte[] before=Slice(state,slot*RecordBytes,RecordBytes);
                    byte[] after=runner.Reset(before,"scheduled_birth",tick,slot,false);
                    Buffer.BlockCopy(after,0,state,slot*RecordBytes,RecordBytes);population++;
                }
                int right=0,left=0;
                // Population is reevaluated after each retirement; never compact.
                for(int slot=0;slot<population;slot++)
                {
                    int offset=slot*RecordBytes;
                    if(U16(state,offset)==0)continue; // Original inactive-word skip.
                    int activeSlot=slot;uint streamBefore=runner.State;ulong callsBefore=runner.Calls;
                    StepResult result=Step(Slice(state,offset,RecordBytes),context,slot,count,
                        before=>runner.Reset(before,"vertical_recycle",tick,activeSlot,false));
                    Buffer.BlockCopy(result.Raw40,0,state,offset,RecordBytes);
                    if(result.Retired)
                    {
                        Need(retirements.Count<RetirementEventBound,"Bounded current retirement rows");
                        int beforePopulation=population;population--;
                        retirements.Add(new RetirementEvent(retirements.Count,retirementOrdinal,tick,updateNumber,
                            slot,count,beforePopulation,population,result.BeforeRetirement,result.Raw40,
                            streamBefore,runner.State,callsBefore,runner.Calls));
                        retirementOrdinal=checked(retirementOrdinal+1);
                        continue;
                    }
                    if(result.RightWrap)right++;if(result.LeftWrap)left++;
                    walkSurvivors.Add(slot);
                }
                Need(population>=0&&population<=ArrayRecords,"Sparse loop bound remains0..400");
                lastRight=right;lastLeft=left;PublishCurrentFrame();return published;
            }
            catch
            {
                // Faulted private owner is never retried/rolled back. An injected
                // shared stream is NEVER rewound or reseeded after a failure.
                faulted=true;throw;
            }
        }
    }
    // Only fixed703/603 request reset is supplied. No generic setter, Stop,
    // replacement, Ending or load API; source does not grant current-stream,
    // request, numerical, clock or runtime acceptance before actual comparison.
}
