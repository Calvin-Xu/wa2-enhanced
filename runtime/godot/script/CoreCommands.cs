// SPDX-License-Identifier: MIT
// Independently authored dispatcher ownership from measured original boundaries.
// Subsystem effects and readiness are explicit host inputs, not legacy bools.
using Godot;
using System;
using System.Globalization;
using System.IO;
using System.Linq;

public static class CoreCommands
{
    // Opt-in fixtures supply subsystem effects/readiness without replacing the
    // actual declaration resolution, parser, command state, or result handling.
    public static Action<Wa2Script,CoreInvocation> InitializeOverride;
    public static Func<Wa2Script,CoreInvocation,int> PollOverride;
    public static Action<Wa2Script> RunExSignal;
    public static Action<Wa2EngineMain> CallSceneReset = engine => engine.Reset(false);
    public static Action<Wa2Script,Wa2Var> PrintWarning = DefaultPrintWarning;
    public static Func<CoreSpecialCommands.Warning,int> SpecialWarning = warning =>
    {
        OS.Alert(warning.Text, "WHITE ALBUM 2");
        return 1;
    };

    private static bool Special => OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special";

    public static bool Begin(Wa2Script owner,uint function)
    {
        RequireOwner(owner);
        if(owner.Command!=null)throw new InvalidOperationException("Previous command is still pending");
        var binding=CoreCommandAbi.Describe(Special,function);
        var declaration=CoreDeclarations.Resolve(OS.GetEnvironment("WA2_TRIAL_COMPONENT"),function);
        if(binding.ArgumentCount!=declaration.ArgumentTypes.Length)
            throw new InvalidDataException("Command ABI differs from verified declaration");
        // The pinned FNC files contain no nonempty default strings. A missing
        // stack operand becomes zero; it is not a declaration default marker.
        var invocation=new CoreInvocation { Function=function,
            Arguments=CoreArgumentValues.Consume(owner,owner.Args,declaration.ArgumentTypes) };
        owner.Command=invocation;
        TrialTrace.CommandResolved(owner,function,invocation);
        invocation.InHandler=true;
        try { Initialize(owner,invocation); }
        finally { invocation.InHandler=false; }
        // Compatibility scene adapters used to insert their own result in a
        // detached list or mark this legacy field. Neither owns the VM now.
        owner.TrialPendingMotion=0;
        return Decide(owner,binding);
    }

    // A pending command owns the complete pump even on its completing poll.
    // Calling ParseCmd again is the host's next logical interpreter update.
    public static bool Poll(Wa2Script owner)
    {
        if(owner.Command==null)return false;
        RequireOwner(owner);
        if(owner.Command.InHandler)throw new InvalidOperationException("Recursive command poll");
        owner.Command.Polls=checked(owner.Command.Polls+1);
        _=Decide(owner,CoreCommandAbi.Describe(Special,owner.Command.Function));
        return true;
    }

    private static bool Decide(Wa2Script owner,CoreCommandAbi.Binding binding)
    {
        var invocation=owner.Command;
        int poll=binding.Poll==CoreCommandAbi.PollRule.None?0:
            PollOverride?.Invoke(owner,invocation)??DefaultPoll(owner,invocation);
        var decision=CoreCommandAbi.Decide(Special,invocation.Function,
            invocation.Arguments.Select(v=>v.IntValue).ToArray(),poll);
        if(decision.Pending)
        {
            invocation.Wait=invocation.Function==209?"choice":invocation.Function==135?"key":
                invocation.Function is 213 or 225 or 227?"motion":"host";
            return false;
        }
        if(binding.Result==CoreCommandAbi.ResultMode.NoCompletion)
            throw new InvalidOperationException("External replacement command cannot complete here");
        if(invocation.Function==209 && invocation.Result==null)
            invocation.SetResult(Integer(poll));
        if(invocation.Result==null)
        {
            if(binding.Result is CoreCommandAbi.ResultMode.HostInteger or CoreCommandAbi.ResultMode.HostFloat)
                throw new InvalidOperationException("Host-valued command omitted its result");
            invocation.SetResult(Wa2Var.CreateEmpty());
        }
        if(binding.Result is CoreCommandAbi.ResultMode.IntegerZero or CoreCommandAbi.ResultMode.RequesterZero or CoreCommandAbi.ResultMode.CallerZero)
            if(invocation.Result.ValType!=ValueType.INT||invocation.Result.IntValue!=0)
                throw new InvalidDataException("Zero-result command supplied a different result");
        var declaration=CoreDeclarations.Resolve(OS.GetEnvironment("WA2_TRIAL_COMPONENT"),invocation.Function);
        if((int)invocation.Result.ValType!=declaration.ReturnType)
            throw new InvalidDataException("Command result differs from declared return type");
        bool next=!decision.CompletionYields && invocation.Function is not (0 or 1 or 2);
        // Original command-end tracing happens before the evaluator pushes the
        // result. Retain the invocation so the trace can inspect owned values.
        TrialTrace.Return(owner,invocation.Function,next);
        owner.Args.Add(CoreInvocation.Copy(invocation.Result));
        owner.Command=null;
        return next;
    }

    private static Wa2Var Integer(int value)=>new(){CmdType=CmdType.VAR,ValType=ValueType.INT,IntValue=value};
    private static void RequireOwner(Wa2Script owner)
    {
        if(owner==null||owner._engine==null||owner._engine.Script!=owner||
           owner._engine.ScriptStack.Count==0||owner._engine.ScriptStack.Peek()!=owner)
            throw new InvalidOperationException("Command owner is not the active frame");
    }

    private static void Initialize(Wa2Script owner,CoreInvocation invocation)
    {
        var engine=owner._engine;var arguments=invocation.Arguments;
        switch(invocation.Function)
        {
            case 0:
                TrialScriptReplacement.RequestMaterialized(owner,arguments[0].TextValue,arguments[1].IntValue);
                return;
            case 1:
            case 2:
                string name=invocation.Function==1?arguments[0].TextValue:owner.ScriptName;
                int label=arguments[^1].IntValue;
                // Validate/create the destination before switching the active
                // frame. The caller receives its result below, not the child.
                var child=TrialCalls.Create(name,label);
                if(invocation.Function==1)
                {
                    if(CallSceneReset==null)throw new InvalidOperationException("SCall requires its scene-reset host");
                    CallSceneReset(engine);
                }
                engine.ScriptStack.Push(child);engine.Script=child;
                return;
            case 3: TrialCalls.BeforeRun?.Invoke(owner);return;
            case 4:
                if(PrintWarning==null)throw new InvalidOperationException("print requires a synchronous modal host");
                PrintWarning(owner,CoreInvocation.Copy(arguments[0]));return;
            case 5: return; // Measured FNC Ret is not control opcode 1 / finish.
            case 9:
                invocation.SetResult(new(){CmdType=CmdType.VAR,ValType=ValueType.FLOAT,
                    FloatValue=CoreArgumentValues.SinDegrees(arguments[0].FloatValue)});return;
            case 207:
                if(RunExSignal!=null)RunExSignal(owner);
                else CoreScheduler.SignalRunEx(owner._engine.Scheduler);
                return;
            case 240:
            case 241:
            case 242:
                invocation.SetResult(CoreSpecialCommands.Execute(invocation.Function,arguments,SpecialWarning));return;
        }
        if(InitializeOverride!=null) { InitializeOverride(owner,invocation); return; }
        if(engine.Func==null||!engine.Func.FuncDic.TryGetValue(invocation.Function,out var legacy))
            throw new NotSupportedException("Missing scene adapter for observed command "+invocation.Function);
        // The old bool only describes its old scheduling convention. It is
        // deliberately discarded; measured ABI and explicit host polls decide.
        _=legacy(invocation.HandlerArguments());
    }

    public static void CompleteChoice(Wa2Script owner,int selection)
    {
        RequireOwner(owner);
        if(owner.Command?.Function!=209||owner.Command.Wait!="choice"||selection<0)
            throw new InvalidOperationException("Choice response has no matching pending owner");
        owner.Command.SetResult(Integer(selection));
    }

    private static void DefaultPrintWarning(Wa2Script owner,Wa2Var value)
    {
        OS.Alert(CorePrintValue.Format(value),"WHITE ALBUM 2");
    }

    // These adapters expose existing scene subsystem readiness. Their clocks,
    // skip policy and presentation fidelity are not established by command ABI
    // tests. K uses its measured logical policy and actual next-read callback.
    private static int DefaultPoll(Wa2Script owner,CoreInvocation invocation)
    {
        var engine=owner._engine;
        switch(invocation.Function)
        {
            case 209:return invocation.Result?.IntValue??-1;
            case 197:return 0; // Remains pending until the host replaces state.
            case 135:return engine.InputHost.Poll(owner);
            case 130:case 131:case 134:
                return engine.AdvMain.State==Wa2AdvMain.AdvState.END?1:0;
            case 140:case 194:case 236:return engine.WaitTimer.IsActive()?0:1;
            case 168:case 196:return engine.WaitTimer.IsActive()?1:0;
            case 193:return engine.IsMoviePending?1:0;
            case 203:return engine.UiMgr.UiQueue.Peek()==engine.UiMgr.UICalender?1:0;
            case 213:return engine.Motion.AnyScriptMotion?1:0;
            case 152:case 153:return engine.ScreenFade.Active?1:0;
            case 175:return engine.HasSceneAnimation?0:1;
            default:return engine.HasSceneAnimation||engine.Motion.Data.Transition?1:0;
        }
    }
}
