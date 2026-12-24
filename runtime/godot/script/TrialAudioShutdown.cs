// SPDX-License-Identifier: MIT
// Independently authored bounded audio shutdown and diagnostic controls.
using Godot;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

public static class TrialAudioShutdown
{
    private static ulong began;
    private static string variant;
    private static int frames;
    private static readonly List<ulong> playbackIds=new();
    private static List<ulong> Remaining()
    {
        if(variant!="stop-raw-ack")return playbackIds.FindAll(GodotObject.IsInstanceIdValid);
        using var value=ClassDB.ClassCallStatic("WA2IntroLoopStream","remaining_ids",playbackIds.ConvertAll(id=>unchecked((long)id)).ToArray());
        if(value.VariantType!=Variant.Type.PackedInt64Array)throw new InvalidOperationException("Native audio ID query failed");
        return new List<long>(value.AsInt64Array()).ConvertAll(id=>unchecked((ulong)id));
    }

    private static IEnumerable<AudioStreamPlayer> Players(Node root)
    {
        if (root is AudioStreamPlayer player) yield return player;
        foreach (Node child in root.GetChildren(true))
            foreach (var item in Players(child)) yield return item;
    }

    private static object[] Snapshot(Node root)
    {
        var rows = new List<object>();
        foreach (var player in Players(root))
        {
            // Retain only scalar metadata. Do not obtain playback references.
            var stream = player.Stream;
            rows.Add(new {path=player.GetPath().ToString(), playing=player.Playing,
                playback=player.HasStreamPlayback(), stream_id=stream?.GetInstanceId(),
                stream_type=stream?.GetClass().ToString(), stream_path=stream?.ResourcePath});
        }
        return rows.ToArray();
    }

    private static void Log(object row)
    {
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1") return;
        string folder=Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        System.IO.File.AppendAllText(Path.Combine(folder, "audio-shutdown.jsonl"), JsonSerializer.Serialize(row)+"\n");
    }

    // Return true only when the caller may perform its existing Quit().
    public static bool Step(Node caller, string requestedVariant = null)
    {
        variant ??= requestedVariant ?? OS.GetEnvironment("WA2_TRIAL_AUDIO_SHUTDOWN");
        if (string.IsNullOrEmpty(variant)) return true;
        var root=caller.GetTree().Root;
        ulong now=Time.GetTicksUsec();
        if (began == 0)
        {
            began=now;
            Log(new {kind="shutdown_begin", variant, ticks_usec=now,
                mix_rate=AudioServer.GetMixRate(), players=Snapshot(root)});
            if(variant=="stop-native-ack" || variant=="stop-raw-ack")
            {
                using var ids=ClassDB.ClassCallStatic("WA2IntroLoopStream","playback_ids",root);
                if(ids.VariantType!=Variant.Type.PackedInt64Array)throw new InvalidOperationException("Native audio playback query failed");
                foreach(long id in ids.AsInt64Array())playbackIds.Add(unchecked((ulong)id));
            }
            if (variant.StartsWith("stop", StringComparison.Ordinal))
            {
                foreach (var player in Players(root))
                {
                    if(variant=="stop-ack" && player.HasStreamPlayback())
                    {
                        using var playback=player.GetStreamPlayback();
                        if(playback!=null)playbackIds.Add(playback.GetInstanceId());
                    }
                    // Stop without StopAll's voice-restart/config side effects.
                    if (player is Wa2Audio audio) audio.StopStream(0);
                    else player.Stop();
                    if (player is Wa2BgmAudio bgm) bgm.SetLoopStream(null);
                    player.Stream=null;
                    player.SetProcess(false);
                }
            }
        }
        frames++;
        if((variant=="stop-ack" || variant=="stop-native-ack" || variant=="stop-raw-ack") && (frames<2 || Remaining().Count!=0) && now-began<2_000_000)
            return false;
        bool drain=variant is "delay" or "stop-drain" or "stop-drain-gc";
        if (drain && now-began < 250_000) return false;
        if (variant == "stop-drain-gc")
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        var remaining=Remaining();
        Log(new {kind="shutdown_end", variant, ticks_usec=Time.GetTicksUsec(), frames,
            elapsed_usec=Time.GetTicksUsec()-began, players=Snapshot(root),
            observed_playback_ids=playbackIds,remaining_playback_ids=remaining});
        if(variant.EndsWith("-ack",StringComparison.Ordinal) && remaining.Count!=0)
            GD.PushError("Audio shutdown deadline: "+remaining.Count+" playback objects remain");
        return true;
    }
}
