// Independently authored evaluation instrumentation. No original game code.
using Godot;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;

public static class TrialTrace
{
    private static long sequence;
    private static readonly string Folder = Path.Combine(OS.GetEnvironment("WA2_TRIAL_STATE"), OS.GetEnvironment("WA2_TRIAL_RUN"));
    private static void Write(object row)
    {
        if (NativePlayerMode.Enabled) return;
        if (sequence++ > 100000) throw new InvalidOperationException("Trial dispatch budget exceeded");
        Directory.CreateDirectory(Folder);
        System.IO.File.AppendAllText(Path.Combine(Folder, "dispatch.jsonl"), JsonSerializer.Serialize(row) + "\n");
    }
    private static object Resolved(Wa2Var argument)
    {
        object value=argument.Get();
        if(value is int i)return new {kind="int",value=i};
        if(value is float f)return new {kind="float",bits=unchecked((uint)BitConverter.SingleToInt32Bits(f))};
        if(value is string s){byte[] raw=Encoding.UTF8.GetBytes(s);return new {kind="string",utf8_sha256=Convert.ToHexString(SHA256.HashData(raw)).ToLowerInvariant(),utf8_bytes=raw.Length};}
        throw new InvalidDataException("Unmodeled native argument type: "+value?.GetType().Name);
    }
    public static void Command(Wa2Script script, uint id)
    {
        if (NativePlayerMode.Enabled) return;
        object[] arguments=script.Args.Select(Resolved).ToArray();
        object[] effective=TrialReplay.Project(id,arguments);
        TrialReplay.Command(script,id,effective);
        Write(new { kind="call", sequence, ticks_usec=Time.GetTicksUsec(), script=script.ScriptName,
            offset=script.ScriptPos-8, function=id, scene_color=TrialColor.State(), time_mode=Wa2EngineMain.Engine.TimeMode,
            resolved_operands=arguments, effective_arguments=effective, operands=script.Args.Select(v => new {
                type=v.CmdType.ToString(), value_type=v.ValType.ToString(), stored_int=v.IntValue
            }).ToArray() });
    }
    public static void CommandResolved(Wa2Script script,uint id,CoreInvocation invocation)
    {
        if (NativePlayerMode.Enabled) return;
        object[] arguments=invocation.Arguments.Select(v=>ResolvedOwned(script,v)).ToArray();
        TrialReplay.Command(script,id,arguments);
        Write(new {kind="call",sequence,ticks_usec=Time.GetTicksUsec(),script=script.ScriptName,
            offset=script.ScriptPos-8,function=id,scene_color=TrialColor.State(),time_mode=script._engine.TimeMode,
            effective_arguments=arguments,argument_source="core_materialized_declaration",
            core=CoreTraceState.Observe(script),core_active=CoreTraceState.ObserveActive(script)});
    }
    private static object ResolvedOwned(Wa2Script owner,Wa2Var value)
    {
        object resolved=value.Get(owner);
        if(resolved is int i)return new {kind="int",value=i};
        if(resolved is float f)return new {kind="float",bits=BitConverter.SingleToUInt32Bits(f)};
        if(resolved is string s){byte[] bytes=Encoding.UTF8.GetBytes(s);return new {kind="string",utf8_sha256=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),utf8_bytes=bytes.Length};}
        throw new InvalidDataException("Unknown materialized argument");
    }
    public static void Return(Wa2Script script, uint id, bool next)
    {
        if (NativePlayerMode.Enabled) return;
        TrialReplay.Return(script,id);
        Write(new { kind="return", sequence, ticks_usec=Time.GetTicksUsec(), script=script.ScriptName,
            cursor=script.ScriptPos, function=id, continue_update=next, operands=script.Args.Count,
            core=CoreTraceState.Observe(script),core_active=CoreTraceState.ObserveActive(script), result=script.Command?.Result==null?null:ResolvedOwned(script,script.Command.Result) });
    }
    public static void Resource(string member, string archive, byte[] data)
    {
        if (NativePlayerMode.Enabled) return;
        Write(new {kind="resource", sequence, ticks_usec=Time.GetTicksUsec(), member, archive,
            size=data?.Length, sha256=data == null ? null : Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant()});
    }
    public static void Entry(string script)
    {
        if (NativePlayerMode.Enabled) return;
        Write(new {kind="research_entry", sequence, ticks_usec=Time.GetTicksUsec(), script,
            scope="Research selector with upstream fresh state; original menu/unlock-state equivalence is unverified"});
    }
    public static void ReadBit(int slot, int line, int offset, byte value)
    {
        if (NativePlayerMode.Enabled) return;
        Write(new {kind="read_bit_write", sequence, ticks_usec=Time.GetTicksUsec(),
            slot, line, file_offset=slot*512+offset, value});
    }
    public static void MovieClose(Wa2EngineMain engine)
    {
        if (NativePlayerMode.Enabled) return;
        Write(new {kind="movie_close", sequence, ticks_usec=Time.GetTicksUsec(),
            path=engine.VideoPlayer.Path, playing=engine.VideoPlayer.IsPlaying,
            position=engine.VideoPlayer.GetStreamPosition(), length=engine.VideoPlayer.GetVideoLength(),
            callers=new System.Diagnostics.StackTrace(1, false).GetFrames().Take(4)
                .Select(f => f.GetMethod()?.DeclaringType?.Name+"."+f.GetMethod()?.Name).ToArray(),
            state=engine.State.ToString(), script=engine.Script?.ScriptName, cursor=engine.Script?.ScriptPos});
    }
}
