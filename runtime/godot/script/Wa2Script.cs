// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese WA2 compatibility; see ../UPSTREAM.json and ../NOTICE.
using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
public enum CmdType
{
	NONE = 0,
	GLOBAL_VAR = 1,
	LOCAL_VAR = 2,
	STR_VAR = 3,
	FUNC = 4,
	VAR = 5,
	CALC = 6
}
public enum ValueType
{
	REF = 0,
	FLOAT = 4,
	INT = 3
}

public class Wa2Var
{
	public CmdType CmdType;
	public ValueType ValType;
	public int Value0;
	public int IntValue;
	public float FloatValue;
	static public Wa2Var CreateEmpty()
	{
		Wa2Var var = new()
		{
			CmdType = CmdType.VAR,
			ValType = ValueType.INT,
			IntValue = 0
		};
		return var;
	}
    // Owned string literal; source references remain bound to the caller frame.
    public string TextValue {get=>textValue;set{textValue=value;EncodedText=null;}}
    private string textValue;
    public JapaneseTextSource EncodedText;
    public void SetTextSource(JapaneseTextSource source)
    {TextValue=source.Text;EncodedText=source;ValType=(ValueType)5;}
    public JapaneseTextSource GetTextSource(Wa2Script owner)
    {
        if(CmdType==CmdType.VAR && (int)ValType==5)
            return JapaneseTextSource.MatchOrCreate(TextValue,EncodedText);
        if(CmdType==CmdType.STR_VAR)
        {
            if(IntValue<0)return JapaneseTextSource.FromText("");
            var source=owner.TextSources?.Count==owner.Texts.Count?owner.TextSources[IntValue]:null;
            return JapaneseTextSource.MatchOrCreate(owner.Texts[IntValue],source);
        }
        return null;
    }
    public void Set(dynamic value) => Set(Wa2EngineMain.Engine.Script, (object)value);
    public void Set(Wa2Script owner, object value)
    {
        if (CmdType == CmdType.LOCAL_VAR)
        {
            TrialLocals.Write(owner, IntValue, (int)ValType, value);
            return;
        }
        if (CmdType == CmdType.GLOBAL_VAR)
        {
            if (value is float f && (!float.IsFinite(f) || f < int.MinValue || (double)f > int.MaxValue))
                throw new NotSupportedException("Unmeasured global float-to-int assignment range");
            owner._engine.GameFlags[IntValue] = value is int i ? i :
                value is float number ? (int)number :
                throw new NotSupportedException("Non-numeric global assignment");
            return;
        }
        if (CmdType != CmdType.VAR)
            throw new NotSupportedException("Unmeasured assignment target");
        switch (value)
        {
            case int number: ValType = ValueType.INT; IntValue = number; break;
            case float number: ValType = ValueType.FLOAT; FloatValue = number; break;
            case string text: ValType = (ValueType)5; TextValue = text; break;
            default: throw new NotSupportedException("Unmeasured literal value");
        }
    }
    public dynamic Get() => Get(Wa2EngineMain.Engine.Script);
    public dynamic Get(Wa2Script owner)
    {
        if (CmdType == CmdType.LOCAL_VAR) return TrialLocals.Read(owner, IntValue, (int)ValType);
        if (CmdType == CmdType.GLOBAL_VAR) return owner._engine.GameFlags[IntValue];
        if (CmdType == CmdType.VAR && (int)ValType == 5)
            return TextValue ?? throw new InvalidOperationException("Unmaterialized string literal");
        if (CmdType == CmdType.STR_VAR)
        {
            // Original evaluator resolves slot zero through its owner too.
            if (IntValue >= 0) return owner.Texts[IntValue];
            return "";
        }
        if (ValType == ValueType.FLOAT) return FloatValue;
        if (ValType == ValueType.INT) return IntValue;
        throw new NotSupportedException("Unmeasured operand representation");
    }

}
public class JumpEntry
{
	public uint Type;
	public uint Count;
	public uint Pos;
	public int Flag;
	public uint[] PosArr;
	public uint[] FlagArr;

	public JumpEntry()
	{
		PosArr = new uint[64];
		FlagArr = new uint[64];
	}

}
public class Wa2Script
{
	public Wa2EngineMain _engine;
	public Dictionary<int, uint> Points = new();
	// private Dictionary<uint, uint> _jumpDic = new();
	private byte[] _bnrbuffer;
	public float[] GloFloats = new float[26];
	public int[] GloInts = new int[26];
	public string ScriptName;
	public uint ScriptPos;
	public bool Exit = false;
    public TrialLocalData TrialLocals = new();
    public uint TrialPendingMotion;
    public CoreInvocation Command;
	public List<string> Texts = new();
    public List<JapaneseTextSource> TextSources = new();
	public List<JumpEntry> JumpEntrys = new();
	public List<Wa2Var> Args = new();
	// public int ScriptIdx;

	public Wa2Script(string name, int pos = 0)
	{
		_engine = Wa2EngineMain.Engine;
		// int idx = Array.IndexOf(Wa2Def.ScriptList, name);
		// if (idx != -1)
		// {
		// 	if (idx != 29 && idx != 30 && idx != 31)
		// 	{
		// 		_engine.ScriptIdx = idx;
		// 	}
		// }

		//  = Array.IndexOf(Wa2Def.ScriptList, name);
		ScriptName = name;
		_bnrbuffer = null;
		LoadBnr(name);
		ScriptPos = Points[pos];

	}
    // ApplyLoad temporarily reads the legacy presentation state before committing
    // CoreSnapshot's exact interpreter frames. Do not load/decode that same script
    // pair again, or mutate the already validated frame during presentation setup.
    internal Wa2Script CreatePresentationShell(string name) => new(this, name);
    private Wa2Script(Wa2Script source, string name)
    {
        if (source == null || source._engine == null || source._engine != Wa2EngineMain.Engine ||
            !string.Equals(source.ScriptName, name, StringComparison.Ordinal) ||
            source._bnrbuffer == null || source.Format == null ||
            source.BnrSha256 == null || source.TextSha256 == null ||
            source._bnrbuffer.Length != source.Format.Length ||
            source.Texts == null || source.TextSources == null ||
            source.Texts.Count != source.TextSources.Count ||
            source.Points == null || !source.Points.TryGetValue(0, out uint start))
            throw new System.IO.InvalidDataException("Prepared script payload differs");
        _engine = source._engine;
        ScriptName = name;
        // Every mutable container is private to this shell. JapaneseTextSource
        // and strings expose immutable values; their list containers are copied.
        _bnrbuffer = (byte[])source._bnrbuffer.Clone();
        Format = source.Format.CopyForPresentation();
        Points = new Dictionary<int, uint>(source.Points);
        Texts = new List<string>(source.Texts);
        TextSources = new List<JapaneseTextSource>(source.TextSources);
        BnrSha256 = source.BnrSha256;
        TextSha256 = source.TextSha256;
        ScriptPos = start;
        // Field initializers retain fresh locals, operands, controls and flags.
        // The final interpreter commit continues to use source, never this shell.
    }
    public CoreScriptFormat Format { get; private set; }
    public string BnrSha256 { get; private set; }
    public string TextSha256 { get; private set; }
    // Borrowed immutable bytes: LoadBnr replaces this array, never mutates it.
    // The optional resource worker owns its read-only view until a job finishes.
    internal ReadOnlyMemory<byte> OriginalResourceForecastBinary => _bnrbuffer;
    private EnhancedTextForecast textForecast;
    internal EnhancedTextForecast TextForecast => textForecast ??=
        new EnhancedTextForecast(_bnrbuffer, Format, TextSources);
    public void LoadBnr(string name)
    {
        byte[] binary = Wa2Resource.LoadFileBuffer(name + ".bnr");
        byte[] text = Wa2Resource.LoadFileBuffer(name + ".txt");
        string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
        CoreScriptCatalog.Verify(component, name, binary, text);
        var format = new CoreScriptFormat(binary);
        var sources = JapaneseTextSource.SplitCatalog(text);
        var strings = sources.Select(s=>s.Text).ToList();
        // Commit only after both resources and all structural boundaries validate.
        _bnrbuffer = binary;
        Format = format;
        BnrSha256 = CoreScriptCatalog.Hash(binary);
        TextSha256 = CoreScriptCatalog.Hash(text);
        Points = new Dictionary<int, uint>(format.Labels);
        Texts = strings;
        TextSources = sources;
        textForecast = null;
    }
    public void LoadText(string name)
    {
        // Kept as a source-compatible entry point; update the pair atomically.
        LoadBnr(name);
    }
    public bool ParseJumpFlag() => CoreControl.Execute(this, ReadU32());
	public void ParseCmd()
	{
        if (!EnhancedRoutePreparationWorker.BeforeParse(Wa2EngineMain.Engine, this)) return;
        if (CoreCommands.Poll(this)) return;
		bool flag = true;
		while (flag && ScriptPos < _bnrbuffer.Length && _engine.State == Wa2EngineMain.GameState.GAME && _engine.ScriptStack.Count > 0 && _engine.Script != null && _engine.Script == this && (!TrialCalls.Enabled || !Exit))
		{
			int cmd = (int)ReadU32();
			switch (cmd)
			{
				case 0:
					flag = ParseJumpFlag();
					break;
				case 1:
				case 2:
				case 3:
					PushInt(cmd, -1, (int)ReadU32());
					flag = true;
					break;
				case 4:
					flag = CallFunc();
					// GD.Print(flag);
					// flag = true;
					break;
				case 5:
					int type = (int)ReadU32();
					if (type == 4)
					{
						PushFloat(cmd, type, ReadF32());
					}
					else
					{
						PushInt(cmd, type, (int)ReadU32());
					}
					flag = true;
					break;
				case 6:
					ParseCalc();
					flag = true;
					break;

				default:
                    throw new System.IO.InvalidDataException("Unknown instruction class");
			}
			if (JumpEntrys.Count > 0 && JumpEntrys[^1].Type - 2 <= 5)
			{
				for (int i = JumpEntrys.Count - 1; i >= 0; i--)
				{
					var entry = JumpEntrys[i];
					if (entry.Pos != ScriptPos)
					{
						break;
					}
					JumpEntrys.RemoveAt(i);
				}
			}
            // Only the measured finish instruction releases a child. A
            // command can be pending after consuming the last stored record;
            // reaching EOF alone must not discard its owned invocation.
			if (Exit)
			{
				if (_engine.ScriptStack.Count > 1)
				{
					_engine.ScriptStack.Pop();
				}
				_engine.Script = _engine.ScriptStack.Peek();
                if(!TrialCalls.Enabled) _engine.SetScriptIdx(_engine.Script.ScriptName);
				// int idx = Array.IndexOf(Wa2Def.ScriptList, _engine.Script.ScriptName);
				// if (idx != -1)
				// {
				// 	_engine.ScriptIdx = idx;
				// }
			}
		}
	}
	public void PushInt(int type1, int type2, int v)
	{
		Wa2Var var = new()
		{
			CmdType = (CmdType)type1,
			ValType = (ValueType)type2,
			IntValue = v
		};
        if(Command?.InHandler==true)Command.SetResult(var);
        else Args.Add(var);
	}
	public void PushFloat(int type1, int type2, float v)
	{
		Wa2Var var = new()
		{
			CmdType = (CmdType)type1,
			ValType = (ValueType)type2,
			FloatValue = v
		};
        if(Command?.InHandler==true)Command.SetResult(var);
        else Args.Add(var);
	}
	public bool CallFunc()
	{
		uint funcIdx = ReadU32();
        return CoreCommands.Begin(this,funcIdx);
	}
    public void ParseCalc() => CoreExpressions.Execute(this, ReadU32());
	public uint ReadU32()
	{
        if (_bnrbuffer == null || ScriptPos > _bnrbuffer.Length - 4 || (ScriptPos & 3) != 0)
            throw new System.IO.InvalidDataException("Truncated or unaligned instruction read");
		uint r = BitConverter.ToUInt32(_bnrbuffer, (int)ScriptPos);
		ScriptPos += 4;
		return r;
	}
	public void FindNextCmd()
	{

		for (int i = (int)ScriptPos; i < _bnrbuffer.Length - 4; i += 4)
		{
			int v1 = BitConverter.ToInt32(_bnrbuffer, i);
			int v2 = BitConverter.ToInt32(_bnrbuffer, i + 4);
			if (v1 == 6 && v2 == 0xe)
			{
				ScriptPos = (uint)i;
				return;
			}
		}
	}
    public float ReadF32() => BitConverter.UInt32BitsToSingle(ReadU32());
}
