// SPDX-License-Identifier: MIT
// Logical host state for the measured original K/input/read contract.
// Physical device mapping and wall-clock scheduling are separate host inputs.
using System;

public sealed class CoreInputHost
{
    public sealed class State
    {
        public CoreWaitPolicy.State Policy { get; set; } = new() { limit=30,auto_limit=137 };
        public int QueuedInputA { get; set; }
        public int QueuedInputB { get; set; }
        public long Tick { get; set; }
    }
    public State Data { get; private set; } = new();

    public void SetMode(int mode,int limit)
    {
        // Both pinned original setters leave the existing counter unchanged.
        Data.Policy.mode=mode;Data.Policy.limit=limit;
    }
    public void QueueAdvance(int value=1) => Data.QueuedInputA=value;
    public void QueueSecondaryAdvance(int value=1) => Data.QueuedInputB=value;
    public void BeginTick()
    {
        Data.Tick=checked(Data.Tick+1);
        Data.Policy.input_a=Data.QueuedInputA;Data.Policy.input_b=Data.QueuedInputB;
        Data.QueuedInputA=0;Data.QueuedInputB=0;
    }
    public void EndTick()
    {
        Data.Policy.input_a=0;Data.Policy.input_b=0;
    }
    public int ClickValue => Data.Policy.input_a;

    public int Poll(Wa2Script owner)
    {
        if(owner==null||owner._engine==null||owner._engine.Script!=owner)
            throw new InvalidOperationException("K host requires its active script owner");
        var engine=owner._engine;var state=Data.Policy;
        // These are logical controls already exposed by the existing native
        // host. No readiness value or recorded command result is substituted.
        state.mode=engine.SkipState.Mode;
        state.auto_enabled=engine.AutoMode?1:0;
        state.auto_limit=(int)engine.Prefs.GetConfig("auto_max");
        state.gate_a=engine.Skipping?1:0;state.gate_b=engine.SkipMode?1:0;
        state.block=engine.SkipDisable?1:0;
        state.option=(int)engine.Prefs.GetConfig("msg_cut_optin");
        state.policy_flag=engine.SkipState.Policy;state.override_flag=engine.SkipState.Counter;
        bool ready=CoreWaitPolicy.Poll(state,0,()=>engine.SkipState.Decision(engine)!=0);
        engine.SkipMode=state.gate_b!=0;
        return ready?1:0;
    }

    // Snapshot validation belongs to CoreSnapshot. Captures taken inside the
    // pump retain the current input fields; the next BeginTick replaces them
    // with the separately captured queue, exactly as after ordinary EndTick.
    public void Restore(State state)
    {
        if(state==null||state.Policy==null||state.Tick<0)
            throw new ArgumentException("Invalid logical input state",nameof(state));
        Data=state;
    }
}
