// SPDX-License-Identifier: MIT
// Measured original pump topology: a newly created child runs in this update;
// a completed child releases its parent for the next update. Read-slot selection
// follows the complete outer pump, using the resulting deepest script name.
using System;

public static class TrialCalls
{
    public const bool Enabled=true;
    // Only the opt-in authored fixture installs a factory. Normal loading keeps
    // the existing resource constructor and consumes user-owned original data.
    internal static Func<string,int,Wa2Script> FixtureFactory;
    internal static Action<Wa2Script> BeforeRun;
    public static Wa2Script Create(string name,int label)=>FixtureFactory?.Invoke(name,label)??new Wa2Script(name,label);
    public static void Pump(Wa2EngineMain engine)
    {
        if(engine.Script==null)return;
        if(!Enabled){engine.Script.ParseCmd();TrialScriptReplacement.Apply(engine);return;}
        string previous=engine.Script.ScriptName;
        for(int step=0;step<16;step++)
        {
            int depth=engine.ScriptStack.Count;
            var current=engine.Script;
            current.ParseCmd();
            // A replacement completes at the outer-pump boundary. Its first
            // instruction runs on the next pump, unlike a newly called child.
            TrialScriptReplacement.Apply(engine);
            if(engine.Script==null||engine.Script==current||engine.ScriptStack.Count<=depth)
            {
                if(engine.Script!=null&&!string.Equals(previous,engine.Script.ScriptName,StringComparison.OrdinalIgnoreCase))
                    engine.SetScriptIdx(engine.Script.ScriptName);
                return;
            }
        }
        throw new NotSupportedException("Unmeasured script nesting exceeds trial bound");
    }
}
