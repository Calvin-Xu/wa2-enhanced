// SPDX-License-Identifier: MIT
// Independently authored quit coordinator. Included only with the native audio
// extension: no managed playback wrappers, fixed drain delay or forced GC.
using Godot;
using System;
using System.IO;
using System.Text.Json;

public partial class TrialQuit : Node
{
    private static TrialQuit active;
    private bool requested, audioAcknowledged;
    private string reason;
    public override void _EnterTree()
    {
        TrialBgmSequence.EnsureLoaded();
        active = this;
        ProcessMode = ProcessModeEnum.Always;
        GetTree().AutoAcceptQuit = false;
    }
    public override void _ExitTree() { active = null; }
    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) Request(this, "window_close");
    }
    private void Log(object value)
    {
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1") return;
        string folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        Directory.CreateDirectory(folder);
        System.IO.File.AppendAllText(Path.Combine(folder, "ordinary-quit.jsonl"), JsonSerializer.Serialize(value)+"\n");
    }
    public static void Request(Node caller, string reason)
    {
        if (active == null) { caller.GetTree().Quit(); return; }
        if (active.requested) return;
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1")
            caller.GetTree().Root.GetNode("NativePlayerSession").Call("FlushProfile");
        active.reason = reason;
        active.requested = true;
        var e = Wa2EngineMain.Engine;
        active.Log(new {kind="quit_requested", reason, ticks_usec=Time.GetTicksUsec(),
            script=e?.Script?.ScriptName, line=e?.CurMessageIdx,
            movie_playing=e?.VideoPlayer?.IsPlaying, movie_open=e?.VideoPlayer?.IsOpen()});
        // Freeze new scenario/UI work, while this autoload and audio-server
        // cleanup continue to receive normal process frames.
        var scene = caller.GetTree().CurrentScene;
        if (scene != null) scene.ProcessMode = ProcessModeEnum.Disabled;
        // ProcessMode prevents future Godot callbacks, but a scheduler catchup
        // burst already on this stack can still dispatch another update. Enter
        // the existing inactive application state now so its normal state guard
        // also stops that burst. Interpreter frames/results are left untouched.
        if (e != null) e.State = Wa2EngineMain.GameState.NONE;
        // Snapshot all playback IDs before closing the movie's audio player.
        active.audioAcknowledged = TrialAudioShutdown.Step(active, "stop-raw-ack");
        e?.VideoPlayer?.Close();
    }
    public override void _Process(double delta)
    {
        if (!requested) return;
        try
        {
            if (!audioAcknowledged)
                audioAcknowledged = TrialAudioShutdown.Step(this, "stop-raw-ack");
            if (!audioAcknowledged) return;
            // Optional presentation lifecycle: ordinary/non-Enhanced hosts
            // keep this coordinator without a dependency on Enhanced sources.
            var preparation = GetTree().Root.GetNodeOrNull<Node>("EnhancedMacWindowLifecycle");
            if (preparation != null && preparation.HasMethod("PrepareForQuit"))
            {
                using var prepared = preparation.Call("PrepareForQuit");
                if (prepared.VariantType != Variant.Type.Bool)
                    throw new InvalidOperationException("Native window quit preparation returned a non-boolean result");
                if (!prepared.AsBool()) return;
            }
            Log(new {kind="quit_completed", reason, ticks_usec=Time.GetTicksUsec()});
            SetProcess(false);
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            Log(new {kind="quit_failed", reason, error=ex.ToString()});
            GD.PushError(ex.ToString());
            GetTree().Quit(87);
        }
    }
}
