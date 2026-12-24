// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified port adapter: music envelopes are advanced by gameplay updates,
// and callbacks are guarded against a replaced stream generation.
// Upstream: dorakyuraduang/wa2-godot, 4fc5a89274d9d0dcfcb2e39ead92353ef1422c4c.
using Godot;
using System;

public partial class Wa2BgmAudio : Wa2Audio
{
    private AudioStream loopStream;
    private Action finishedHandler;
    public long Generation { get; private set; }

    private void RetireCallback()
    {
        Generation++;
        if (finishedHandler == null) return;
        Finished -= finishedHandler;
        finishedHandler = null;
    }

    public void SetLoopStream(AudioStream stream) => loopStream = stream;

    public override void SetVolume(int volume, float time)
    {
        // Master and BGM buses retain preference scaling. Publish SCRIPT gain
        // only here; applying the preference product again would double it.
        int clamped = PlayerMusicEnvelope.ClampVolume(volume);
        base.SetVolume(clamped, 0);
        VolumeDb = clamped == 0 ? -100.0f : Mathf.LinearToDb(clamped / 255.0f);
    }

    public override void StopStream(float time)
    {
        RetireCallback();
        _state = 0;
        Loop = false;
        Stop();
        Stream = null;
        loopStream = null;
    }

    public void PlaySound(AudioStream stream, bool loop, float time, int volume)
    {
        if (stream == null) throw new ArgumentNullException(nameof(stream));
        RetireCallback();
        Stop();
        Loop = loop;
        Stream = stream;
        SetVolume(volume, 0);
        long generation = Generation;
        finishedHandler = () => OnFinished(generation);
        Finished += finishedHandler;
        Play(0);
    }

    private void OnFinished(long generation)
    {
        if (generation != Generation) return;
        if (Stream?.GetClass().ToString() is "WA2IntroLoopStream" or "WA2RateIntroLoopStream")
        {
            GD.PushError("BGM composition ended unexpectedly");
            StopStream(0);
            return;
        }
        if (Loop && loopStream != null)
        {
            // Legacy intro/loop fallback, without touching another BGM owner.
            PlaySound(loopStream, true, 0, Volume);
            return;
        }
        StopStream(0);
    }

    // No inherited render-delta fade. Wa2SoundMgr steps the logical envelope.
    public override void _Process(double delta) { }
    public override void _ExitTree() => StopStream(0);
}
