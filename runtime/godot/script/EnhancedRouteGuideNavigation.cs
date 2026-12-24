// SPDX-License-Identifier: MIT
// Convenience entry to ordinary chapter/story starts. Never prepares a route,
// loads a chart checkpoint, supplies prior choices or merges progress.
using Godot;
using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using File = System.IO.File;

public static class EnhancedRouteGuideNavigation
{
    private static bool pending;
    public static bool IsPending => pending;

    public static string ActionLabel(string component) =>
        component == OS.GetEnvironment("WA2_TRIAL_COMPONENT") ? "最初から" :
        component == "base" ? "本編へ" : "Special Contentsへ";

    public static bool IsOrdinaryEntry(string component, string script) => component switch
    {
        "base" => script is "1001" or "2001" or "3001",
        "special" => script is "4000" or "6001" or "6101" or
            "5400" or "5000" or "5300" or "5200" or "5100" or
            "7300" or "7000" or "7100" or "7200",
        _ => false
    };

    public static bool CanStart(Wa2EngineMain engine, string component, string entryScript, out string reason)
    {
        reason = "";
        if (pending) { reason = "開始しています…"; return false; }
        if (!IsOrdinaryEntry(component, entryScript))
        { reason = "章・作品の最初からのみ開始できます。"; return false; }
        if (!EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree() ||
            engine.CoreFault != null || engine.SysSav == null ||
            !GodotObject.IsInstanceValid(engine.UiMgr?.TitleMenu))
        { reason = "現在の場面から開始できません。"; return false; }
        if (engine.State is not (Wa2EngineMain.GameState.TITLE or Wa2EngineMain.GameState.GAME) ||
            engine.ReplayMode != 0)
        { reason = "タイトルに戻ってから開始してください。"; return false; }
        if (engine.State == Wa2EngineMain.GameState.GAME &&
            (engine.IsMoviePending || engine.WaitTimer.IsActive() || engine.ScreenFade.Active ||
             engine.HasSceneAnimation || engine.Motion.Data.Transition || engine.Motion.AnyScriptMotion ||
             engine.UiMgr.UiQueue.Count == 0 || engine.UiMgr.UiQueue.Peek() != engine.AdvMain ||
             (engine.AdvMain.State != Wa2AdvMain.AdvState.WAIT_CLICK &&
              !engine.AdvMain.SelectMessageContainer.Visible)))
        { reason = "場面の切り替えが終わってから開始してください。"; return false; }
        if (engine.State == Wa2EngineMain.GameState.TITLE &&
            (!engine.UiMgr.TitleMenu.Visible || engine.UiMgr.TitleMenu.HasPendingTransition || engine.UiMgr.UiQueue.Count == 0 ||
             engine.UiMgr.UiQueue.Peek() != engine.UiMgr.TitleMenu))
        { reason = "タイトルに戻ってから開始してください。"; return false; }

        if (component != OS.GetEnvironment("WA2_TRIAL_COMPONENT"))
        {
            if (engine.State != Wa2EngineMain.GameState.TITLE)
            { reason = "タイトルに戻ってから切り替えてください。"; return false; }
            try { CheckOtherInstallation(component); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or
                JsonException or InvalidOperationException or ArgumentException)
            { reason = "切り替え先のインストール先を設定で確認してください。"; return false; }
            return true; // The destination's ordinary title enforces its own availability.
        }

        if (component == "base")
        {
            var policy = ReadPolicy(engine);
            if (entryScript == "2001" && !policy.ChapterSelection || entryScript == "3001" && !policy.Coda)
            { reason = "この章はまだ解放されていません。"; return false; }
        }
        return true;
    }

    /// <summary>
    /// The caller confirms abandonment of unsaved gameplay and keeps its modal
    /// chart open while awaiting this task. A component change opens the ordinary
    /// title only; there is intentionally no persisted destination request.
    /// </summary>
    public static async Task<bool> StartAsync(Wa2EngineMain engine, string component, string entryScript,
        Func<bool> ownsRequest)
    {
        if (!CanStart(engine, component, entryScript, out string reason))
            throw new InvalidOperationException(reason);
        pending = true;
        bool restarting = false;
        try
        {
            if (component != OS.GetEnvironment("WA2_TRIAL_COMPONENT"))
            {
                // Validate again immediately before a real restart. This read
                // does not create a profile or alter its installation metadata.
                CheckOtherInstallation(component);
                EnhancedOfflineJob.Cancel();
                EnhancedBacklogWindow.CloseForSession(engine);
                EnhancedEnglishPanel.CloseForSession(engine);
                OS.SetRestartOnExit(true, EnhancedRuntime.RestartArguments(component));
                TrialQuit.Request(engine, "enhanced_route_guide_component_switch");
                restarting = true;
                return true;
            }

            var title = engine.UiMgr.TitleMenu;
            if (engine.State == Wa2EngineMain.GameState.GAME)
            {
                // Use the regular return-to-title and start callbacks, including
                // ordinary cleanup, animations and current persistent flags.
                // Normal title/music/read bookkeeping is not a zero-write mode.
                engine.UiMgr.OpenTitleMenu();
            }
            await WaitFor(engine, () => engine.State == Wa2EngineMain.GameState.TITLE &&
                engine.UiMgr.UiQueue.TryPeek(out var top) && top == title &&
                title.IsVisibleInTree() && !title.HasPendingTransition && !title.AnimationPlayer.IsPlaying() &&
                (component != "special" || title.SpecialPages?.IsVisibleInTree() == true),
                "タイトルの切り替えが完了しませんでした。", ownsRequest);
            // The chart can close or be replaced during the title animation.
            // A retired request must not start a story in the next overlay.
            if (!ownsRequest()) return false;

            // Recheck the actual current policy at activation; never fabricate
            // a prerequisite or install the chart's first-pass CC context.
            if (component == "base")
            {
                var policy = ReadPolicy(engine);
                if (entryScript == "2001" && !policy.ChapterSelection || entryScript == "3001" && !policy.Coda)
                    throw new InvalidOperationException("この章はまだ解放されていません。");
                if (entryScript == "1001") title.OnIcButtonDown();
                else if (entryScript == "2001") title.OnCCButtonDown();
                else title.OnCodeaButtonDown();
            }
            else title.StartSpecialScript(entryScript);

            await WaitFor(engine, () => engine.State == Wa2EngineMain.GameState.GAME &&
                engine.Script?.ScriptName == entryScript,
                "章・作品を開始できませんでした。");
            return true;
        }
        catch (OperationCanceledException) { return false; }
        finally { if (!restarting) pending = false; }
    }

    private static async Task WaitFor(Wa2EngineMain engine, Func<bool> ready, string error, Func<bool> ownsRequest = null)
    {
        var timer = Stopwatch.StartNew();
        while (true)
        {
            if (ownsRequest != null && !ownsRequest()) throw new OperationCanceledException();
            if (!GodotObject.IsInstanceValid(engine) || !engine.IsInsideTree() || !ReferenceEquals(engine, Wa2EngineMain.Engine) ||
                engine.CoreFault != null || timer.Elapsed > TimeSpan.FromSeconds(15))
                throw new InvalidOperationException(error);
            if (ready()) return;
            await engine.ToSignal(engine.GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private static NativeTitlePolicy ReadPolicy(Wa2EngineMain engine)
    {
        ulong cursor = engine.SysSav.GetPosition();
        try { return NativeTitlePolicy.Read(engine.ReadSysFlag); }
        finally { engine.SysSav.Seek(cursor); }
    }

    private static void CheckOtherInstallation(string component)
    {
        if (component is not ("base" or "special")) throw new InvalidDataException("Component");
        string root = EnhancedRuntime.ProfileRoot ?? OS.GetUserDataDir();
        string folder = Path.Combine(PlayerProfile.CanonicalDirectory(root), component);
        if (new DirectoryInfo(folder).LinkTarget != null) throw new InvalidDataException("Profile link");
        string path = Path.Combine(folder, "profile.json");
        var info = new FileInfo(path);
        if (!info.Exists || info.LinkTarget != null || info.Length is < 2 or > 16384)
            throw new InvalidDataException("Profile metadata");
        using var record = JsonDocument.Parse(File.ReadAllBytes(path));
        var value = record.RootElement;
        if (value.ValueKind != JsonValueKind.Object ||
            !value.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String ||
            schema.GetString() != PlayerProfile.Schema ||
            !value.TryGetProperty("component", out var componentValue) || componentValue.ValueKind != JsonValueKind.String ||
            componentValue.GetString() != component ||
            !value.TryGetProperty("data_directory", out var dataValue) || dataValue.ValueKind != JsonValueKind.String)
            throw new InvalidDataException("Profile identity");
        string data = dataValue.GetString();
        if (string.IsNullOrWhiteSpace(data) || !Path.IsPathFullyQualified(data))
            throw new InvalidDataException("Installation path");
        data = PlayerProfile.CanonicalDirectory(data);
        if (!Directory.Exists(data) || !File.Exists(Path.Combine(data, "script.pak")) ||
            PlayerProfile.Overlap(folder, data))
            throw new InvalidDataException("Installation missing");
    }
}
