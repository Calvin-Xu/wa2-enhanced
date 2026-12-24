// SPDX-License-Identifier: MIT
// Transactional interpreter serialization, separate from presentation slots.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

public static class CoreSnapshot
{
    public const int Schema = 5;
    public const int MaxBytes = 4 * 1024 * 1024;
    private const uint Footer = 0x31524353; // SCR1, independent native format.
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true };

    public sealed class Value
    {
        public int Kind, Type, Reserved, Integer, FloatBits;
        public string Text;
        public byte[] EncodedBytes;
        public static Value From(Wa2Var v) => new() { Kind=(int)v.CmdType, Type=(int)v.ValType,
            Reserved=v.Value0, Integer=v.IntValue, FloatBits=BitConverter.SingleToInt32Bits(v.FloatValue), Text=v.TextValue,
            EncodedBytes=v.CmdType==CmdType.VAR && (int)v.ValType==5 && v.TextValue!=null ? v.GetTextSource(null)?.CopyBytes() : null };
        public Wa2Var Restore() => new() { CmdType=(CmdType)Kind, ValType=(ValueType)Type, Value0=Reserved,
            IntValue=Integer, FloatValue=BitConverter.Int32BitsToSingle(FloatBits), TextValue=Text,
            EncodedText=EncodedBytes==null?null:JapaneseTextSource.FromBytes(EncodedBytes) };
    }
    public sealed class Invocation
    {
        public uint Function;
        public Value[] Arguments;
        public Value Result;
        public string Wait;
        public int Polls;
    }
    public sealed class Frame
    {
        public string Name, BinaryHash, TextHash;
        public uint Cursor, Motion;
        public bool Exited;
        public int[] Integers, FloatBits;
        public TrialLocalData Indexed;
        public Value[] Operands;
        public JumpEntry[] Controls;
        [JsonRequired] public JumpEntry[] ControlSlots;
        public Invocation Command;
    }
    public sealed class Replacement
    {
        public int Owner;
        public string Name;
        public int Label;
    }
    public sealed class State
    {
        [JsonRequired] public int Version = Schema;
        [JsonRequired] public string Component, InventoryHash = CoreDeclarations.InventorySha256;
        public Frame[] Frames;
        public int[] Globals;
        public Replacement PendingReplacement;
        public int ScriptIndex, Message, SelectIndex;
        public bool HasReadMessage, SkipMode, Skipping, SkipDisabled, DemoMode;
        public int SkipCounter, SkipPolicy, SkipDemoMode, SkipDemoArgument;
        [JsonRequired] public CoreInputHost.State Input;
        [JsonRequired] public CoreScheduler.State Scheduler;
        [JsonRequired] public int LogicalClock;
        // Optional schema-5 extension. Original Save stores GetTimer's elapsed
        // signed word and Load rebases StartTimer to now minus that word.
        // All int32 bit patterns are valid modulo-2^32 millisecond ages,
        // including wrapped negative values. Null preserves older-slot policy.
        public int? ScriptTimerElapsedMilliseconds;
        // Optional schema-5 context. Older and ordinary slots default false;
        // this never replaces or rolls back the persistent SYS progress bank.
        [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
        public bool RouteFirstClosingPass;
        // Optional only for pure interpreter checkpoints and legacy v4 slots.
        // v5 player slots require this source-preserving presentation sidecar.
        public SceneTextProvenance.State TextSources;
        // The host owns real-time input, monotonic read history and subsystem
        // completion. The serialized invocation retains the pending operation,
        // not fabricated audio/render/input readiness. Production slots restore
        // their existing host sections before applying this interpreter state.
        [JsonRequired] public string[] ExternalDependencies = ["host-clock-input", "system-read-history", "subsystem-completion"];
    }
    public sealed class Validated
    {
        internal State State;
        internal Wa2Script[] Frames;
        internal TrialScriptReplacement.Pending Replacement;
        internal Wa2EngineMain Engine;
        internal bool Applied;
        internal byte[] Presentation;
    }
    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value, Json), Json);
    internal static int ScriptTimerElapsed(int now,int start) => unchecked(now-start);
    internal static int RebaseScriptTimer(int now,int elapsed) => unchecked(now-elapsed);
    private static Wa2Script LoadScript(string name,int label=0)
    {
        if(TrialCalls.FixtureFactory!=null&&OS.GetEnvironment("WA2_CORE_AUTHORED_RESOURCES")!="1")
            throw new InvalidOperationException("Snapshot authored-resource factory requires explicit fixture mode");
        return TrialCalls.Create(name,label);
    }

    public static State Capture(Wa2EngineMain engine)
    {
        if(engine==null||engine.CoreFault!=null)throw new InvalidOperationException("Cannot capture a faulted interpreter");
        var scripts = engine.ScriptStack.ToArray(); // Active frame first.
        if (scripts.Length == 0 || scripts[0] != engine.Script)
            throw new InvalidOperationException("Snapshot requires the active frame at stack top");
        var replacement = TrialScriptReplacement.Capture(engine);
        return new State
        {
            Component=OS.GetEnvironment("WA2_TRIAL_COMPONENT"), Globals=(int[])engine.GameFlags.Clone(),
            ScriptIndex=engine.ScriptIdx, Message=engine.CurMessageIdx, SelectIndex=engine.SelectIdx,
            HasReadMessage=engine.HasReadMessage, SkipMode=engine.SkipMode, Skipping=engine.Skipping,
            SkipDisabled=engine.SkipDisable, DemoMode=engine.DemoMode,
            SkipCounter=engine.SkipState.Counter, SkipPolicy=engine.SkipState.Policy,
            SkipDemoMode=engine.SkipState.Mode, SkipDemoArgument=engine.SkipState.ModeArgument,
            Input=Clone(engine.InputHost.Data), Scheduler=Clone(engine.Scheduler),
            LogicalClock=engine.CoreLogicalNow,
            ScriptTimerElapsedMilliseconds=ScriptTimerElapsed(unchecked((int)Time.GetTicksMsec()),engine.StartTime),
            RouteFirstClosingPass=EnhancedRouteHistory.IsFirstClosingPass(engine),
            PendingReplacement=replacement==null ? null : new Replacement { Owner=Array.IndexOf(scripts,replacement.Owner), Name=replacement.Name, Label=replacement.Label },
            Frames=scripts.Select(s => new Frame
            {
                Name=s.ScriptName, BinaryHash=s.BnrSha256, TextHash=s.TextSha256,
                Cursor=s.ScriptPos, Motion=s.TrialPendingMotion, Exited=s.Exit,
                Integers=(int[])s.GloInts.Clone(), FloatBits=s.GloFloats.Select(BitConverter.SingleToInt32Bits).ToArray(),
                Indexed=Clone(s.TrialLocals), Operands=s.Args.Select(Value.From).ToArray(), Controls=Clone(s.JumpEntrys.ToArray()),
                ControlSlots=Clone(CoreControl.CaptureSlots(s)),
                Command=s.Command==null ? null : s.Command.InHandler
                    ? throw new InvalidOperationException("Cannot snapshot inside a synchronous handler")
                    : new Invocation { Function=s.Command.Function, Arguments=s.Command.Arguments.Select(Value.From).ToArray(),
                        Result=s.Command.Result==null ? null : Value.From(s.Command.Result), Wait=s.Command.Wait, Polls=s.Command.Polls }
            }).ToArray()
        };
    }

    public static byte[] Encode(Wa2EngineMain engine,bool includePresentationText=false)
    {
        State state=Capture(engine);
        if(includePresentationText)state.TextSources=SceneTextProvenance.Capture(engine);
        // Validate the entire proposed snapshot before opening a slot for write.
        Validate(state,engine);
        byte[] bytes=JsonSerializer.SerializeToUtf8Bytes(state,Json);
        if(bytes.Length>MaxBytes)throw new InvalidDataException("Interpreter snapshot budget");
        return bytes;
    }

    internal static Validated CaptureForLoadRecovery(Wa2EngineMain engine, byte[] presentation)
    {
        // These are live, already admitted frames on the main thread. Load
        // constructs presentation shells and never edits the outgoing frames.
        var state = Capture(engine);
        state.TextSources = SceneTextProvenance.Capture(engine);
        return new Validated {
            Engine = engine, State = state, Frames = engine.ScriptStack.ToArray(),
            Replacement = TrialScriptReplacement.Capture(engine), Presentation = presentation
        };
    }

    public static Validated Decode(byte[] bytes,Wa2EngineMain engine)
    {
        if(bytes==null||bytes.Length==0||bytes.Length>MaxBytes)throw new InvalidDataException("Interpreter snapshot length");
        // The host DTOs have useful startup defaults. A missing persisted field
        // must not silently manufacture those defaults during restoration.
        using(var document=JsonDocument.Parse(bytes))
        {
            var root=document.RootElement;
            if(root.TryGetProperty("Version",out var version) && version.GetInt32()==5)
            {
                if(!root.TryGetProperty("TextSources",out _))throw new InvalidDataException("Missing persisted text sources");
                void BytesField(JsonElement value)
                {if(value.ValueKind!=JsonValueKind.Null && !value.TryGetProperty("EncodedBytes",out _))throw new InvalidDataException("Missing persisted operand bytes");}
                if(root.TryGetProperty("Frames",out var frames) && frames.ValueKind==JsonValueKind.Array)
                    foreach(var frame in frames.EnumerateArray())
                    {
                        if(frame.ValueKind!=JsonValueKind.Object)continue;
                        if(frame.TryGetProperty("Operands",out var operands) && operands.ValueKind==JsonValueKind.Array)
                            foreach(var value in operands.EnumerateArray())BytesField(value);
                        if(frame.TryGetProperty("Command",out var command) && command.ValueKind==JsonValueKind.Object)
                        {
                            if(command.TryGetProperty("Arguments",out var arguments) && arguments.ValueKind==JsonValueKind.Array)
                                foreach(var value in arguments.EnumerateArray())BytesField(value);
                            if(command.TryGetProperty("Result",out var result))BytesField(result);
                        }
                    }
            }
            foreach(var (name,fields) in new[]{("Input",new[]{"Policy","QueuedInputA","QueuedInputB","Tick"}),
                ("Scheduler",new[]{"Signal","CatchupCount","ResidualMilliseconds","NextTimestampMilliseconds","EarlyReturnBlock","LastUpdateResult"})})
            {
                if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty(name,out var data)||data.ValueKind!=JsonValueKind.Object||
                    fields.Any(field=>!data.TryGetProperty(field,out _)))throw new InvalidDataException("Missing persisted host state");
            }
            var policy=root.GetProperty("Input").GetProperty("Policy");
            if(policy.ValueKind!=JsonValueKind.Object||new[]{"mode","counter","limit","auto_enabled","auto_counter","auto_limit","input_a","input_b","gate_a","gate_b","block","option","policy_flag","override_flag"}.Any(field=>!policy.TryGetProperty(field,out _)))
                throw new InvalidDataException("Missing persisted input policy");
        }
        return Validate(JsonSerializer.Deserialize<State>(bytes,Json),engine);
    }

    private static void ValueShape(Value value,Wa2Script owner,int version,bool literal=false)
    {
        if(value==null)throw new InvalidDataException("Null snapshot operand");
        if(value.Text?.Length>65536)throw new InvalidDataException("Snapshot string length");
        if(value.EncodedBytes!=null)
        {
            if(version<5 || value.Kind!=5 || value.Type!=5 || value.Text==null ||
                JapaneseTextSource.FromBytes(value.EncodedBytes).Text!=value.Text)
                throw new InvalidDataException("Snapshot encoded text identity");
        }
        else if(version>=5 && value.Kind==5 && value.Type==5 && value.Text!=null &&
            JapaneseTextSource.TryFromText(value.Text,out _))throw new InvalidDataException("Missing encoded literal source");
        if(literal&&value.Kind!=5)throw new InvalidDataException("Command argument retains a live reference");
        switch(value.Kind)
        {
            case 1: if(value.Integer<0||value.Integer>=29||value.Type!=-1)throw new InvalidDataException("Global reference");break;
            case 2: if(value.Integer<0||value.Integer>=52||value.Type< -1||value.Type>15)throw new InvalidDataException("Local reference");break;
            case 3: if(value.Integer< -1||value.Integer>=owner.Texts.Count||value.Type!=-1)throw new InvalidDataException("String reference");break;
            case 5: if(value.Type is not (3 or 4 or 5)||(value.Type==5&&value.Text==null))throw new InvalidDataException("Literal representation");break;
            default: throw new InvalidDataException("Operand kind");
        }
    }

    public static Validated Validate(State state,Wa2EngineMain engine)
    {
        if(engine==null||engine!=Wa2EngineMain.Engine||engine.CoreFault!=null)
            throw new InvalidOperationException("Snapshot owner is not the active engine");
        if(state==null||state.Version is not (4 or Schema)||state.Component!=OS.GetEnvironment("WA2_TRIAL_COMPONENT")||
           state.InventoryHash!=CoreDeclarations.InventorySha256)throw new InvalidDataException("Interpreter snapshot schema/component/input identity");
        if(state.Frames==null||state.Frames.Length is <1 or >16||state.Globals?.Length!=29||
           state.ExternalDependencies==null||!state.ExternalDependencies.SequenceEqual(new[]{"host-clock-input","system-read-history","subsystem-completion"}))
            throw new InvalidDataException("Interpreter snapshot structure");
        if(state.ScriptIndex<0||state.ScriptIndex>=Wa2Def.ScriptList.Length)
            throw new InvalidDataException("Interpreter read-history script index");
        if(state.Version==4 && state.TextSources!=null)throw new InvalidDataException("Legacy snapshot carries new text provenance");
        if(state.Version==4 && state.ScriptTimerElapsedMilliseconds!=null)
            throw new InvalidDataException("Legacy snapshot carries new script timer");
        if(state.Version==4 && state.RouteFirstClosingPass)
            throw new InvalidDataException("Legacy snapshot carries a CC route context");
        EnhancedRouteHistory.Validate(state.RouteFirstClosingPass,state.Component,state.Frames[0]?.Name);
        SceneTextProvenance.Validate(state.TextSources);
        if(state.Input?.Policy==null||state.Input.Tick<0||state.Scheduler==null)
            throw new InvalidDataException("Interpreter host state shape");
        CoreScheduler.Validate(state.Scheduler);
        CoreDeclarations.VerifyInputs(state.Component);
        var frames=new Wa2Script[state.Frames.Length];
        for(int i=0;i<frames.Length;i++)
        {
            var f=state.Frames[i];
            if(f==null||f.Name==null||f.Name.Length>64||f.Integers?.Length!=26||f.FloatBits?.Length!=26||
               f.Indexed?.IntTail?.Length!=390||f.Indexed.FloatTailBits?.Length!=390||f.Operands==null||f.Operands.Length>256||
               f.Controls==null||f.Controls.Length>15||f.ControlSlots==null||f.ControlSlots.Length<f.Controls.Length||f.ControlSlots.Length>15)
                throw new InvalidDataException("Interpreter frame shape");
            // Construction reads and validates resources but never runs code or
            // mutates the live engine. All frames are built before the commit.
            var script=LoadScript(f.Name);
            if(f.BinaryHash!=script.BnrSha256||f.TextHash!=script.TextSha256)throw new InvalidDataException("Saved script hash differs");
            script.Format.ValidateCursor(f.Cursor);
            foreach(var value in f.Operands)ValueShape(value,script,state.Version);
            foreach(var control in f.ControlSlots)
            {
                if(control==null||control.Type is not (2 or 3 or 5 or 6 or 7)||control.Count>64||control.PosArr?.Length!=64||control.FlagArr?.Length!=64)
                    throw new InvalidDataException("Control frame shape");
                script.Format.ValidateCursor(control.Pos);
                int count=control.Type==7?(int)control.Count:control.Type==5?3:control.Type is 2 or 3?1:0;
                for(int j=0;j<count;j++)if(control.PosArr[j]!=0)script.Format.ValidateCursor(control.PosArr[j]);
            }
            for(int j=0;j<f.Controls.Length;j++)
                if(!JsonSerializer.SerializeToUtf8Bytes(f.Controls[j],Json).SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(f.ControlSlots[j],Json)))
                    throw new InvalidDataException("Active controls differ from retained control slots");
            if(f.Motion is not (0 or 213 or 225 or 226))throw new InvalidDataException("Pending motion identity");
            if(f.Command!=null)
            {
                var c=f.Command;var declaration=CoreDeclarations.Resolve(state.Component,c.Function);
                if(c.Arguments==null||c.Arguments.Length!=declaration.ArgumentTypes.Length||c.Polls<0||
                   c.Wait is not ("key" or "choice" or "motion" or "host"))throw new InvalidDataException("Pending invocation shape");
                string expectedWait=c.Function==209?"choice":c.Function==135?"key":
                    c.Function is 213 or 225 or 227?"motion":"host";
                if(c.Wait!=expectedWait)throw new InvalidDataException("Pending wait differs from command");
                for(int j=0;j<c.Arguments.Length;j++)
                {
                    var value=c.Arguments[j];ValueShape(value,script,state.Version,true);
                    int declared=declaration.ArgumentTypes[j];
                    int materialized=declared==7?3:declared;
                    if(declared!=6&&value.Type!=materialized)
                        throw new InvalidDataException("Pending argument type differs from declaration");
                }
                if(c.Result!=null){ValueShape(c.Result,script,state.Version,true);if(c.Result.Type!=declaration.ReturnType)throw new InvalidDataException("Pending return type");}
                script.Command=new CoreInvocation{Function=c.Function,Arguments=c.Arguments.Select(v=>v.Restore()).ToArray(),
                    Result=c.Result?.Restore(),Wait=c.Wait,Polls=c.Polls};
            }
            script.ScriptPos=f.Cursor;script.Exit=f.Exited;script.TrialPendingMotion=f.Motion;
            script.GloInts=(int[])f.Integers.Clone();script.GloFloats=f.FloatBits.Select(BitConverter.Int32BitsToSingle).ToArray();
            script.TrialLocals=Clone(f.Indexed);script.Args=f.Operands.Select(v=>v.Restore()).ToList();
            CoreControl.RestoreSlots(script,Clone(f.ControlSlots),f.Controls.Length);frames[i]=script;
        }
        TrialScriptReplacement.Pending replacement=null;
        if(state.PendingReplacement is { } request)
        {
            if(request.Owner!=0||request.Name==null||request.Name.Length>64)throw new InvalidDataException("Replacement owner/name");
            _=LoadScript(request.Name,request.Label); // Validate destination before replacing any live state.
            replacement=new(){Owner=frames[request.Owner],Name=request.Name,Label=request.Label};
        }
        return new Validated{State=Clone(state),Frames=frames,Replacement=replacement,Engine=engine};
    }

    public static void Apply(Validated validated,Wa2EngineMain engine)
    {
        if(validated==null)throw new ArgumentNullException(nameof(validated));
        if(validated.Applied||validated.Engine!=engine||engine!=Wa2EngineMain.Engine||engine.CoreFault!=null)
            throw new InvalidOperationException("Snapshot token is consumed or belongs to another engine");
        var state=validated.State;
        engine.GameFlags=(int[])state.Globals.Clone();engine.ScriptStack.Clear();
        for(int i=validated.Frames.Length-1;i>=0;i--)engine.ScriptStack.Push(validated.Frames[i]);
        engine.Script=engine.ScriptStack.Peek();TrialScriptReplacement.Restore(engine,validated.Replacement);
        EnhancedRouteHistory.Restore(engine,state.RouteFirstClosingPass);
        engine.ScriptIdx=state.ScriptIndex;engine.CurMessageIdx=state.Message;engine.SelectIdx=state.SelectIndex;
        engine.HasReadMessage=state.HasReadMessage;engine.SkipMode=state.SkipMode;engine.Skipping=state.Skipping;
        engine.SkipDisable=state.SkipDisabled;engine.DemoMode=state.DemoMode;
        engine.SkipState.SetCounter(state.SkipCounter);engine.SkipState.Policy=state.SkipPolicy;
        engine.SkipState.SetDemo(state.SkipDemoMode,state.SkipDemoArgument);
        engine.InputHost.Restore(Clone(state.Input));
        var scheduler=state.Scheduler;
        engine.Scheduler.Signal=scheduler.Signal;engine.Scheduler.CatchupCount=scheduler.CatchupCount;
        engine.Scheduler.ResidualMilliseconds=scheduler.ResidualMilliseconds;engine.Scheduler.NextTimestampMilliseconds=scheduler.NextTimestampMilliseconds;
        engine.Scheduler.EarlyReturnBlock=scheduler.EarlyReturnBlock;engine.Scheduler.LastUpdateResult=scheduler.LastUpdateResult;
        engine.RestoreCoreClock(state.LogicalClock);
        if(state.ScriptTimerElapsedMilliseconds is int elapsed)
            engine.StartTime=RebaseScriptTimer(unchecked((int)Time.GetTicksMsec()),elapsed);
        engine.AdvMain?.BindChoice(engine.Script.Command?.Function==209?engine.Script:null);
        validated.Applied=true;
    }

    public static void Append(Godot.FileAccess file,byte[] bytes)
    {
        if(file==null||bytes==null||bytes.Length==0||bytes.Length>MaxBytes)throw new InvalidDataException("Snapshot length");
        ulong prefixLength=file.GetPosition();
        if(prefixLength!=file.GetLength())throw new InvalidDataException("Snapshot append requires the end of the presentation slot");
        if(prefixLength>SceneSaveReader.MaximumSlotBytes-(ulong)bytes.Length-40)throw new InvalidDataException("Presentation slot budget");
        file.Flush();
        byte[] prefix=new byte[(int)prefixLength];
        using(var stream=System.IO.File.OpenRead(file.GetPathAbsolute()))
        {
            if(stream.Length!=(long)prefixLength)throw new InvalidDataException("Presentation slot changed during append");
            stream.ReadExactly(prefix);
        }
        using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        hash.AppendData(prefix);hash.AppendData(bytes);
        file.StoreBuffer(bytes);
        file.StoreBuffer(hash.GetHashAndReset());
        file.Store32((uint)bytes.Length);file.Store32(Footer);
    }
    public static Validated ReadFooter(Godot.FileAccess file,Wa2EngineMain engine)
    {
        EnhancedFlowTrace.Mark("save.footer.begin");
        ulong extent=file?.GetLength()??0;
        if(extent<40||extent>SceneSaveReader.MaximumSlotBytes)throw new InvalidDataException("Missing or oversized interpreter snapshot");
        ulong previous=file.GetPosition();
        try
        {
            EnhancedFlowTrace.Mark("save.footer.read_bytes.begin");
            file.Seek(extent-8);uint length=file.Get32();
            if(file.Get32()!=Footer||length>MaxBytes||length==0||length>extent-40)throw new InvalidDataException("Interpreter snapshot footer");
            ulong prefixLength=extent-40-length;
            file.Seek(extent-40);byte[] expected=file.GetBuffer(32);
            file.Seek(0);byte[] prefix=file.GetBuffer((long)prefixLength);
            byte[] snapshot=file.GetBuffer(length);
            if(expected.Length!=32||(ulong)prefix.Length!=prefixLength||snapshot.Length!=length||file.GetLength()!=extent)
                throw new InvalidDataException("Slot extent changed during snapshot read");
            EnhancedFlowTrace.Mark("save.footer.read_bytes.end");
            EnhancedFlowTrace.Mark("save.footer.sha256.begin");
            using var hash=System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            hash.AppendData(prefix);hash.AppendData(snapshot);
            if(!hash.GetHashAndReset().SequenceEqual(expected))
                throw new InvalidDataException("Presentation or interpreter slot bytes changed before restore");
            EnhancedFlowTrace.Mark("save.footer.sha256.end");
            EnhancedFlowTrace.Mark("save.footer.decode_validate.begin");
            var validated=Decode(snapshot,engine);
            validated.Presentation=prefix;
            EnhancedFlowTrace.Mark("save.footer.decode_validate.end");
            EnhancedFlowTrace.Mark("save.footer.end");
            return validated;
        }
        finally{file.Seek(previous);}
    }
}
