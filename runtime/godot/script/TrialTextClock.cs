// SPDX-License-Identifier: MIT
// Independently authored, opt-in scalar observation. No gameplay state is changed.
using Godot;
using System.IO;
using System.Text.Json;

public static class TrialTextClock
{
    private static readonly bool autoClock = OS.GetEnvironment("WA2_TRIAL_AUTO_CLOCK") == "1";
    private static readonly bool enabled = autoClock || OS.GetEnvironment("WA2_TRIAL_TEXT_CLOCK") == "1";
    private static StreamWriter output;
    private static ulong started;
    private static int samples;
    private static bool finished;
    private static object before;
    private static object State(Wa2EngineMain e) => new {
        ticks_usec=Time.GetTicksUsec(), script=e.Script?.ScriptName,
        line=e.CurMessageIdx, state=(int)e.AdvMain.State,
        segment=e.AdvMain.TextLabel.Segment, parse_mode=e.AdvMain.ParseMode,
        progress=e.AdvMain.TextProgress, preference=e.Prefs.GetMsgWait(),
        demo=e.DemoMode, auto=e.AutoMode, advance_signal=e.ClickedInWait,
        frame_time=e.FrameTime, accumulated_delta=e.FrameDelta,
        auto_counter=e.InputHost.Data.Policy.auto_counter,
        auto_limit=e.Prefs.GetConfig("auto_max"), voice_enabled=e.Prefs.GetConfig("voice"),
        voice_owned=e.SoundMgr.GetVoicePlayer(0).Stream!=null,
        voice_playing=e.SoundMgr.GetVoicePlayer(0).Playing,
        auto_timer_active=e.AutoTimer.IsActive(),auto_timer_done=e.AutoTimer.IsDone(),
        animation_waiting=e.AnimatorMgr.WaitAnimation(), dialogue_visible=e.AdvMain.Visible,
        dialogue_is_owner=e.UiMgr.UiQueue.Count>0&&e.UiMgr.UiQueue.Peek()==e.AdvMain,
        choice_visible=e.AdvMain.SelectMessageContainer.Visible
    };
    public static void Before(Wa2EngineMain e, double delta)
    {
        if (!enabled || finished) return;
        if (output == null)
        {
            if (e.AdvMain.State != Wa2AdvMain.AdvState.PARSE_TEXT) return;
            string folder=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
            output=new StreamWriter(new FileStream(Path.Combine(folder,"text-clock.jsonl"), FileMode.CreateNew));
            started=Time.GetTicksUsec();
            output.WriteLine(JsonSerializer.Serialize(new {kind="begin", ticks_usec=started,
                seconds=autoClock?180:30, max_samples=autoClock?12000:2400,
                scope="Observes actual AdvMain.Update calls; buffered writes may still affect host cadence. No screenshot or original timing claim."}));
            output.Flush();
        }
        if (Time.GetTicksUsec()-started >= (autoClock?180000000ul:30000000ul) || samples >= (autoClock?12000:2400)) { Close("bound"); return; }
        before=new {delta, state=State(e)};
    }
    public static void After(Wa2EngineMain e)
    {
        if (output == null || before == null || finished) return;
        output.WriteLine(JsonSerializer.Serialize(new {kind="update", sample=samples++, before, after=State(e)}));
        before=null;
        if (samples % 60 == 0) output.Flush();
    }
    public static void Close(string reason)
    {
        if (output == null || finished) return;
        output.WriteLine(JsonSerializer.Serialize(new {kind="end", samples, ticks_usec=Time.GetTicksUsec(), reason}));
        output.Dispose();
        finished=true;
    }
}
