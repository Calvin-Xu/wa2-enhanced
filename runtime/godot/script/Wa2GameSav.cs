// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese WA2 compatibility; see ../UPSTREAM.json and ../NOTICE.
using Godot;
using System;
using System.Collections.Generic;
using System.Text;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
// 0x110a0
//A5F660
// public struct ImageInfo
// {
// 	public int Id;
// 	public int X;
// 	public int Y;
// 	public float ScaleX;
// 	public float ScaleY;
// 	public int type;
// 	public int V12;
// 	//无意义参数
// 	public int Show;
// }
// 0x110a0
// public struct GameState
// {
// 	//0-5? shake
// 	public int V0;
// 	public int V1;
// 	public int V2;
// 	public int V3;
// 	public int V4;
// 	public int V5;
// 	public int Id;
// 	public int X;
// 	public int Y;
// 	public float ScaleX;
// 	public float ScaleY;
// 	public int type;
// 	public int V12;

// 	//无意义参数
// 	public int Show;
// 	public int V14;
// 	public int V15;
// 	public int V16;
// 	public int V17;
// 	public int V18;
// 	public int TimeMode;
// 	public int V20;
// 	public int ChromaMode1;
// 	public int ChromaMode2;
// 	//32
// 	public string Amp1;
// 	//32
// 	public string Amp2;
// 	//32
// 	public string Amp3;
// 	public int[] CharsShow;
// 	public int[] CharsIdx;
// 	//72-75 ?
// 	public int V72;
// 	public int V73;
// 	public int V74;
// 	public int V75;
// 	public int[] Pos1;
// 	public int[] Pos2;
// 	public int[] U1;
// 	public int[] U2;
// 	public int[] CharAlpha;
// 	public short D18;
// 	public short D14;
// 	public short TextProgress;
// 	//size 256 pos136+2
// 	public string Text;
// 	//size16 pos393
// 	public string Name;



// 	// public int[] CharsPos;



// }
// public struct SavInfo
// {
// 	public int Flag;
// 	public int Calendar;
// 	public short Year;
// 	public short Month;
// 	public short WeekOfDay;
// 	public short Day;
// 	public short Hout;
// 	public short Minute;
// 	public short Second;
// 	public short MillisSecond;
// 	public byte[] First;
// 	public byte[] Image;
// }
public class WeatherInfo
{
    public int Flag;
	public int SpeedX;
	public int SpeedY;
	public int Thrbulence;
	public int Count;
	public int Flag2;
	public int Index;
}
public struct Calender
{
	public int Year;
	public int Month;
	public int Day;
	public int DayOfWeek;
}
public struct BgmInfo
{
	public int Id;
	public int Idx;
	public int Loop;
	public int Volume;
}
public struct SelectItem
{
	public string Text;
    public JapaneseTextSource TextSource;
	public int V1;
	public int V2;
	public int V3;
}
public struct BgInfo
{
	public Vector2 Scale;
	public Vector2 Offset;
	public string Path;
	public int Frame;
	public int Type;
	public int V1;
	public int V2;
	public int V3;
	public int V4;
	public BgInfo()
	{
		Scale = Vector2.One;
		Offset = Vector2.Zero;
		Frame = 0;
	}
}
public struct CharItem
{
	public int pos;
	public int id;
	public int no;
}
public class BmpInfo
{
	public int Id;
	public int Type;
	public string Path;
	public float Scale;
	public float OffsetX;
	public float OffsetY;
	public float PosX;
	public float PosY;
	public int Mode;
	public int Layer;
	public float Aplha;
}
public class VoiceInfo
{
	public int Chr;
	public int Id;
	public int Label;
	public int Volume;
}
public class SeInfo
{
	public int Id;
	public int Volume;
	public bool Loop;
	public int Channel;
	public float Time;
}
// public struct FirstCmd{

// }
// public struct SystemTime
// {
// 	public int Year;
// 	public int Month;
// 	public int DayOfWeek;
// 	public int Day;
// 	public int Hour;
// 	public int Minute;
// 	public int Second;
// 	public int Milliseconds;
// }
public class Wa2GameSav
{
	private const string BacklogExtensionMagic = "W2BL";
	private const uint BacklogExtensionVersion = 1;
	private const int MaxBacklogStringBytes = 64 * 1024;
	private const int MaxBacklogEntries = 256;
	private const int MaxVoiceInfosPerBacklog = 64;
	// public string EffectMode="";
	// public int TimeMode;
	// public int Label=-1;
	// public int Weather;
	// public BgmInfo BgmInfo = new();
	// public BgInfo BgInfo = new();
	// public int[] GameFlags = new int[0x1d];
	// public DateTime SystemTime;
	// public byte[] ImageBuffer = new byte[0x9000];
	// public string ScriptName;
	// public string ScriptPak;
	// public uint ScriptPos;
	// public List<SelectItem> SelectItems = new();
	// public Calender Calender = new();
	// public string FirstSentence;
	// public string CharName;
	// public int CurMessageIdx;
	// public List<CharItem> CharItems = new();
	private Wa2EngineMain _engine;


	// public int StartTime;
	// public void Reset()
	// {

	// 	// args.Clear();
	// 	// GameFlags = new int[0x1d];
	// 	// GloFloats = new float[26];
	// 	// GloInts = new int[26];
	// 	// JumpEntrys.Clear();
	// 	CharItems.Clear();
	// 	SelectItems.Clear();
	// 	// BgmInfo = new();
	// 	// BgInfo = new();
	// 	FirstSentence = "";
	// 	CharName = "";
	// 	// EffectMode="";
	// 	// StartTime=0;


	// }
	public Wa2GameSav(Wa2EngineMain e)
	{
		_engine = e;
		// Reset();

		// GD.Print(SystemTime.Year+"年");
		// GD.Print(SystemTime.Month+"月");
		// GD.Print(SystemTime.DayOfWeek+"周");
		// GD.Print(SystemTime.Day+"日");
		// GD.Print(SystemTime.Hour+"小时");
		// GD.Print(SystemTime.Minute+"分钟");
		// GD.Print(SystemTime.Second+"秒");
		// GD.Print(SystemTime.Millisecond+"毫秒");

	}

    // Optional in-process observation seam. Ordinary builds leave this null;
    // the isolated interruption probe records boundaries and kills only itself.
    internal Action<string,string,ulong> SaveCheckpoint;
	public void SaveData(int idx)
	{
        if(idx<0||idx>=100)throw new ArgumentOutOfRangeException(nameof(idx));
        SaveTo(_engine.SavPath + string.Format("sav{0:D2}.sav", idx), idx);
    }
    // Quick saves use the same validation and atomic publication as numbered
    // slots, but never occupy a numbered slot or its newest-save marker.
    public string QuickPath => System.IO.Path.Combine(_engine.SavPath, "savQ.sav");
    public bool HasQuickSave => FileAccess.FileExists(QuickPath);
    public void SaveQuick() => SaveTo(QuickPath, -1);
    public void SaveChartCheckpoint(string path)
    {
        ValidateChartPath(path);
        if (System.IO.File.Exists(path)) throw new System.IO.IOException("Chart checkpoint already exists");
        SaveTo(path, -2, true);
    }
    public PreparedLoad PrepareChartCheckpoint(string path)
    { ValidateChartPath(path); return PrepareFrom(path, -2); }
    private static void ValidateChartPath(string path)
    {
        string folder = EnhancedRouteCoordinator.AbsoluteDirectory(System.IO.Path.GetDirectoryName(path));
        if (System.IO.Path.GetFileName(path) is not ("checkpoint.sav" or "return.sav"))
            throw new System.IO.InvalidDataException("Chart checkpoint name");
        _ = EnhancedRouteCoordinator.ReadJob(folder);
        if (new System.IO.FileInfo(path).LinkTarget != null) throw new System.IO.InvalidDataException("Chart checkpoint link");
    }
    private void ValidateSaveBoundary()
    {
        if (_engine.IsMoviePending)
            throw new System.IO.InvalidDataException("An active movie is not a legal player save boundary");
        if (_engine.ScreenFade.Active)
            throw new System.IO.InvalidDataException("An active screen-color phase is not a legal player save boundary");
    }

    private void ValidatePresentationSave()
    {
        _engine.Motion.ValidateSave();
        _engine.ValidateImagePresentationSave();
        TrialLocals.ValidateSave(_engine);
        SceneBitmapGeometry.ValidateSave(_engine);
        SceneScreenColor.ValidateSave(_engine);
    }

    private byte[] CaptureRecoveryPresentation()
    {
        ValidateSaveBoundary();
        ValidatePresentationSave();
        using var writer = new SceneSaveWriter();
        // ApplyLoad skips the display-only timestamp and thumbnail prefix.
        // Reserve the bytes without a GPU readback or touching a save file.
        writer.StoreBuffer(new byte[SceneSaveReader.TimestampBytes + SceneSaveReader.ThumbnailBytes]);
        WritePresentationBody(writer);
        return writer.ToArray();
    }

    private void SaveTo(string finalPath, int idx, bool chart = false)
    {
        ValidateSaveBoundary();
        byte[] coreSnapshot = CoreSnapshot.Encode(_engine, includePresentationText:true);
        ValidatePresentationSave();
        TrialSave.Observe("save_before", idx, _engine);
        string pendingPath = finalPath + ".pending-" + Guid.NewGuid().ToString("N");
        SaveCheckpoint?.Invoke("before_open", pendingPath, 0);
        using FileAccess file = FileAccess.Open(pendingPath, FileAccess.ModeFlags.Write)
            ?? throw new System.IO.IOException("Cannot open pending native slot: "+FileAccess.GetOpenError());
        SaveCheckpoint?.Invoke("opened", pendingPath, file.GetPosition());
		DateTime SystemTime = DateTime.Now;
		using Image image = chart && EnhancedRouteCoordinator.IsPreparation
            ? Image.CreateEmpty(256, 144, false, Image.Format.Rgb8)
            : _engine.Viewport.GetTexture().GetImage();
		image.Resize(256, 144);
		image.Convert(Image.Format.Rgb8);
		file.Store32((uint)SystemTime.Year);
		file.Store32((uint)SystemTime.Month);
		file.Store32((uint)SystemTime.DayOfWeek);
		file.Store32((uint)SystemTime.Day);
		file.Store32((uint)SystemTime.Hour);
		file.Store32((uint)SystemTime.Minute);
		file.Store32((uint)SystemTime.Second);
		file.Store32((uint)SystemTime.Millisecond);
		file.StoreBuffer(image.GetData());
        SaveCheckpoint?.Invoke("prefix", pendingPath, file.GetPosition());
        WritePresentationBody(new SceneSaveWriter(file));
        SaveCheckpoint?.Invoke("body", pendingPath, file.GetPosition());
        CoreSnapshot.Append(file, coreSnapshot);
        SaveCheckpoint?.Invoke("footer", pendingPath, file.GetPosition());
		file.Flush();
        if(file.GetError()!=Error.Ok)throw new System.IO.IOException("Cannot flush pending native slot: "+file.GetError());
		file.Close();
        // Request an OS flush of the complete sibling before replacement. This
        // is not a guarantee about controller caches or directory power loss.
        using(var durable=new System.IO.FileStream(pendingPath,System.IO.FileMode.Open,
            System.IO.FileAccess.ReadWrite,System.IO.FileShare.None))durable.Flush(true);
        SaveCheckpoint?.Invoke("closed", pendingPath, 0);
        // Validate the bytes we would publish, including presentation/resources.
        // A valid core checksum alone cannot make a malformed scene loadable.
        using(var candidate=FileAccess.Open(pendingPath,FileAccess.ModeFlags.Read))
        {
            var core=CoreSnapshot.ReadFooter(candidate,_engine);
            using var reader=new SceneSaveReader(core.Presentation);
            ScenePreflight.Validate(reader,core,_engine);
        }
        // Pending files are never startup recovery authority. On any failure
        // retain the unique pending evidence and keep the previous slot intact.
        System.IO.File.Move(pendingPath, finalPath, overwrite: !chart);
        SaveCheckpoint?.Invoke("committed", pendingPath, 0);
        TrialSave.Observe("save_after", idx, _engine);
        if (!chart) EnhancedMiningContext.RecordSave(_engine, finalPath);
    }

    private void WritePresentationBody(SceneSaveWriter file)
    {
		file.StoreBuffer(SceneScriptIdentity.Encode(_engine.Script.ScriptName));
		file.Store32((uint)_engine.Calender.Year);
		file.Store32((uint)_engine.Calender.Month);
		file.Store32((uint)_engine.Calender.Day);
		file.Store32((uint)_engine.Calender.DayOfWeek);
		file.StoreBuffer([.. Encoding.Unicode.GetBytes(_engine.AdvMain.TextLabel.Text).Concat(new byte[1024]).Take(1024)]);
		file.StoreBuffer([.. Encoding.Unicode.GetBytes(_engine.AdvMain.NameLabel.Text).Concat(new byte[16]).Take(16)]);
		file.Store32(_engine.Script.ScriptPos);
		for (int i = 0; i < _engine.GameFlags.Length; i++)
		{
			file.Store32((uint)_engine.GameFlags[i]);
		}
		for (int i = 0; i < _engine.Script.GloInts.Length; i++)
		{
			file.Store32((uint)_engine.Script.GloInts[i]);
		}
		for (int i = 0; i < _engine.Script.GloFloats.Length; i++)
		{
			file.StoreFloat(_engine.Script.GloFloats[i]);
		}
		file.Store32((uint)_engine.Script.JumpEntrys.Count);
		for (int i = 0; i < _engine.Script.JumpEntrys.Count; i++)
		{

			file.Store32(_engine.Script.JumpEntrys[i].Type);
			file.Store32(_engine.Script.JumpEntrys[i].Count);
			file.Store32(_engine.Script.JumpEntrys[i].Pos);
			file.Store32((uint)_engine.Script.JumpEntrys[i].Flag);
			for (int k = 0; k < 64; k++)
			{
				file.Store32(_engine.Script.JumpEntrys[i].PosArr[k]);
			}
			for (int k = 0; k < 64; k++)
			{
				file.Store32(_engine.Script.JumpEntrys[i].FlagArr[k]);
			}
		}
		file.Store32((uint)_engine.Script.Args.Count);
		for (int i = 0; i < _engine.Script.Args.Count; i++)
		{

			file.Store32((uint)_engine.Script.Args[i].CmdType);
			file.Store32((uint)_engine.Script.Args[i].ValType);
			file.Store32((uint)_engine.Script.Args[i].Value0);
			file.Store32((uint)_engine.Script.Args[i].IntValue);
			file.StoreFloat(_engine.Script.Args[i].FloatValue); // WA2: preserve operand bits
		}
		file.Store32((uint)_engine.CharItems.Count);
		for (int i = 0; i < _engine.CharItems.Count; i++)
		{

			file.Store32((uint)_engine.CharItems[i].pos);
			file.Store32((uint)_engine.CharItems[i].id);
			file.Store32((uint)_engine.CharItems[i].no);

		}
		file.Store32((uint)_engine.SelectItems.Count);
		for (int i = 0; i < _engine.SelectItems.Count; i++)
		{
			file.StoreBuffer([.. Encoding.Unicode.GetBytes(_engine.SelectItems[i].Text).Concat(new byte[64]).Take(64)]);
			file.Store32((uint)_engine.SelectItems[i].V1);
			file.Store32((uint)_engine.SelectItems[i].V2);
			file.Store32((uint)_engine.SelectItems[i].V3);
		}

		file.Store32((uint)_engine.TimeMode);
		file.Store32((uint)_engine.Label);
		file.Store32(0);
		file.StoreBuffer([.. Encoding.Unicode.GetBytes(_engine.BgInfo.Path ?? "").Concat(new byte[32]).Take(32)]);
		file.StoreFloat(_engine.BgInfo.Scale.X);
		file.StoreFloat(_engine.BgInfo.Scale.Y);
		file.StoreFloat(_engine.BgInfo.Offset.X);
		file.StoreFloat(_engine.BgInfo.Offset.Y);
		file.Store32((uint)_engine.BgInfo.Frame);
		file.Store32((uint)_engine.BgInfo.Type);
		file.Store32((uint)_engine.BgInfo.V1);
		file.Store32((uint)_engine.BgInfo.V2);
		file.Store32((uint)_engine.BgInfo.V3);
		file.Store32((uint)_engine.BgInfo.V4);
		file.Store32((uint)_engine.BgmInfo.Id);
		file.Store32((uint)_engine.BgmInfo.Loop);
		file.Store32((uint)_engine.BgmInfo.Volume);
		file.Store32((uint)_engine.CurMessageIdx);
		file.StoreBuffer([.. Encoding.ASCII.GetBytes(_engine.EffectMode).Concat(new byte[16]).Take(16)]);
		file.Store32((uint)_engine.AdvMain.TextLabel.Segment);
		file.Store32((uint)_engine.AdvMain.ParseMode);
		file.Store8((byte)(_engine.AdvMain.WaitKey ? 1 : 0));
		int seCount = _engine.SoundMgr.GetLoopSeAudioCount();
		file.Store32((uint)seCount);
		Wa2SeAudio[] seAudios = _engine.SoundMgr.SeAudios;
		for (int i = 0; i < seAudios.Length; i++)
		{
			if (seAudios[i].Loop && seAudios[i].Id >= 0)
			{
				file.Store32((uint)i);
				file.Store32((uint)seAudios[i].Id);
				file.Store32((uint)seAudios[i].Volume);
				file.Store8((byte)(seAudios[i].Loop ? 1 : 0));
			}
		}
		file.Store8((byte)(_engine.NovelMode ? 1 : 0));
		file.Store32((uint)_engine.ScriptStack.Count - 1);
		if (_engine.ScriptStack.Count > 1)
		{
			Wa2Script[] scripts = _engine.ScriptStack.ToArray();
			for (int i = 1; i < scripts.Length; i++)
			{
				SaveScript(file, scripts[i]);
			}
		}
		file.Store8((byte)(_engine.EroMode ? 1 : 0));
		file.Store32((uint)_engine.BmpDict.Count);
		foreach (int key in _engine.BmpDict.Keys)
		{
			file.Store32((uint)key);
			Wa2Sprite sprite = _engine.BmpDict[key];
			file.StoreBuffer([.. Encoding.Unicode.GetBytes(sprite.Path).Concat(new byte[32]).Take(32)]);
			if (sprite is BmpAnime)
			{
				file.Store32(1);
			}
			else if (sprite is Wa2Sprite)
			{
				file.Store32(0);
			}
			file.StoreFloat(sprite.Scale.X);
			file.StoreFloat(sprite.Offset.X);
			file.StoreFloat(sprite.Offset.Y);
			file.StoreFloat(sprite.Position.X);
			file.StoreFloat(sprite.Position.Y);
			file.Store32((uint)sprite.Mode);
			file.Store32((uint)sprite.ZIndex);
			file.StoreFloat(SceneBitmapOpacity.Read(sprite));
		}
		if (_engine.WeatherInfo != null)
        {
            file.Store32(1);
			file.Store32((uint)_engine.WeatherInfo.Flag);
			file.Store32((uint)_engine.WeatherInfo.SpeedX);
			file.Store32((uint)_engine.WeatherInfo.SpeedY);
			file.Store32((uint)_engine.WeatherInfo.Thrbulence);
			file.Store32((uint)_engine.WeatherInfo.Count);
			file.Store32((uint)_engine.WeatherInfo.Flag2);
			file.Store32((uint)_engine.WeatherInfo.Index);
        }
		else
        {
            file.Store32(0);
        }
		SaveBacklogs(file);
        TrialColor.Save(file);
        _engine.Motion.Save(file, _engine);
        TrialLocals.Save(file, _engine);
        SceneBitmapGeometry.Save(file, _engine);
        SceneScreenColor.Save(file, _engine);
    }
    public sealed class PreparedLoad
    {
        internal CoreSnapshot.Validated Core;
        internal Wa2GameSav Owner;
        internal int Slot;
        internal string SourcePath;
        internal string SourceSha256;
        internal bool Used;
    }
    public PreparedLoad PrepareLoad(int idx)
    {
        if(idx<0||idx>=100)throw new ArgumentOutOfRangeException(nameof(idx));
        return PrepareFrom(_engine.SavPath + string.Format("sav{0:D2}.sav", idx), idx);
    }
    public PreparedLoad PrepareQuickLoad() => PrepareFrom(QuickPath, -1);
    private PreparedLoad PrepareFrom(string path, int idx)
    {
        EnhancedFlowTrace.Mark("save.prepare.begin");
        TrialSave.Observe("load_before", idx, _engine);
        using FileAccess source = FileAccess.Open(path, FileAccess.ModeFlags.Read);
        EnhancedFlowTrace.Mark("save.prepare.source_hash.begin");
        string sourceHash = MiningSourceHash(source);
        EnhancedFlowTrace.Mark("save.prepare.source_hash.end");
        EnhancedFlowTrace.Mark("save.prepare.footer.begin");
        var restoredCore = CoreSnapshot.ReadFooter(source, _engine);
        EnhancedFlowTrace.Mark("save.prepare.footer.end");
        using var file = new SceneSaveReader(restoredCore.Presentation);
        EnhancedFlowTrace.Mark("save.prepare.preflight.begin");
        ScenePreflight.Validate(file, restoredCore, _engine);
        EnhancedFlowTrace.Mark("save.prepare.preflight.end");
        EnhancedFlowTrace.Mark("save.prepare.source_recheck.begin");
        if (sourceHash != MiningSourceHash(source)) throw new System.IO.IOException("Slot changed during load preparation");
        EnhancedFlowTrace.Mark("save.prepare.source_recheck.end");
        EnhancedFlowTrace.Mark("save.prepare.end");
        return new PreparedLoad{Core=restoredCore,Owner=this,Slot=idx,SourcePath=path,SourceSha256=sourceHash};
    }
    private static string MiningSourceHash(FileAccess source)
    {
        // Enhanced sidecar custody only; same open handle as the validated
        // load, not a later reread of a possibly replaced pathname.
        if (!EnhancedRuntime.Available || !EnhancedRuntime.Enabled) return null;
        EnhancedLookupSettings.Initialize();
        if (!EnhancedLookupSettings.Active || !EnhancedLookupSettings.CaptureHistory) return null;
        if (source == null) throw new System.IO.IOException("Slot could not be opened");
        ulong size = source.GetLength();
        if (size is 0 or > (8 << 20)) return null;
        ulong position = source.GetPosition(); source.Seek(0);
        byte[] bytes = source.GetBuffer((long)size); source.Seek(position);
        if ((ulong)bytes.Length != size) throw new System.IO.IOException("Mining slot binding read");
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }
    public void LoadData(int idx)=>ApplyLoad(PrepareLoad(idx));
    public void ApplyLoad(PreparedLoad prepared)
    {
        TakePreparedLoad(prepared);
        ApplyScene(prepared.Core);
        FinishLoad(prepared);
    }

    private void TakePreparedLoad(PreparedLoad prepared)
    {
        if(prepared==null||prepared.Owner!=this||prepared.Used||prepared.Core==null||prepared.Core.Applied||prepared.Core.Engine!=_engine||
           _engine!=Wa2EngineMain.Engine||_engine.CoreFault!=null)
            throw new InvalidOperationException("Prepared scene owner or lifetime differs");
        prepared.Used=true;
    }

    private sealed class LoadRecovery(Wa2EngineMain engine, CoreSnapshot.Validated scene)
    {
        public readonly CoreSnapshot.Validated Scene = scene;
        public readonly BacklogEntry[] Backlogs = engine.Backlogs.ToArray();
        public readonly VoiceInfo[] Voices = engine.VoiceInfos.ToArray();
        public readonly Wa2Timer AutoTimer = engine.AutoTimer;
        public readonly Wa2WaitTimer WaitTimer = engine.WaitTimer;
        public readonly bool AutoMode = engine.AutoMode;
        public readonly bool ClickedInWait = engine.ClickedInWait;
        public readonly Wa2AdvMain.AdvState DialogueState = engine.AdvMain.State;
        public readonly bool DialogueVisible = engine.AdvMain.Visible;
        public readonly Color DialogueModulate = engine.AdvMain.Modulate;
        public readonly int TextProgress = engine.AdvMain.TextProgress;
    }

    // The menu still owns input. Capture and apply synchronously so no game
    // tick or rendered frame can see the incoming scene before commit.
    internal Exception TryApplyPlayerLoad(PreparedLoad prepared, bool fromTitle = false)
    {
        LoadRecovery recovery = null;
        bool applying = false;
        try
        {
            TakePreparedLoad(prepared);
            if (fromTitle)
            {
                EnhancedFlowTrace.Mark("loadmenu.load.open_game.begin");
                _engine.UiMgr.OpenGame();
                EnhancedFlowTrace.Mark("loadmenu.load.open_game.end");
            }
            else
            {
                EnhancedFlowTrace.Mark("save.recovery.capture.begin");
                recovery = new LoadRecovery(_engine,
                    CoreSnapshot.CaptureForLoadRecovery(_engine, CaptureRecoveryPresentation()));
                EnhancedFlowTrace.Mark("save.recovery.capture.end");
                // Reset deactivates the timers in place. Retain the paused
                // instances for rollback and give the incoming scene its own.
                var autoTimer = new Wa2Timer();
                var waitTimer = new Wa2WaitTimer();
                _engine.AutoTimer = autoTimer;
                _engine.WaitTimer = waitTimer;
            }
            applying = true;
            ApplyScene(prepared.Core);
        }
        catch (Exception error)
        {
            if (!fromTitle && !applying) return error;
            if (recovery != null)
            {
                try
                {
                    EnhancedFlowTrace.Mark("save.recovery.restore.begin");
                    ApplyScene(recovery.Scene, recovery);
                    EnhancedFlowTrace.Mark("save.recovery.restore.end");
                    return error;
                }
                catch (Exception restoreError)
                {
                    error = new AggregateException("Native load and scene recovery failed", error, restoreError);
                }
            }
            try
            {
                EnhancedFlowTrace.Mark("save.recovery.title");
                _engine.UiMgr.ReturnToTitleAfterSceneFailure();
            }
            catch (Exception titleError)
            {
                error = new AggregateException("Native load could not return to title", error, titleError);
                _engine.BlockAfterLoadRecoveryFailure(error);
            }
            return error;
        }

        FinishLoad(prepared);
        return null;
    }

    private void ApplyScene(CoreSnapshot.Validated restoredCore, LoadRecovery recovery = null)
    {
        EnhancedFlowTrace.Mark("save.apply.begin");
        using var file=new SceneSaveReader(restoredCore.Presentation);
        // Every presentation read below uses the same checksummed, bounded
        // buffer. A file replacement cannot change fields after preflight.
        EnhancedFlowTrace.Mark("save.apply.reset.begin");
        _engine.Reset();
        EnhancedFlowTrace.Mark("save.apply.reset.end");
        EnhancedFlowTrace.Mark("save.apply.scalar_restore.begin");
		file.Seek(SceneSaveReader.TimestampBytes + SceneSaveReader.ThumbnailBytes);
		_engine.GameFlags = new int[0x1d];
		_engine.ScriptStack.Clear();
		_engine.Script = restoredCore.Frames[0].CreatePresentationShell(SceneScriptIdentity.Restore(file.GetBuffer(8), restoredCore.State.Frames[0].Name));
		_engine.Calender = new Calender()
		{
			Year = (int)file.Get32(),
			Month = (int)file.Get32(),
			Day = (int)file.Get32(),
			DayOfWeek = (int)file.Get32()
		};
		_engine.AdvMain.TextLabel.Text = Encoding.Unicode.GetString(file.GetBuffer(1024)).Replace("\0", "");
		_engine.AdvMain.NameLabel.Text = Encoding.Unicode.GetString(file.GetBuffer(16)).Replace("\0", "");
		_engine.Script.ScriptPos = file.Get32();
		for (int i = 0; i < 0x1d; i++)
		{
			_engine.GameFlags[i] = (int)file.Get32();
		}
		for (int i = 0; i < 26; i++)
		{
			_engine.Script.GloInts[i] = (int)file.Get32();
		}
		for (int i = 0; i < 26; i++)
		{
			_engine.Script.GloFloats[i] = file.GetFloat();
		}

		int JumpEntryCount = (int)file.Get32();
		GD.Print("跳转数量:", JumpEntryCount);
		for (int i = 0; i < JumpEntryCount; i++)
		{

			_engine.Script.JumpEntrys.Add(new());
			_engine.Script.JumpEntrys[i].Type = file.Get32();
			_engine.Script.JumpEntrys[i].Count = file.Get32();
			_engine.Script.JumpEntrys[i].Pos = file.Get32();
			_engine.Script.JumpEntrys[i].Flag = (int)file.Get32();
			for (int k = 0; k < 64; k++)
			{
				_engine.Script.JumpEntrys[i].PosArr[k] = file.Get32();
			}
			for (int k = 0; k < 64; k++)
			{
				_engine.Script.JumpEntrys[i].FlagArr[k] = file.Get32();
			}

		}
		int ArgsCount = (int)file.Get32();
		for (int i = 0; i < ArgsCount; i++)
		{
			_engine.Script.Args.Add(new());
			_engine.Script.Args[i].CmdType = (CmdType)file.Get32();
			_engine.Script.Args[i].ValType = (ValueType)file.Get32();
			_engine.Script.Args[i].Value0 = (int)file.Get32();
			_engine.Script.Args[i].IntValue = (int)file.Get32();
			_engine.Script.Args[i].FloatValue = file.GetFloat();
		}

		int charCount = (int)file.Get32();
		GD.Print("角色数", charCount);
		for (int i = 0; i < charCount; i++)
		{

			_engine.CharItems.Add(new CharItem()
			{
				pos = (int)file.Get32(),
				id = (int)file.Get32(),
				no = (int)file.Get32()
			});
		}
		int selectCount = (int)file.Get32();
		// GD.Print("选项数量:", selectCount);
		for (int i = 0; i < selectCount; i++)
		{

			_engine.SelectItems.Add(new SelectItem()
			{
				Text = Encoding.Unicode.GetString(file.GetBuffer(64)).Replace("\0", ""),
				V1 = (int)file.Get32(),
				V2 = (int)file.Get32(),
				V3 = (int)file.Get32()
			});
		}
		GD.Print("日期位置", file.GetPosition());

		_engine.TimeMode = (int)file.Get32();
		_engine.Label = (int)file.Get32();
		file.Get32();
		_engine.BgInfo.Path = Encoding.Unicode.GetString(file.GetBuffer(32)).Replace("\0", "");
		_engine.BgInfo.Scale.X = file.GetFloat();
		_engine.BgInfo.Scale.Y = file.GetFloat();
		_engine.BgInfo.Offset.X = file.GetFloat();
		_engine.BgInfo.Offset.Y = file.GetFloat();
		_engine.BgInfo.Frame = (int)file.Get32();
		_engine.BgInfo.Type = (int)file.Get32();
		_engine.BgInfo.V1 = (int)file.Get32();
		_engine.BgInfo.V2 = (int)file.Get32();
		_engine.BgInfo.V3 = (int)file.Get32();
		_engine.BgInfo.V4 = (int)file.Get32();
		_engine.BgmInfo.Id = (int)file.Get32();
		_engine.BgmInfo.Loop = (int)file.Get32();
		_engine.BgmInfo.Volume = (int)file.Get32();
        int savedMessageIdx = (int)file.Get32();
		_engine.EffectMode = file.GetBuffer(16).GetStringFromAscii().Replace("\0", "");
		_engine.AdvMain.TextLabel.Segment = (int)file.Get32();
		_engine.AdvMain.ParseMode = (int)file.Get32();
		_engine.AdvMain.WaitKey = file.Get8() == 1;
        EnhancedFlowTrace.Mark("save.apply.scalar_restore.end");
        EnhancedFlowTrace.Mark("save.apply.looping_se.begin");
		int seCount = (int)file.Get32();
		for (int i = 0; i < seCount; i++)
		{
			int channel = (int)file.Get32();
			int id = (int)file.Get32();
			int volume = (int)file.Get32();
			bool loop = file.Get8() == 1;
            if(!loop)throw new System.IO.InvalidDataException("Saved SE entry must be looping");
            _engine.SoundMgr.SeAudios[channel].RestoreLoop(id,volume,_engine.Prefs);
		}
		_engine.AdvMain.SetNovelMode(file.Get8() == 1);
        EnhancedFlowTrace.Mark("save.apply.looping_se.end");
        EnhancedFlowTrace.Mark("save.apply.script_stack.begin");
		List<Wa2Script> scripts = new();
		scripts.Add(_engine.Script);
        int callerCount = (int)file.Get32(); // WA2: read the stack count exactly once
        for (int i = 0; i < callerCount; i++)
		{
			Wa2Script script = LoadScript(file, restoredCore.State.Frames[i + 1].Name, restoredCore.Frames[i + 1]);
			scripts.Add(script);
		}
		scripts.Reverse();
		_engine.ScriptStack = new Stack<Wa2Script>(scripts);
        // SetScriptIdx is a live story transition: it marks the outgoing
        // script's next line read. Restoring an existing slot has no such edge.
        _engine.ScriptIdx = restoredCore.State.ScriptIndex;
        _engine.CurMessageIdx = savedMessageIdx;
        EnhancedFlowTrace.Mark("save.apply.script_stack.end");
		_engine.EroMode = file.Get8() == 1;
		if (recovery == null && _engine.AdvMain.ParseMode == 0)
		{
			_engine.AdvMain.ParseMode = 2;
		}
		if (selectCount > 0)
		{
            // Choice UI is rebuilt after the validated interpreter is committed.
		}
        EnhancedFlowTrace.Mark("save.apply.bitmaps.begin");
		int bmpCont = (int)file.Get32();
		for (int i = 0; i < bmpCont; i++)
		{
			Wa2Sprite sprite;
			int key = (int)file.Get32();
			string path = Encoding.Unicode.GetString(file.GetBuffer(32)).Replace("\0", "");
			int type = (int)file.Get32();
			float scale = file.GetFloat();
			float offsetX = file.GetFloat();
			float offsetY = file.GetFloat();
			float posX = file.GetFloat();
			float poxY = file.GetFloat();
			int mode = (int)file.Get32();
			int layer = (int)file.Get32();
			float aplha = file.GetFloat();
			if (type == 0)
			{
				sprite = new Wa2Sprite();
				sprite.Path = path;
				if (path.EndsWith(".tga"))
				{
					sprite.Texture = Wa2Resource.LoadTgaImage(path);
				}
				else
				{
					sprite.Texture = Wa2Resource.LoadBmpImage(path);
				}
			}
			else if (type == 1)
			{
				sprite = new BmpAnime(path);
				(sprite as BmpAnime).SetFrameInfo(0);

			}
			else
			{
				continue;
			}
			sprite.Scale = new Vector2(scale, scale);
			sprite.Offset = new Vector2(offsetX, offsetY);
			sprite.Position = new Vector2(posX, poxY);
			sprite.SetMode(mode);
			sprite.ZIndex = layer;
			SceneBitmapOpacity.Set(sprite, aplha);
			_engine.BmpDict.Add(key, sprite);
			Callable.From(() => {
                if (GodotObject.IsInstanceValid(sprite) && !sprite.IsQueuedForDeletion() &&
                    _engine.BmpDict.TryGetValue(key, out var current) && current == sprite)
                    _engine.BmpContainer.AddChild(sprite);
            }).CallDeferred();
		}
        EnhancedFlowTrace.Mark("save.apply.bitmaps.end");
        EnhancedFlowTrace.Mark("save.apply.weather.begin");
		if (HasBytes(file, 4) && file.Get32() == 1 && HasBytes(file, 28))
        {
			int v1=(int)file.Get32();
			int v2=(int)file.Get32();
			int v3=(int)file.Get32();
			int v4=(int)file.Get32();
			int v5=(int)file.Get32();
			int v6=(int)file.Get32();
			int v7=(int)file.Get32();
            // Original current-load code requests initial population and uses
            // draw group 2. Particle state/RNG is not read from the slot.
            _engine.SetWeather(v1 | 0x100,v2,v3,v4,v5,2,v7);
        }
        EnhancedFlowTrace.Mark("save.apply.weather.end");
        EnhancedFlowTrace.Mark("save.apply.backlogs.begin");
		EnhancedBacklogWindow.CloseForSession(_engine);
		EnhancedEnglishPanel.CloseForSession(_engine);
		_engine.Backlogs.Clear();
		LoadBacklogs(file);
        SceneTextProvenance.Restore(restoredCore.State.TextSources,_engine);
        // Reset clears the current message's logical voice list. Inline
        // SetMessageE appends to that list and replaces the last backlog row;
        // leaving it empty drops the pre-save segment on the next append.
        // Rebuild only the matching current-message context from the validated
        // backlog. This is metadata, not a request to restart voice playback.
        if (_engine.Backlogs.Count > 0 &&
            _engine.Backlogs[^1].Text == _engine.AdvMain.TextLabel.Text)
            _engine.VoiceInfos.AddRange(_engine.Backlogs[^1].VoiceInfos);
        EnhancedFlowTrace.Mark("save.apply.backlogs.end");
        EnhancedFlowTrace.Mark("save.apply.extensions.begin");
        TrialColor.LoadSave(file, _engine);
        _engine.Motion.Load(file, _engine);
        TrialLocals.Load(file, _engine);
        SceneBitmapGeometry.Load(file, _engine);
        SceneScreenColor.Load(file, _engine);
        _engine.SkipState.BeforeMessage();
        EnhancedFlowTrace.Mark("save.apply.extensions.end");
        EnhancedFlowTrace.Mark("save.apply.text_setup.begin");
		_engine.AdvMain.ShowText(fade: false, recordRead: false);
        EnhancedFlowTrace.Mark("save.apply.text_setup.end");
        EnhancedFlowTrace.Mark("save.apply.bgm.begin");
		_engine.SoundMgr.PlayBgm(_engine.BgmInfo.Id, _engine.BgmInfo.Loop != 0, _engine.BgmInfo.Volume, recordListen: false);
        EnhancedFlowTrace.Mark("save.apply.bgm.end");
        EnhancedFlowTrace.Mark("save.apply.background.begin");
		_engine.BgTexture.SetCurTexture(TrialColor.Enabled ? TrialColor.LoadBackground(_engine.BgInfo.Path) : Wa2Resource.GetTgaImage(_engine.BgInfo.Path));
		_engine.BgTexture.SetCurScale(_engine.BgInfo.Scale);
		_engine.BgTexture.SetCurOffset(_engine.BgInfo.Offset);
        EnhancedFlowTrace.Mark("save.apply.background.end");
        EnhancedFlowTrace.Mark("save.apply.characters.begin");
        _engine.Motion.Apply(_engine);
		_engine.UpdateChar(0f);
        EnhancedFlowTrace.Mark("save.apply.characters.end");
        EnhancedFlowTrace.Mark("save.apply.core_commit.begin");
        CoreSnapshot.Apply(restoredCore, _engine);
        EnhancedFlowTrace.Mark("save.apply.core_commit.end");
        // A player slot load is not an exact internal core rewind: both
        // original restore versions clear auto, its counter and latched skip.
        // See SCENE_SAVE_BOUNDARIES.md and native-load-policy-movie-auto-01.
        // Keep CoreSnapshot.Apply exact for interpreter checkpoint/replay use.
        if (recovery == null)
        {
            _engine.StopAutoMode();
            _engine.SkipMode = false;
            _engine.InputHost.Data.Policy.gate_b = 0;
        }
        else
        {
            _engine.AutoMode = recovery.AutoMode;
            _engine.AutoTimer = recovery.AutoTimer;
            _engine.WaitTimer = recovery.WaitTimer;
            _engine.ClickedInWait = recovery.ClickedInWait;
            _engine.AdvMain.State = recovery.DialogueState;
            _engine.AdvMain.Visible = recovery.DialogueVisible;
            _engine.AdvMain.Modulate = recovery.DialogueModulate;
            _engine.AdvMain.TextProgress = recovery.TextProgress;
            // Mining binds to backlog row identity. Keep existing context and
            // in-flight requests attached to the original rows on rollback.
            _engine.Backlogs.Clear();
            _engine.Backlogs.AddRange(recovery.Backlogs);
            _engine.VoiceInfos.Clear();
            _engine.VoiceInfos.AddRange(recovery.Voices);
        }
        // Reset shows ordinary controls. Reapply the restored script-demo
        // presentation without changing its mode, timers or save eligibility.
        _engine.AdvMain.SetDemoMode(_engine.DemoMode);
        if (_engine.SelectItems.Count > 0) _engine.ShowSelectMessage();
        EnhancedFlowTrace.Mark("save.apply.dialogue_rebuild.begin");
        RefreshRestoredDialogueView();
        EnhancedFlowTrace.Mark("save.apply.dialogue_rebuild.end");

		file.Close();
	}

    private void FinishLoad(PreparedLoad prepared)
    {
        // The scene has committed. Optional progress/bookkeeping must never
        // turn a usable scene into a speculative load failure.
        try { _engine.SoundMgr.RecordBgmListen(); }
        catch (Exception error) { GD.PushWarning("Native load BGM history: " + error.Message); }
        TrialSave.Observe("load_after", prepared.Slot, _engine);
        EnhancedFlowTrace.Mark("save.apply.sidecar_history.begin");
        try { EnhancedMiningContext.RestoreSavedHistory(_engine, prepared.SourcePath, prepared.SourceSha256); }
        catch (Exception error) { GD.PushWarning("Native load mining history: " + error.Message); }
        EnhancedFlowTrace.Mark("save.apply.sidecar_history.end");
        EnhancedFlowTrace.Mark("save.apply.end");
    }
    private void RefreshRestoredDialogueView()
    {
        var adv = _engine.AdvMain;
        if (adv.State != Wa2AdvMain.AdvState.WAIT_CLICK) return;
        // Reset clears the label's glyph cache. Restoring Text/Segment alone
        // leaves a blank first frame until the next scheduled game update.
        // Rebuild the same waiting-page view without advancing timers, motion,
        // script input, read state, or the side-effecting skip query.
        var rendered = adv.TextLabel.Update(0);
        adv.WaitSprite.Position = adv.TextLabel.Position + rendered.EndPosition;
        // Original dialogue restoration recreates both page-marker instances.
        // A player load restarts this animation; it does not restore its phase.
        // See SCENE_PHASE_POLICY.md and native-marker-phase evidence.
        adv.ResetWaitMarkerClock();
        // Rebuild the ordinary waiting view immediately, including visibility.
        // A held-skip query has side effects and remains in the normal input
        // update; do not invoke it while committing the loaded scene.
        if (!_engine.Skipping && !_engine.SkipMode)
            adv.WaitSprite.Visible = !adv.SelectMessageContainer.Visible && !_engine.AutoMode && !_engine.DemoMode;
        adv.IsReadTexture.Visible = _engine.HasReadMessage;
        adv.AutoModeTexture.Visible = _engine.AutoMode;
        adv.SkipModeTexture.Visible = _engine.SkipMode;
    }
	private void SaveBacklogs(SceneSaveWriter file)
	{
		file.StoreBuffer(Encoding.ASCII.GetBytes(BacklogExtensionMagic));
		file.Store32(BacklogExtensionVersion);
		file.Store32((uint)_engine.Backlogs.Count);
		foreach (BacklogEntry backlog in _engine.Backlogs)
		{
			SaveString(file, backlog.Name);
			SaveString(file, backlog.Text);
			file.Store32((uint)backlog.Segment);
			file.Store32((uint)backlog.VoiceInfos.Count);
			foreach (VoiceInfo voiceInfo in backlog.VoiceInfos)
			{
				file.Store32((uint)voiceInfo.Chr);
				file.Store32((uint)voiceInfo.Id);
				file.Store32((uint)voiceInfo.Label);
				file.Store32((uint)voiceInfo.Volume);
			}
		}
	}
	private void LoadBacklogs(SceneSaveReader file)
	{
		if (!HasBytes(file, 12))
		{
			return;
		}
		string magic = file.GetBuffer(4).GetStringFromAscii();
		if (magic != BacklogExtensionMagic)
		{
			return;
		}
		uint version = file.Get32();
		if (version != BacklogExtensionVersion)
		{
			return;
		}
		uint count = file.Get32();
		if (count > MaxBacklogEntries)
		{
			return;
		}

		List<BacklogEntry> backlogs = new();
		for (int i = 0; i < count; i++)
		{
			if (!LoadString(file, out string name) || !LoadString(file, out string text) || !LoadInt(file, out int segment) || !LoadInt(file, out int voiceCount))
			{
				return;
			}
			if (voiceCount < 0 || voiceCount > MaxVoiceInfosPerBacklog)
			{
				return;
			}

			BacklogEntry backlog = new()
			{
				Name = name,
				Text = text,
				Segment = segment
			};
			for (int k = 0; k < voiceCount; k++)
			{
				if (!LoadInt(file, out int chr) || !LoadInt(file, out int id) || !LoadInt(file, out int label) || !LoadInt(file, out int volume))
				{
					return;
				}
				backlog.VoiceInfos.Add(new VoiceInfo()
				{
					Chr = chr,
					Id = id,
					Label = label,
					Volume = volume
				});
			}
			backlogs.Add(backlog);
		}

		_engine.Backlogs.AddRange(backlogs);
	}
	private void SaveString(SceneSaveWriter file, string value)
	{
		byte[] bytes = Encoding.UTF8.GetBytes(value ?? "");
		file.Store32((uint)bytes.Length);
		if (bytes.Length > 0)
		{
			file.StoreBuffer(bytes);
		}
	}
	private bool LoadString(SceneSaveReader file, out string value)
	{
		value = "";
		if (!HasBytes(file, 4))
		{
			return false;
		}
		uint length = file.Get32();
		if (length > MaxBacklogStringBytes || !HasBytes(file, length))
		{
			return false;
		}
		if (length == 0)
		{
			return true;
		}
		value = Encoding.UTF8.GetString(file.GetBuffer((long)length));
		return true;
	}
	private bool LoadInt(SceneSaveReader file, out int value)
	{
		value = 0;
		if (!HasBytes(file, 4))
		{
			return false;
		}
		value = (int)file.Get32();
		return true;
	}
	private bool HasBytes(SceneSaveReader file, ulong byteCount)
	{
		return file.GetPosition() + byteCount <= file.GetLength();
	}
	public void SaveScript(FileAccess file, Wa2Script script)
        => SaveScript(new SceneSaveWriter(file), script);

	private void SaveScript(SceneSaveWriter file, Wa2Script script)
	{
		file.StoreBuffer(SceneScriptIdentity.Encode(script.ScriptName));
		file.Store32(script.ScriptPos);
		for (int i = 0; i < script.GloInts.Length; i++)
		{
			file.Store32((uint)script.GloInts[i]);
		}
		for (int i = 0; i < script.GloFloats.Length; i++)
		{
			file.StoreFloat(script.GloFloats[i]);
		}
		file.Store32((uint)script.JumpEntrys.Count);
		for (int i = 0; i < script.JumpEntrys.Count; i++)
		{

			file.Store32(script.JumpEntrys[i].Type);
			file.Store32(script.JumpEntrys[i].Count);
			file.Store32(script.JumpEntrys[i].Pos);
			file.Store32((uint)script.JumpEntrys[i].Flag);
			for (int k = 0; k < 64; k++)
			{
				file.Store32(script.JumpEntrys[i].PosArr[k]);
			}
			for (int k = 0; k < 64; k++)
			{
				file.Store32(script.JumpEntrys[i].FlagArr[k]);
			}
		}
		file.Store32((uint)script.Args.Count);
		for (int i = 0; i < script.Args.Count; i++)
		{

			file.Store32((uint)script.Args[i].CmdType);
			file.Store32((uint)script.Args[i].ValType);
			file.Store32((uint)script.Args[i].Value0);
			file.Store32((uint)script.Args[i].IntValue);
			file.StoreFloat(script.Args[i].FloatValue); // WA2: preserve operand bits
		}
	}
	public Wa2Script LoadScript(FileAccess file)=>LoadScript(new SceneSaveReader(file));
	public Wa2Script LoadScript(SceneSaveReader file)
		=> LoadScript(file, null);
	private Wa2Script LoadScript(SceneSaveReader file, string validatedName)
        => LoadScript(file, validatedName, null);
    private Wa2Script LoadScript(SceneSaveReader file, string validatedName, Wa2Script validatedFrame)
	{
		byte[] field = file.GetBuffer(8);
        string name = validatedName == null
			? field.GetStringFromAscii().Replace("\0", "")
			: SceneScriptIdentity.Restore(field, validatedName);
        Wa2Script script = validatedFrame == null ? new(name) : validatedFrame.CreatePresentationShell(name);
		script.ScriptPos = file.Get32();
		for (int i = 0; i < 26; i++)
		{
			script.GloInts[i] = (int)file.Get32();
		}
		for (int i = 0; i < 26; i++)
		{
			script.GloFloats[i] = file.GetFloat();
		}

		int JumpEntryCount = (int)file.Get32();
		GD.Print("跳转数量:", JumpEntryCount);
		for (int i = 0; i < JumpEntryCount; i++)
		{

			script.JumpEntrys.Add(new());
			script.JumpEntrys[i].Type = file.Get32();
			script.JumpEntrys[i].Count = file.Get32();
			script.JumpEntrys[i].Pos = file.Get32();
			script.JumpEntrys[i].Flag = (int)file.Get32();
			for (int k = 0; k < 64; k++)
			{
				script.JumpEntrys[i].PosArr[k] = file.Get32();
			}
			for (int k = 0; k < 64; k++)
			{
				script.JumpEntrys[i].FlagArr[k] = file.Get32();
			}

		}
		int ArgsCount = (int)file.Get32();
		for (int i = 0; i < ArgsCount; i++)
		{
			script.Args.Add(new());
			script.Args[i].CmdType = (CmdType)file.Get32();
			script.Args[i].ValType = (ValueType)file.Get32();
			script.Args[i].Value0 = (int)file.Get32();
			script.Args[i].IntValue = (int)file.Get32();
			script.Args[i].FloatValue = file.GetFloat();
		}
		return script;
	}
}
