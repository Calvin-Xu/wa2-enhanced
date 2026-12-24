// SPDX-License-Identifier: MIT
// Independently authored save/load observation; never calls SaveData/LoadData or
// supplies input. Proprietary text and state bytes are represented by hashes.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

public static class TrialSave
{
    private static int count;
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
    private static string TextHash(string value) => Hash(Encoding.UTF8.GetBytes(value ?? ""));
    private static string ObjectHash(object value) => Hash(JsonSerializer.SerializeToUtf8Bytes(value));
    public static object ScriptState(Wa2Script script) => new {
        name=script.ScriptName, cursor=script.ScriptPos, pending_motion=script.TrialPendingMotion,
        globals_int_sha256=ObjectHash(script.GloInts), globals_float_sha256=ObjectHash(script.GloFloats),
        indexed_locals_sha256=ObjectHash(script.TrialLocals),
        operands=script.Args.Select(a => new {kind=a.CmdType.ToString(), type=a.ValType.ToString(),
            a.Value0, a.IntValue, float_bits=BitConverter.SingleToInt32Bits(a.FloatValue)}).ToArray(),
        jumps=script.JumpEntrys.Select(j => new {j.Type, j.Count, j.Pos, j.Flag,
            positions_sha256=ObjectHash(j.PosArr), flags_sha256=ObjectHash(j.FlagArr)}).ToArray()
    };
    public static void Observe(string phase, int slot, Wa2EngineMain e)
    {
        if (OS.GetEnvironment("WA2_NATIVE_PLAYER") == "1") return;
        if (++count > 128) throw new InvalidOperationException("Save observation limit exceeded");
        string folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
        string path = Path.Combine(e.SavPath, $"sav{slot:D2}.sav");
        var file = new FileInfo(path);
        var row = new {kind="save_observation", phase, slot, ticks_usec=Time.GetTicksUsec(),
            save_file=path, file_bytes=file.Exists ? (long?)file.Length : null,
            file_sha256=file.Exists ? Hash(System.IO.File.ReadAllBytes(path)) : null,
            state=new {game=e.State.ToString(), script=e.Script == null ? null : ScriptState(e.Script),
                stack=e.ScriptStack.Select(ScriptState).ToArray(), script_index=e.ScriptIdx, message=e.CurMessageIdx,
                choice=new {visible=e.AdvMain.SelectMessageContainer.Visible,index=e.SelectIdx,
                    items=e.SelectItems.Select(i=>new{text_sha256_utf8=TextHash(i.Text),i.V1,i.V2,i.V3}).ToArray()},
                text_sha256_utf8=TextHash(e.AdvMain.TextLabel.Text), name_sha256_utf8=TextHash(e.AdvMain.NameLabel.Text),
                flags_sha256=ObjectHash(e.GameFlags), segment=e.AdvMain.TextLabel.Segment,
                parse_mode=e.AdvMain.ParseMode, wait_key=e.AdvMain.WaitKey, novel=e.NovelMode,
                ero=e.EroMode, has_read=e.HasReadMessage, effect=e.EffectMode, time_mode=e.TimeMode, label=e.Label,color=TrialColor.State(),motion=e.Motion.Data,
                skip=new {counter=e.SkipState.Counter,mode=e.SkipState.Mode,mode_argument=e.SkipState.ModeArgument,policy=e.SkipState.Policy},
                calendar=new {e.Calender.Year, e.Calender.Month, e.Calender.Day, e.Calender.DayOfWeek},
                bg=new {e.BgInfo.Path, scale=new[] {e.BgInfo.Scale.X, e.BgInfo.Scale.Y},
                    offset=new[] {e.BgInfo.Offset.X, e.BgInfo.Offset.Y}, e.BgInfo.Frame, e.BgInfo.Type,
                    e.BgInfo.V1, e.BgInfo.V2, e.BgInfo.V3, e.BgInfo.V4},
                bgm=new {e.BgmInfo.Id, e.BgmInfo.Idx, e.BgmInfo.Loop, e.BgmInfo.Volume},
                characters=e.CharItems.Select(c => new {c.pos, c.id, c.no}).ToArray(),
                se=e.SoundMgr.SeAudios.Where(a => a.Loop && a.Id >= 0)
                    .Select(a => new {a.Id, a.Volume, a.Loop, channel=a.Name.ToString()}).ToArray(),
                backlogs=e.Backlogs.Select(b => new {name_sha256=TextHash(b.Name), text_sha256=TextHash(b.Text),
                    b.Segment, voices=b.VoiceInfos.Select(v => new {v.Chr, v.Id, v.Label, v.Volume}).ToArray()}).ToArray(),
                ui=e.UiMgr.UiQueue.Select(c => c.Name.ToString()).ToArray()},
            scope="Selected native state, not a complete VM snapshot or Windows save compatibility claim"};
        Directory.CreateDirectory(folder);
        System.IO.File.AppendAllText(Path.Combine(folder, "saves.jsonl"), JsonSerializer.Serialize(row)+"\n");
    }
}
