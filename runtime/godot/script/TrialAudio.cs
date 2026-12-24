// SPDX-License-Identifier: MIT
// Independently authored, opt-in mixer observation. No microphone, routing,
// volume, or gameplay changes. Raw proprietary PCM stays in the private run.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

public partial class TrialAudio : Node
{
    private sealed class Tap
    {
        public string Name;
        public int Bus;
        public AudioEffectCapture Effect;
        public FileStream File;
        public long Frames;
        public ulong Attached;
    }
    private static TrialAudio instance;
    private readonly List<Tap> taps = new();
    private readonly Dictionary<ulong, object> streams = new();
    private readonly Dictionary<AudioStreamPlayer, (string Signature, ulong Sampled, Action Finished)> players = new();
    private string folder;
    private int rate;
    private long maxFrames;
    private ulong deadline;
    private ulong nextCounters;
    private bool active;

    private void Log(object data) => System.IO.File.AppendAllText(
        Path.Combine(folder, "audio.jsonl"), JsonSerializer.Serialize(data)+"\n");

    public static void Register(AudioStream stream, string member, byte[] data)
    {
        if (instance == null || !instance.active || stream == null) return;
        ulong id = stream.GetInstanceId();
        var info = new {kind="audio_resource", ticks_usec=Time.GetTicksUsec(), stream_id=id,
            member, bytes=data.Length, sha256=Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant(),
            stream_class=stream.GetClass().ToString(), length=stream.GetLength()};
        instance.streams[id] = info; // Retains metadata only, never the audio resource.
        instance.Log(info);
    }

    public static void RegisterSequence(AudioStream composed,AudioStream first,AudioStream second,long firstFrames,long secondFrames,int sampleRate)
    {
        if(instance==null || !instance.active)return;
        instance.Log(new {kind="audio_sequence",ticks_usec=Time.GetTicksUsec(),stream_id=composed.GetInstanceId(),
            intro_stream_id=first.GetInstanceId(),loop_stream_id=second.GetInstanceId(),
            first_frames=firstFrames,second_frames=secondFrames,sample_rate=sampleRate,priming_frames=2});
    }

    public override void _Ready()
    {
        int seconds = int.Parse(OS.GetEnvironment("WA2_TRIAL_AUDIO_SECONDS"));
        if (seconds < 1 || seconds > 300 || !BitConverter.IsLittleEndian || Marshal.SizeOf<Vector2>() != 8)
            throw new InvalidOperationException("Audio capture requires 1..300 seconds and stereo float32 layout");
        instance = this;
        folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        Directory.CreateDirectory(folder);
        rate = (int)AudioServer.GetMixRate();
        maxFrames = (long)rate * seconds;
        deadline = Time.GetTicksUsec()+(ulong)seconds*1000000;
        active = true;
        Log(new {kind="audio_capture_start", ticks_usec=Time.GetTicksUsec(), mix_rate=rate,
            output_latency=AudioServer.GetOutputLatency(), seconds_limit=seconds,
            format="stereo interleaved little-endian float32",
            scope="Pass-through mixer taps; not microphone/system recording or hardware audibility evidence"});
        foreach (string name in new[] {"Master", "BGM", "SE", "VOICE"})
        {
            int bus = AudioServer.GetBusIndex(name);
            if (bus < 0) throw new InvalidOperationException("Missing expected audio bus: "+name);
            var tap = new Tap {Name=name, Bus=bus, Effect=new AudioEffectCapture {BufferLength=2},
                File=new FileStream(Path.Combine(folder, "audio-"+name+".f32le"), FileMode.CreateNew, System.IO.FileAccess.Write),
                Attached=Time.GetTicksUsec()};
            AudioServer.AddBusEffect(bus, tap.Effect);
            taps.Add(tap);
            Log(new {kind="audio_bus_attach", bus=name, ticks_usec=tap.Attached,
                index=bus, send=AudioServer.GetBusSend(bus).ToString(), volume_db=AudioServer.GetBusVolumeDb(bus),
                mute=AudioServer.IsBusMute(bus), ring_frames=tap.Effect.GetBufferLengthFrames()});
        }
    }

    private void Drain()
    {
        foreach (var tap in taps)
        {
            int count = (int)Math.Min(tap.Effect.GetFramesAvailable(), maxFrames-tap.Frames);
            if (count <= 0) continue;
            var data = tap.Effect.GetBuffer(count);
            if (data.Length != count) throw new InvalidOperationException("Audio buffer read was short");
            tap.File.Write(MemoryMarshal.AsBytes(data.AsSpan()));
            tap.Frames += count;
        }
    }

    public override void _Process(double delta)
    {
        if (!active) return;
        Drain();
        ulong now = Time.GetTicksUsec();
        if (now >= deadline || taps.All(t => t.Frames >= maxFrames))
        {
            Finish("duration_limit");
            return;
        }
        if (now >= nextCounters)
        {
            nextCounters = now+500000;
            Log(new {kind="audio_counters", ticks_usec=now, time_since_mix=AudioServer.GetTimeSinceLastMix(),
                buses=taps.Select(t => new {bus=t.Name, frames=t.Frames, pushed=t.Effect.GetPushedFrames(),
                    discarded=t.Effect.GetDiscardedFrames(), volume_db=AudioServer.GetBusVolumeDb(t.Bus),
                    mute=AudioServer.IsBusMute(t.Bus)}).ToArray()});
        }
        var manager = Wa2SoundMgr.Instance;
        if (manager == null || !GodotObject.IsInstanceValid(manager)) return;
        foreach (var child in manager.GetChildren())
        {
            if (child is not AudioStreamPlayer player) continue;
            if (!players.TryGetValue(player, out var previous))
            {
                Action finished = () => {
                    if (active) Log(new {kind="audio_finished_signal", ticks_usec=Time.GetTicksUsec(),
                        player=player.Name.ToString(), stream_id=player.Stream?.GetInstanceId()});
                };
                player.Finished += finished;
                previous = (null, 0, finished);
            }
            var stream = player.Stream;
            ulong? streamId = stream?.GetInstanceId();
            string signature = $"{streamId}:{player.Playing}:{player.Bus}:{player.PitchScale}";
            if (signature != previous.Signature || (player.Playing && now-previous.Sampled >= 500000))
            {
                Log(new {kind="audio_player", ticks_usec=now, player=player.Name.ToString(),
                    bus=player.Bus.ToString(), playing=player.Playing, position=player.GetPlaybackPosition(),
                    stream_id=streamId, registered=streamId.HasValue && streams.ContainsKey(streamId.Value),
                    resource_path=stream?.ResourcePath, stream_class=stream?.GetClass().ToString(),
                    length=stream?.GetLength(), volume_db=float.IsFinite(player.VolumeDb) ? (float?)player.VolumeDb : null,
                    zero_gain=float.IsNegativeInfinity(player.VolumeDb), pitch=player.PitchScale,
                    requested_loop=player is Wa2Audio wa2 ? (bool?)wa2.Loop : null});
                players[player] = (signature, now, previous.Finished);
            }
        }
    }

    private void Finish(string reason)
    {
        if (!active) return;
        active = false;
        Drain();
        foreach (var tap in taps)
        {
            // Remove only our effect; retain the supplied bus routing and effects.
            for (int i=AudioServer.GetBusEffectCount(tap.Bus)-1; i>=0; i--)
                if (AudioServer.GetBusEffect(tap.Bus, i).GetInstanceId() == tap.Effect.GetInstanceId())
                    AudioServer.RemoveBusEffect(tap.Bus, i);
            long discarded = tap.Effect.GetDiscardedFrames();
            long pushed = tap.Effect.GetPushedFrames();
            tap.File.Dispose();
            Log(new {kind="audio_bus_end", bus=tap.Name, ticks_usec=Time.GetTicksUsec(),
                attached_ticks_usec=tap.Attached, frames=tap.Frames, pushed, discarded,
                file="audio-"+tap.Name+".f32le", mix_rate=rate, bytes=tap.Frames*8});
            tap.Effect.Dispose();
        }
        foreach (var pair in players)
            if (GodotObject.IsInstanceValid(pair.Key)) pair.Key.Finished -= pair.Value.Finished;
        players.Clear();
        streams.Clear();
        Log(new {kind="audio_capture_end", ticks_usec=Time.GetTicksUsec(), reason});
        instance = null;
    }
    public override void _ExitTree() => Finish("trial_exit");
}
