// SPDX-License-Identifier: MIT
// A saved CC scenario context, separate from the persistent progress bank.
// Only the scenario's first-pass SYS5 read is projected; writes remain real.
using Godot;
using System;
using System.IO;
using System.Runtime.CompilerServices;

public static class EnhancedRouteHistory
{
    private sealed class FirstClosingPass { }
    private static readonly ConditionalWeakTable<Wa2EngineMain, FirstClosingPass> Contexts = new();

    public static bool IsFirstClosingPass(Wa2EngineMain engine)
        => engine != null && Contexts.TryGetValue(engine, out _);

    public static int Read(Wa2EngineMain engine, int index)
    {
        ArgumentNullException.ThrowIfNull(engine);
        return index == 5 && IsFirstClosingPass(engine) ? 0 : engine.ReadSysFlag(index);
    }

    // Called after StartScript: that ordinary root operation first clears any
    // older chart context. Only an authenticated CC recipe can begin this one.
    public static void Begin(Wa2EngineMain engine, EnhancedRouteCatalog.JumpRequest request)
    {
        RequireOwner(engine);
        var catalog = EnhancedRouteCatalog.Load();
        var canonical = catalog.ValidateJumpRequest(request);
        Clear(engine);
        if (canonical.Component != "base" || string.IsNullOrEmpty(canonical.RouteId)) return;
        var route = catalog.GetRoute(canonical.RouteId);
        if (route.Chapter != "CC") return;
        if (engine.Script == null || engine.Script.ScriptName != canonical.EntryScript ||
            engine.Script.Command != null || !engine.Script.Points.TryGetValue(0, out uint start) ||
            engine.Script.ScriptPos != start)
            throw new InvalidOperationException("CC route context requires its fresh registered entry");
        Restore(engine, true);
    }

    public static void Clear(Wa2EngineMain engine)
    {
        if (engine != null) Contexts.Remove(engine);
    }

    // Called only after the actual profile write has succeeded. Coda's genuine
    // SYS5=1 handoff ends this view even when that bit was already unlocked.
    public static void ObserveWrite(Wa2EngineMain engine, int index, int value)
    {
        if (index == 5 && value == 1) Clear(engine);
    }

    public static void Validate(bool firstClosingPass, string component, string activeScript)
    {
        if (firstClosingPass && (component != "base" || !ClosingScript(activeScript)))
            throw new InvalidDataException("CC route context is outside its Base closing-chapter frame");
    }

    // The VM installs its restored stack before restoring this context. A
    // regular/older slot supplies false and therefore clears a prior chart view.
    public static void Restore(Wa2EngineMain engine, bool firstClosingPass)
    {
        RequireOwner(engine);
        Validate(firstClosingPass, OS.GetEnvironment("WA2_TRIAL_COMPONENT"), engine.Script?.ScriptName);
        Clear(engine);
        if (firstClosingPass) Contexts.Add(engine, new FirstClosingPass());
    }

    private static void RequireOwner(Wa2EngineMain engine)
    {
        if (engine == null || !ReferenceEquals(engine, Wa2EngineMain.Engine))
            throw new InvalidOperationException("CC route context requires its active engine owner");
    }

    private static bool ClosingScript(string name)
    {
        if (name == null || name.Length < 4 || name.Length > 64 || name[0] != '2') return false;
        for (int i = 1; i < 4; i++) if (name[i] < '0' || name[i] > '9') return false;
        if (name.Length == 4) return true;
        if (name.Length == 5 || name[4] != '_') return false;
        for (int i = 5; i < name.Length; i++)
            if (!(name[i] is >= '0' and <= '9' or >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_')) return false;
        return true;
    }
}
