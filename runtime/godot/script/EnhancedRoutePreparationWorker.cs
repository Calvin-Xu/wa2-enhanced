// SPDX-License-Identifier: MIT
// Isolated preparation-process driver. All script commands use their real hosts;
// this class supplies ordinary input and a bounded accelerated update cadence.
using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using IOFile = System.IO.File;

public static class EnhancedRoutePreparationWorker
{
    public const string ReceiptName = "receipt.json";
    public const string CheckpointName = "checkpoint.sav";
    public const string InitialSystemName = "initial-system.sav";
    private const long SystemLength = 0x26a000;
    private const int MaximumTicks = 2_000_000;
    private const int MaximumSystemWrites = 100_000;
    private static Session current;
    public static bool Active => current != null;

    public sealed class SystemWrite
    {
        public int Sequence { get; set; }
        public int Index { get; set; }
        public int Before { get; set; }
        public int Value { get; set; }
        public string Origin { get; set; } = "";
        public string Script { get; set; } = "";
        public uint Cursor { get; set; }
        public uint? Function { get; set; }
        public string ChoiceSiteId { get; set; }
    }

    public sealed class Receipt
    {
        public int Version { get; set; } = 1;
        public bool Success { get; set; }
        public string Status { get; set; } = "failed";
        public string RequestId { get; set; } = "";
        public string Component { get; set; } = "";
        public string CheckpointSha256 { get; set; }
        public string InitialSystemSha256 { get; set; }
        public string SystemSha256 { get; set; }
        public int ChoiceCount { get; set; }
        public string TargetScript { get; set; } = "";
        public uint TargetCursor { get; set; }
        public uint? TargetChoiceOffset { get; set; }
        public int Depth { get; set; }
        public int LogicalTicks { get; set; }
        public long ElapsedMilliseconds { get; set; }
        public string Error { get; set; }
        public Dictionary<int, int> AppliedInitialSystemFlags { get; set; } = new();
        public SystemWrite[] SystemWrites { get; set; } = Array.Empty<SystemWrite>();
    }

    private sealed class Session
    {
        internal Wa2EngineMain Engine;
        internal string Directory, SystemPath;
        internal EnhancedRouteCatalog.Catalog Catalog;
        internal EnhancedRouteCatalog.JumpRequest Request;
        internal readonly Stopwatch Clock = Stopwatch.StartNew();
        internal readonly List<SystemWrite> Writes = new();
        internal readonly HashSet<Wa2Script> Authenticated = new();
        internal readonly Dictionary<string, EnhancedRouteCatalog.ScriptRef> Sources = new(StringComparer.Ordinal);
        internal int ChoiceCount, Ticks, OriginalSkipPolicy, ClockStart;
        internal long LastProgressMilliseconds;
        internal string LastProgressIdentity, InitialSystemHash, ChoosingSite;
        internal bool ApplyingHistory, Reached, Finished, PrivateProfileValidated;
        internal Wa2Script TargetOwner;
    }

    // The coordinator has already created and admitted a separate private
    // profile. Refuse any save path outside this job's exact component directory.
    public static void Begin(Wa2EngineMain engine, string jobDirectory, EnhancedRouteCatalog.JumpRequest request)
    {
        if (current != null) throw new InvalidOperationException("Route preparation already owns this process");
        string directory = CheckedDirectory(jobDirectory);
        var session = new Session { Engine = engine, Directory = directory, Request = request };
        current = session;
        try
        {
            if (engine == null || engine != Wa2EngineMain.Engine || engine.CoreFault != null ||
                engine.AdvMain == null || engine.UiMgr == null || engine.SysSav == null)
                throw new InvalidOperationException("Preparation requires the initialized active engine");
            if (DisplayServer.GetName() != "headless" || AudioServer.GetDriverName() != "Dummy")
                throw new InvalidOperationException("Preparation requires headless display and Dummy audio");
            session.Catalog = EnhancedRouteCatalog.Load();
            session.Request = session.Catalog.ValidateJumpRequest(request);
            if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") != session.Request.Component)
                throw new InvalidDataException("Preparation component differs from request");
            string expectedSave = Path.Combine(directory, "profile", session.Request.Component, "save");
            if (!SamePath(CheckedDirectory(engine.SavPath), CheckedDirectory(expectedSave)))
                throw new InvalidDataException("Preparation engine does not own this job's private profile");
            session.SystemPath = Path.Combine(expectedSave, "sys.sav");
            NoLink(session.SystemPath);
            if (engine.SysSav.GetLength() != (ulong)SystemLength || new FileInfo(session.SystemPath).Length != SystemLength)
                throw new InvalidDataException("Preparation system-save size");
            session.PrivateProfileValidated = true;
            if (IOFile.Exists(Path.Combine(directory, ReceiptName)) || IOFile.Exists(Path.Combine(directory, CheckpointName)) ||
                IOFile.Exists(Path.Combine(directory, InitialSystemName)))
                throw new InvalidDataException("Preparation job already contains results");
            if (engine.IsMoviePending) throw new InvalidOperationException("Preparation entry still owns a movie");

            foreach (var source in session.Catalog.Scripts.Where(s => s.Component == session.Request.Component))
                session.Sources.Add(source.Script, source);
            // Authenticate target and every referenced choice before starting.
            foreach (string script in session.Request.ChoicePrefix.Select(c => c.Script)
                .Append(session.Request.EntryScript).Append(session.Request.TargetScript).Distinct())
            {
                var source = session.Catalog.GetScript(session.Request.Component, script);
                Authenticate(new Wa2Script(script), source);
            }
            foreach (var pick in session.Request.ChoicePrefix)
                foreach (var item in session.Catalog.GetChoiceSite(pick.SiteId).Items)
                    _ = session.Catalog.GetChoiceLabel(pick.SiteId, item.Index);
            if (session.Request.TargetChoiceOffset is uint offset)
                foreach (var item in session.Catalog.GetChoiceSite(session.Request.TargetScript + ":" + offset).Items)
                    _ = session.Catalog.GetChoiceLabel(session.Request.TargetScript + ":" + offset, item.Index);

            // The immutable baseline precedes every observed seed or script
            // write; replaying the receipt's entire chain must reach final SYS.
            engine.SysSav.Flush();
            IOFile.Copy(session.SystemPath, Path.Combine(directory, InitialSystemName), false);
            session.InitialSystemHash = HashFile(Path.Combine(directory, InitialSystemName), SystemLength);
            session.ApplyingHistory = true;
            try
            {
                foreach (var flag in session.Request.InitialSystemFlags.OrderBy(p => p.Key))
                    engine.WirtSysFlag(flag.Key, flag.Value);
            }
            finally { session.ApplyingHistory = false; }
            if (session.Request.RouteId.Length != 0)
                foreach (var requirement in session.Catalog.GetRoute(session.Request.RouteId).HistoryRequirements)
                    if (engine.ReadSysFlag(requirement.Key) != requirement.Value)
                        throw new InvalidDataException("Preparation history requirement is unsatisfied: SYS" + requirement.Key);
            engine.SysSav.Flush();
            session.OriginalSkipPolicy = engine.SkipState.Policy;
            session.ClockStart = engine.CoreLogicalNow;
            engine.StartScript(session.Request.EntryScript);
            EnhancedRouteHistory.Begin(engine, session.Request);
            engine.UiMgr.OpenGame();
            engine.StopAutoMode();
            WriteStatus(session);
        }
        catch (Exception error) { Finish(session, false, "failed", error); }
    }

    // Called immediately before EACH frame's ParseCmd, including an SCall child
    // in the same outer pump. False freezes the VM without substituting a result.
    public static bool BeforeParse(Wa2EngineMain engine, Wa2Script script)
    {
        var session = current;
        if (session == null || session.Engine != engine) return true;
        if (session.Finished || session.Reached) return false;
        try
        {
            if (script == null || engine.Script != script) throw new InvalidDataException("Preparation parse owner");
            bool firstVisit = session.Authenticated.Add(script);
            if (firstVisit && session.Sources.TryGetValue(script.ScriptName, out var source))
                Authenticate(script, source);
            if (firstVisit && session.Request.TargetChoiceOffset == null && script.ScriptName == session.Request.TargetScript)
            {
                if (script.ScriptPos != session.Request.TargetLabelZeroOffset || script.Command != null)
                    throw new InvalidDataException("Target script was entered after its requested beginning");
                if (session.ChoiceCount != session.Request.ChoicePrefix.Length)
                    throw new InvalidDataException("Target script arrived before its choice prefix");
                // Normally the outer pump does this after its final frame. A
                // stopped child must receive that same read-slot handoff now.
                engine.SetScriptIdx(script.ScriptName);
                session.TargetOwner = script;
                session.Reached = true;
                return false;
            }
            return true;
        }
        catch (Exception error)
        {
            Finish(session, false, "failed", error);
            return false;
        }
    }

    // The worker owns GAME advancement only. Independent Godot child updates,
    // async resource loading and ordinary presentation callbacks remain live.
    public static bool Process(Wa2EngineMain engine, double delta)
    {
        var session = current;
        if (session == null || session.Engine != engine) return false;
        if (session.Finished) return true;
        try
        {
            if (IOFile.Exists(Path.Combine(session.Directory, "cancel")))
            { Finish(session, false, "cancelled", new OperationCanceledException("Preparation cancelled")); return true; }
            if (session.Clock.Elapsed > TimeSpan.FromMinutes(30) || session.Ticks >= MaximumTicks)
                throw new TimeoutException("Preparation bounded replay budget exhausted");
            if (engine.CoreFault != null) throw new InvalidOperationException("Preparation interpreter fault", engine.CoreFault);
            var batch = Stopwatch.StartNew();
            for (int i = 0; i < 64 && batch.ElapsedMilliseconds < 8 && !session.Finished; i++)
            {
                if (engine.State != Wa2EngineMain.GameState.GAME || engine.Script == null)
                    throw new InvalidDataException("Scenario ended before the requested boundary");
                if (!session.Reached) ObserveChoice(session);
                if (session.Reached && Settled(engine))
                { Accept(session); break; }

                // This is the original unread-skip policy in this private
                // process, not a command/readiness or script operand override.
                engine.SkipState.Policy = 1;
                engine.SkipMode = true;
                engine.Skipping = true;
                if (!session.Reached && !engine.AdvMain.SelectMessageContainer.Visible &&
                    !engine.IsMoviePending && engine.UiMgr.UiQueue.Count > 0 &&
                    engine.UiMgr.UiQueue.Peek() == engine.AdvMain)
                {
                    engine.InputHost.QueueAdvance();
                    engine.ClickAdv(false);
                }
                // Async movies must actually load/play/finish. Calendar and
                // other scene hosts similarly retain their own completion.
                session.Ticks++;
                int now = unchecked(session.ClockStart + (int)((long)session.Ticks * 1000 / 60));
                engine.AdvanceScheduledGame(now, 1);
                if (engine.CoreFault != null) throw new InvalidOperationException("Preparation interpreter fault", engine.CoreFault);
                TrackProgress(session);
                if (engine.IsMoviePending || (engine.UiMgr.UiQueue.Count > 0 && engine.UiMgr.UiQueue.Peek() != engine.AdvMain))
                    break;
            }
            long idleBudget = engine.IsMoviePending ? 600_000 : 180_000;
            if (session.Clock.ElapsedMilliseconds - session.LastProgressMilliseconds > idleBudget)
                throw new TimeoutException("Preparation subsystem made no bounded progress");
            if (!session.Finished && session.Clock.ElapsedMilliseconds / 1000 != lastStatusSecond)
            { lastStatusSecond = session.Clock.ElapsedMilliseconds / 1000; WriteStatus(session); }
        }
        catch (Exception error) { Finish(session, false, "failed", error); }
        return true;
    }

    private static long lastStatusSecond = -1;

    private static void ObserveChoice(Session session)
    {
        var engine = session.Engine;
        var script = engine.Script;
        if (script.Command?.Function != 209 || script.Command.Wait != "choice" || script.Command.Result != null) return;
        if (script.ScriptPos < 8) throw new InvalidDataException("Choice cursor underflow");
        string siteId = script.ScriptName + ":" + (script.ScriptPos - 8);
        var site = session.Catalog.GetChoiceSite(siteId);
        Authenticate(script, session.Catalog.GetScript(session.Request.Component, site.Script));
        ValidateChoice(session, site);
        if (session.ChoiceCount == session.Request.ChoicePrefix.Length)
        {
            if (session.Request.TargetChoiceOffset != site.Offset || session.Request.TargetScript != site.Script)
                throw new InvalidDataException("An unplanned choice precedes the target: " + siteId);
            session.TargetOwner = script;
            session.Reached = true;
            return;
        }
        var pick = session.Request.ChoicePrefix[session.ChoiceCount];
        if (pick.SiteId != siteId || pick.Script != script.ScriptName || pick.Offset != site.Offset)
            throw new InvalidDataException("Choice prefix diverged at " + siteId);
        if (!Settled(engine)) return;
        if (pick.SelectedIndex < 0 || pick.SelectedIndex >= engine.SelectItems.Count)
            throw new InvalidDataException("Choice selection bounds");
        var item = engine.SelectItems[pick.SelectedIndex];
        if (EnhancedRouteHistory.Read(engine, item.V1) != item.V2)
            throw new InvalidDataException("Registered prefix selects a disabled choice: " + siteId);
        session.ChoosingSite = siteId;
        try { engine.AdvMain.OnSelectMessageButtonDown(pick.SelectedIndex); }
        finally { session.ChoosingSite = null; }
        session.ChoiceCount++;
    }

    private static void ValidateChoice(Session session, EnhancedRouteCatalog.ChoiceSite site)
    {
        var engine = session.Engine;
        if (site.Component != session.Request.Component || site.ChoiceSlot != engine.SelectIdx ||
            site.Items.Length != engine.SelectItems.Count || !engine.AdvMain.SelectMessageContainer.Visible)
            throw new InvalidDataException("Choice construction differs at " + site.Id);
        foreach (var expected in site.Items)
        {
            var actual = engine.SelectItems[expected.Index];
            int requirement = expected.RequiredFlagValue ?? Evaluate(expected.RequiredFlagExpression, engine, 0);
            if (actual.Text != session.Catalog.GetChoiceLabel(site.Id, expected.Index) || actual.V1 != expected.FlagIndex ||
                actual.V2 != requirement || actual.V3 != expected.Style)
                throw new InvalidDataException("Choice item differs at " + site.Id + "/" + expected.Index);
        }
    }

    private static int Evaluate(EnhancedRouteCatalog.ChoiceExpression expression, Wa2EngineMain engine, int depth)
    {
        if (expression == null || depth > 16) throw new InvalidDataException("Choice expression bounds");
        if (expression.Op == "integer" && expression.Value.HasValue) return expression.Value.Value;
        if (expression.Op == "chapter_global" && expression.Index is int index && index >= 0 && index < engine.GameFlags.Length)
            return engine.GameFlags[index];
        int left = Evaluate(expression.Left, engine, depth + 1), right = Evaluate(expression.Right, engine, depth + 1);
        return expression.Op switch
        {
            "less_than" => left < right ? 1 : 0,
            "greater_than" => left > right ? 1 : 0,
            "logical_or" => left != 0 || right != 0 ? 1 : 0,
            "add_int32" => unchecked(left + right),
            _ => throw new InvalidDataException("Unsupported catalog choice expression")
        };
    }

    private static bool Settled(Wa2EngineMain engine) => !engine.ScreenFade.Active && !engine.HasSceneAnimation &&
        !engine.WaitTimer.IsActive() && !engine.IsMoviePending && !engine.Motion.Data.Transition &&
        !engine.Motion.AnyScriptMotion && engine.UiMgr.UiQueue.Count > 0 && engine.UiMgr.UiQueue.Peek() == engine.AdvMain;

    private static void Authenticate(Wa2Script script, EnhancedRouteCatalog.ScriptRef source)
    {
        if (script.ScriptName != source.Script || script.BnrSha256 != source.BinaryHash || script.TextSha256 != source.TextHash ||
            !script.Points.TryGetValue(0, out uint start) || start != source.LabelZeroOffset)
            throw new InvalidDataException("Installed route source differs: " + source.Script);
    }

    public static void ObserveSystemWrite(int index, int value)
    {
        var session = current;
        if (session == null || session.Finished || session.Engine != Wa2EngineMain.Engine) return;
        if (session.Writes.Count >= MaximumSystemWrites) throw new InvalidDataException("Preparation system-write budget");
        var script = session.Engine.Script;
        session.Writes.Add(new SystemWrite { Sequence = session.Writes.Count, Index = index,
            Before = session.Engine.ReadSysFlag(index), Value = value,
            Origin = session.ApplyingHistory ? "history" : session.ChoosingSite != null ? "choice" : "script",
            Script = script?.ScriptName ?? "", Cursor = script?.ScriptPos ?? 0, Function = script?.Command?.Function,
            ChoiceSiteId = session.ChoosingSite });
    }

    private static void Accept(Session session)
    {
        var engine = session.Engine;
        if (session.TargetOwner != engine.Script || session.ChoiceCount != session.Request.ChoicePrefix.Length)
            throw new InvalidDataException("Preparation target owner or prefix changed");
        if (session.Request.TargetChoiceOffset is uint choice)
        {
            if (engine.Script.ScriptPos != choice + 8 || engine.Script.Command?.Function != 209 ||
                engine.Script.Command.Wait != "choice" || engine.Script.Command.Result != null)
                throw new InvalidDataException("Preparation choice is no longer unanswered");
        }
        else if (engine.Script.ScriptPos != session.Request.TargetLabelZeroOffset || engine.Script.Command != null)
            throw new InvalidDataException("Preparation script start advanced");
        engine.StopSkip();
        engine.Skipping = false;
        engine.SkipState.Policy = session.OriginalSkipPolicy;
        engine.StopAutoMode();
        engine.InputHost.Data.QueuedInputA = engine.InputHost.Data.QueuedInputB = 0;
        engine.GameSav.SaveChartCheckpoint(Path.Combine(session.Directory, CheckpointName));
        engine.SysSav.Flush();
        Finish(session, true, "ready", null);
    }

    private static void TrackProgress(Session session)
    {
        var engine = session.Engine;
        string identity = engine.Script?.ScriptName + ":" + engine.Script?.ScriptPos + ":" + session.ChoiceCount;
        if (identity != session.LastProgressIdentity)
        { session.LastProgressIdentity = identity; session.LastProgressMilliseconds = session.Clock.ElapsedMilliseconds; }
    }

    private static void Finish(Session session, bool success, string status, Exception error)
    {
        if (session.Finished) return;
        // Keep the worker lease active through shutdown so no normal gameplay
        // or mining starts after the final preparation boundary.
        session.Finished = true;
        try
        {
            if (session.PrivateProfileValidated) session.Engine.SysSav.Flush();
            var receipt = new Receipt { Success = success, Status = status, RequestId = session.Request?.RequestId ?? "",
                Component = session.Request?.Component ?? "", ChoiceCount = session.ChoiceCount,
                TargetScript = session.Engine?.Script?.ScriptName ?? "", TargetCursor = session.Engine?.Script?.ScriptPos ?? 0,
                TargetChoiceOffset = session.Request?.TargetChoiceOffset, Depth = session.Engine?.ScriptStack.Count ?? 0,
                LogicalTicks = session.Ticks, ElapsedMilliseconds = session.Clock.ElapsedMilliseconds,
                InitialSystemSha256 = session.InitialSystemHash, Error = error?.ToString(),
                AppliedInitialSystemFlags = session.Request?.InitialSystemFlags == null ? new() : new(session.Request.InitialSystemFlags),
                SystemWrites = session.Writes.ToArray() };
            if (success)
            {
                receipt.CheckpointSha256 = HashFile(Path.Combine(session.Directory, CheckpointName), 64L << 20, exact: false);
                receipt.SystemSha256 = HashFile(session.SystemPath, SystemLength);
            }
            AtomicJson(Path.Combine(session.Directory, ReceiptName), receipt);
        }
        catch (Exception publication)
        {
            success = false;
            try { WriteFailure(session.Directory, session.Request?.RequestId ?? "", "Preparation publication failed: " + publication); }
            catch (Exception finalError) { GD.PrintErr("Route preparation receipt failure: ", finalError.Message); }
        }
        session.Engine?.GetTree()?.Quit(success ? 0 : status == "cancelled" ? 2 : 1);
    }

    public static void WriteFailure(string jobDirectory, string requestId, string error)
        => AtomicJson(Path.Combine(CheckedDirectory(jobDirectory), ReceiptName),
            new Receipt { RequestId = requestId ?? "", Error = error ?? "Preparation failed" });

    private static void WriteStatus(Session session)
        => AtomicJson(Path.Combine(session.Directory, "status.json"), new { Version = 1, session.Request.RequestId,
            Status = session.Reached ? "capturing" : "replaying", session.ChoiceCount,
            Script = session.Engine.Script?.ScriptName, Cursor = session.Engine.Script?.ScriptPos,
            LogicalTicks = session.Ticks, ElapsedMilliseconds = session.Clock.ElapsedMilliseconds });

    private static string CheckedDirectory(string path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) throw new InvalidDataException("Absolute preparation directory required");
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Directory.Exists(full)) throw new DirectoryNotFoundException("Preparation directory missing");
        for (var item = new DirectoryInfo(full); item != null; item = item.Parent)
            if (item.LinkTarget != null) throw new InvalidDataException("Preparation directory contains a link");
        return full;
    }
    private static bool SamePath(string first, string second) => string.Equals(first, second, StringComparison.Ordinal);
    private static void NoLink(string path)
    { if (new FileInfo(path).LinkTarget != null) throw new InvalidDataException("Preparation result is a link"); }
    private static string HashFile(string path, long length, bool exact = true)
    {
        NoLink(path);
        using var input = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read);
        if (input.Length <= 0 || (exact ? input.Length != length : input.Length > length)) throw new InvalidDataException("Preparation output size");
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }
    private static void AtomicJson<T>(string path, T value)
    {
        NoLink(path);
        string pending = path + ".pending-" + Guid.NewGuid().ToString("N");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value, new JsonSerializerOptions { WriteIndented = true });
        using (var stream = new FileStream(pending, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None))
        { stream.Write(bytes); stream.Flush(true); }
        IOFile.Move(pending, path, true);
    }
}
