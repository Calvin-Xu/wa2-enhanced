// SPDX-License-Identifier: MIT
// Maintained version; initially based on the independently authored measured adapter.
// Independently authored SLoad request/apply boundary, measured on original
// authored programs. Valid names and integer labels only; not a generic loader.
using System;
using System.IO;
using System.Runtime.CompilerServices;

public static class TrialScriptReplacement
{
    public sealed class Pending
    {
        public Wa2Script Owner;
        public string Name;
        public int Label;
    }
    private static readonly ConditionalWeakTable<Wa2EngineMain,Pending> Requests=new();
    // Installed only by the authored comparison fixture, never ordinary play.
    internal static Action<Wa2EngineMain> BeforeApply;
    // Presentation reset only; request ownership, replacement selection and
    // frame clearing below always execute in this maintained implementation.
    public static Action<Wa2EngineMain> SceneReset = engine => engine.Reset(false);
    public static bool HasPending(Wa2EngineMain engine)=>Requests.TryGetValue(engine,out _);
    public static Pending Capture(Wa2EngineMain engine) => Requests.TryGetValue(engine,out var value)
        ? new Pending { Owner=value.Owner, Name=value.Name, Label=value.Label } : null;
    public static void Restore(Wa2EngineMain engine, Pending pending)
    {
        Requests.Remove(engine);
        if(pending!=null) Requests.Add(engine,pending);
    }
    public static bool RequestMaterialized(Wa2Script owner, string name, int label)
    {
        var engine=owner._engine;
        if(engine.Script!=owner || engine.ScriptStack.Count==0 || engine.ScriptStack.Peek()!=owner)
            throw new InvalidOperationException("Script replacement owner differs");
        if(HasPending(engine)) throw new InvalidOperationException("Duplicate script replacement request");
        Requests.Add(engine,new Pending { Owner=owner, Name=name, Label=label });
        return false;
    }

    public static bool Request(Wa2EngineMain engine,System.Collections.Generic.List<Wa2Var> arguments)
    {
        var owner=engine.Script;
        if(owner==null||engine.ScriptStack.Count==0||engine.ScriptStack.Peek()!=owner||arguments!=owner.Args)
            throw new InvalidOperationException("Script replacement owner differs");
        if(HasPending(engine))throw new InvalidOperationException("Duplicate script replacement request");
        if(arguments.Count<2)throw new InvalidDataException("Script replacement argument underflow");
        // Resolve while the requesting script is still active, then detach its
        // declared tail. A replacement does not inherit this completed result.
        if((object)arguments[^2].Get() is not string name||(object)arguments[^1].Get() is not int label)
            throw new NotSupportedException("Unmeasured replacement argument coercion");
        arguments.RemoveRange(arguments.Count-2,2);
        arguments.Add(Wa2Var.CreateEmpty());
        Requests.Add(engine,new Pending{Owner=owner,Name=name,Label=label});
        return false;
    }

    public static bool Apply(Wa2EngineMain engine)
    {
        if(!Requests.TryGetValue(engine,out var request))return false;
        if(engine.Script!=request.Owner||engine.ScriptStack.Peek()!=request.Owner)
            throw new InvalidOperationException("Replacement requester is no longer active");
        BeforeApply?.Invoke(engine);
        // The ordinary constructor validates the resource and label before the
        // prior live stack is replaced. Invalid resource behavior is unmeasured.
        var replacement=TrialCalls.Create(request.Name,request.Label);
        if(SceneReset==null)throw new InvalidOperationException("Script replacement requires its scene-reset host");
        SceneReset(engine);
        engine.ScriptStack.Clear();engine.Script=replacement;engine.ScriptStack.Push(replacement);
        Requests.Remove(engine);
        return true;
    }
}
