// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese WA2 compatibility; see ../UPSTREAM.json and ../NOTICE.
using Godot;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
public class BacklogEntry
{

	public string Name;
	public string Text;
    public JapaneseTextSource NameSource, TextSource;
    public SceneTextProvenance.MessageContext OriginalMessages;
	public int Segment;
	public List<VoiceInfo> VoiceInfos = new();
}
public partial class Wa2EngineMain : Control
{
	public enum Language
	{
		CN,
		JP,
		EN
	}
	public enum GameState
	{
		NONE,
		LOGO,
		OP,
		TITLE,
		GAME,

	}
	[Export]
	public Control BmpContainer;
	[Export]
	public AnimatorMgr AnimatorMgr;
	// [Export]
	// public int Mode;
	// [Export]
	// public TextureRect Texture;
	// Called when the node enters the scene tree for the first time.
	public Wa2GameSav GameSav;
	[Export]
	public SubtitleMgr SubtitleMgr;
	[Export]
	public ErrorMessage ErrorMessage;
	[Export]
	public AnimatedSprite2D Rain;
	// public int CurSelect=0;

	// public int[] GameFlags = new int[1024];
	// public int _frame;
	// public List<string> Texts = new();
	public List<BacklogEntry> Backlogs = new();
	public bool EroMode = false;
	// public int BgType = 0;
	public bool TestMode = true;
	public bool SkipMode = false;
	public bool SkipDisable = false;
	public int ReplayMode = 0;
	public bool AutoMode = false;
	public bool NovelMode = false;
	public bool ClickedInWait;
	public int CurMessageIdx;
	public static Wa2EngineMain Engine;
	public Wa2Var SelectVar;
	public double PressedTime = 0.0f;
	public bool IsPressed = false;
	public int SelectIdx = -1;
	public int ScriptIdx;
	public int Year;
	public int Month;
	public int Day;
	public int TimeMode;
	public int StartTime;
	public bool WaitSe = false;
	public Wa2Prefs Prefs;
	public int Label;
	public bool Skipping = false;
	public bool DemoMode = false;
	public string SavPath = "user://";
	public Language Lang = Language.JP; // WA2 research: original Japanese profile before child initialization

	[Export]
	public VideoPlayback VideoPlayer;
	[Export]
	public Node CharGroup;
	public Wa2Image[] Chars;
	[Export]
	public SubViewportContainer SubViewport;
	[Export]
	public Viewport Viewport;
	[Export]
	public Wa2AdvMain AdvMain;
	[Export]
	public Wa2UiMgr UiMgr;
	[Export]
	public Wa2SoundMgr SoundMgr;
	[Export]
	public Wa2Image BgTexture;
	[Export]
	public Wa2Image MaskTexture;
	[Export]
	public GpuParticles2D WeatherParticles;
	public WeatherMode4View Mode4Weather { get; private set; }
	private StoryMode3Mask0NativeAdapterV1_20261020 storySnow;
	private ulong storySnowVisit;
	private SceneColorComposition sceneColorComposition;
    private SceneImagePresentation sceneImagePresentation;
    public Node ImageWeatherBody => sceneImagePresentation?.Busy==true?sceneImagePresentation.WeatherBody:null;
    public object ObserveImagePresentation()=>sceneImagePresentation?.Observe();
    public void ValidateImagePresentationSave()
    {
        if(sceneImagePresentation?.Busy==true)
            throw new System.IO.InvalidDataException("Unsettled image presentation cannot be saved");
    }
    public bool ApplyImagePresentationMotion(Vector2 oldScale,Vector2 oldPivot,Vector2 oldOffset,
        Vector2 selectedScale,Vector2 selectedPivot,Vector2 selectedOffset)
    {
        if(sceneImagePresentation?.Busy!=true)return false;
        sceneImagePresentation.ApplyMotion(oldScale,oldPivot,oldOffset,selectedScale,selectedPivot,selectedOffset);
        return true;
    }
	// Process-local randomness survives weather replacement and slot loading.
	// Other legacy emitters still own their GPU RNG; matching the original
	// parent's complete CRT consumption is a separate compatibility limit.
	public readonly WeatherRandomStream WeatherRandom = new(GD.Randi());
	// Disabled Title-source composition observes semantic clear/start events.
	// Initial null is UNKNOWN; these tokens are not original memory snapshots.
	public sealed class BaseTitleWeatherLifecycleObservation
	{
		public ulong Revision { get; }
		public string Origin { get; }
		public int RequestedKind { get; }
		public int Active { get; } // -1 UNKNOWN; fixed603/703 successful setup1; completed reset0.
		public bool CompletedReset { get; }
		public bool OriginalGlobalWeatherMemoryAccepted => false;
		internal BaseTitleWeatherLifecycleObservation(ulong revision,string origin,int kind,int active,bool reset)
		{Revision=revision;Origin=origin;RequestedKind=kind;Active=active;CompletedReset=reset;}
	}
	private readonly object _baseTitleWeatherLifecycleGate = new object();
	private ulong _baseTitleWeatherLifecycleRevision;
	private BaseTitleWeatherLifecycleObservation _baseTitleWeatherLifecycle;
	public BaseTitleWeatherLifecycleObservation BaseTitleWeatherLifecycle
	{get {lock(_baseTitleWeatherLifecycleGate)return _baseTitleWeatherLifecycle;}}
	private BaseTitleWeatherLifecycleObservation PublishBaseTitleWeatherLifecycleLocked(string origin,int kind,int active,bool reset)
	{
		var next = new BaseTitleWeatherLifecycleObservation(checked(++_baseTitleWeatherLifecycleRevision),origin,kind,active,reset);
		_baseTitleWeatherLifecycle=next;return next;
	}
	private BaseTitleWeatherLifecycleObservation BeginBaseTitleWeatherLifecycle(string origin,int kind)
	{
		BaseTitleWeatherLifecycleObservation attempt;
		lock(_baseTitleWeatherLifecycleGate)
			attempt=PublishBaseTitleWeatherLifecycleLocked(origin,kind,-1,false);
		// Invalidate a prior CPU publication BEFORE any native weather work.
		// No notification runs under the observation lock; no provider is read.
		if(GodotObject.IsInstanceValid(UiMgr)&&GodotObject.IsInstanceValid(UiMgr.TitleMenu))
			UiMgr.TitleMenu.InvalidateBaseTitleCpuWeatherLifecycleCandidate();
		return attempt;
	}
	private void CompleteBaseTitleWeatherLifecycle(BaseTitleWeatherLifecycleObservation attempt,int active,bool reset)
	{
		lock(_baseTitleWeatherLifecycleGate)
		{
			if(!ReferenceEquals(attempt,_baseTitleWeatherLifecycle))return;
			PublishBaseTitleWeatherLifecycleLocked(reset?"ResetWeatherCompleted":"FixedSetWeatherCompleted",attempt.RequestedKind,active,reset);
		}
	}
	internal bool TryCommitBaseTitleFixedWeatherRequest(BaseTitleWeatherLifecycleObservation expectedReset,int rawKind,
		out BaseTitleWeatherLifecycleObservation committed)
	{
		if(rawKind!=0x603&&rawKind!=0x703)throw new System.ArgumentException("Only fixed Title603/703 semantic commits");
		lock(_baseTitleWeatherLifecycleGate)
		{
			committed=null;
			if(expectedReset==null||!ReferenceEquals(expectedReset,_baseTitleWeatherLifecycle)||
				!expectedReset.CompletedReset||expectedReset.Active!=0||expectedReset.RequestedKind!=0)return false;
			// Lock-serialized compare-and-publish of the EXACT reset token after
			// host success. No GPU SetWeather, original memory write or RNG call.
			committed=PublishBaseTitleWeatherLifecycleLocked("TitleCpuFixedRequest",rawKind,1,false);return true;
		}
	}
	public WeatherInfo WeatherInfo;
	private readonly List<GpuParticles2D> ExtraWeatherParticles = new();
	private readonly List<AtlasTexture> SakuraWeatherTextures = new();
	private const float SakuraParticleTextureScale = 1.0f;
	private const int SakuraParticleColumns = 12;
	private const int SakuraParticleRows = 2;
	private const int SakuraParticleFrameCount = SakuraParticleColumns * SakuraParticleRows;
	private const float SakuraParticleFrameRate = 12.0f;
	private const int SnowLargeLayerModeExcludeLarge = 1;
	private const int SnowLargeLayerModeOnlyLarge = 2;
	private double SakuraWeatherAnimationTime = 0.0;
	private int SakuraWeatherFrame = -1;
    // Original movie input branch permits IDs below 200 and any nonzero read
    // value. It queries the current flag, rather than caching equality to one.
    public bool HasPlayMovie => _movieReadFlag < 200 || ReadSysFlag(_movieReadFlag) != 0;
    private int _movieReadFlag = -1;
    private enum MovieStage { Idle, Loading, Playing }
    private MovieStage _movieStage;
    private string _movieLoadingName = "";
    // Original command 193 waits for movie ownership, including Pause. Loading
    // is asynchronous here; successful initialization remains pending until
    // cleanup. IsPlaying is false both before loading and during a pause.
    public bool IsMoviePending => _movieStage != MovieStage.Idle;
	public GameState State = GameState.NONE;
	public Wa2WaitTimer WaitTimer = new();
	public Wa2Timer AutoTimer = new();
	public List<VoiceInfo> VoiceInfos = new();
	public bool HasReadMessage = false; // Display cache, not the next-read Skip decision.
    public TrialSkip SkipState = new();
	public List<SelectItem> SelectItems = new();
	public Calender Calender = new();
	// public string FirstSentence;
	// public string CharName;
	public List<CharItem> CharItems = new();
	// public bool MessageHasRead = true;
	// public Wa2Timer SeWaitTimer = new();
	public float FrameTime { private set; get; } = 1.0f / 60;
	public float ScriptFrameTime { private set; get; } = 1.0f / 60;
	public Wa2Script Script;
	public Stack<Wa2Script> ScriptStack = new();
	public readonly CoreInputHost InputHost = new();
	public readonly CoreScheduler.State Scheduler = new();
	public Exception CoreFault { get; private set; }
    internal void BlockAfterLoadRecoveryFailure(Exception error)
    {
        // A second recovery failure must leave the interpreter inert even if
        // a callback already installed part of the destination scene.
        CoreFault = error;
        SubViewport.Hide();
        AdvMain.Hide();
        GD.PushError(error.ToString());
    }

    internal void RecoverRouteScene(Wa2GameSav.PreparedLoad checkpoint)
    {
        if (!EnhancedRouteCoordinator.GameplayBlocked) throw new InvalidOperationException("Route recovery must own input");
        CoreFault = null;
        if (checkpoint != null) GameSav.ApplyLoad(checkpoint);
        else { Reset(); UiMgr.OpenTitleMenu(); }
    }
	private bool InScheduledUpdate;
	private bool ParsedScheduledUpdate;
	public CoreScheduler.Decision? LastSchedulerDecision { get; private set; }
	public int CoreLogicalNow { get; private set; }
	private bool CoreClockAnchored;
	private ulong CoreClockRawAnchor;
	private int CoreClockLogicalAnchor;
	private readonly EnhancedPresentationCadence presentationCadence = new();
	private Func<long, int, int> presentationUpdate;
	private bool presentationCadenceActive;
	private void ResetPresentationCadence()
	{
		// Transient presentation phase only; preserve all six saved scheduler cells.
		presentationCadence.Reset(CoreLogicalNow);
		presentationCadenceActive = false;
	}
	public void RestoreCoreClock(int logicalNow)
	{
		CoreLogicalNow = logicalNow;
		CoreClockLogicalAnchor = logicalNow;
		CoreClockRawAnchor = Time.GetTicksMsec();
		CoreClockAnchored = true;
		ResetPresentationCadence();
	}
	public int ReadCoreLogicalClock()
	{
		ulong raw = Time.GetTicksMsec();
		if (!CoreClockAnchored)
		{
			CoreClockRawAnchor = raw;
			CoreClockLogicalAnchor = CoreLogicalNow;
			CoreClockAnchored = true;
		}
		return unchecked(CoreClockLogicalAnchor + (int)(raw - CoreClockRawAnchor));
	}
	public Wa2Func Func;
	public Wa2Encoding Wa2Encoding;
	public FileAccess SysSav;
	public Dictionary<int, Wa2Sprite> BmpDict = new();
	public string EffectMode = "";
	// public int TimeMode;
	// public int Label=-1;

	public BgmInfo BgmInfo = new();
	public BgInfo BgInfo = new();
	public Color FBColor = new(0.5f, 0.5f, 0.5f, 1);
    public readonly SceneScreenFade ScreenFade = new();
    public bool HasSceneAnimation => ScreenFade.Active || sceneImagePresentation?.Active==true || AnimatorMgr.WaitAnimation();
    public void StepScreenFade(int rate=60)
    {
        ScreenFade.Step(rate,SkipState.Query(this,false));
        int[] rgb=ScreenFade.Current;
        SetFBColor(new Color(rgb[0]/255f,rgb[1]/255f,rgb[2]/255f));
    }
	public bool IsClick;
	public int[] GameFlags = new int[0x1d];
	public double ScriptDelta = 0.0f;
	public double FrameDelta = 0.0f;
    public TrialMotion Motion = new();
	// 1. 定义映射表（建议作为类成员，避免每次调用都重新创建）
	private static readonly Dictionary<string, string> VideoPathMap = new Dictionary<string, string>
{
    // 根目录分类
    { "mv00", "mv000.pak" }, { "mv10", "mv100.pak" }, { "mv11", "mv110.pak" },
	{ "mv12", "mv120.pak" }, { "mv13", "mv130.pak" }, { "mv14", "mv140.pak" },
	{ "mv20", "mv200.pak" }, { "mv21", "mv210.pak" }, { "mv22", "mv220.pak" },
	{ "mv23", "mv230.pak" }, { "mv24", "mv240.pak" },

    // IC 目录分类
    { "mv01", "IC/mv010.pak" },
	{ "mv02", "IC/mv020.pak" },

    // 特殊处理：物理文件名是大写的 MV
    { "mv07", "IC/MV070.pak" },
	{ "mv08", "IC/MV080.pak" },
	{ "mv09", "IC/MV090.pak" }
};

	// 2. 使用方法
	public string GetVideoPath(string name)
	{
		if (string.IsNullOrEmpty(name)) return "";

		// 统一转小写进行匹配，无论输入是 MV00 还是 mv00 都能找到
		string key = name.ToLower();

		if (VideoPathMap.TryGetValue(key, out string fileName))
		{
			return fileName;
		}

		return ""; // 如果没找到匹配项，返回空字符串
	}

	public Wa2EngineMain()
	{
		if (Engine == null)
		{
			Engine = this;
			string[] args = OS.GetCmdlineArgs();
			foreach (string arg in args)
			{
				if (arg == "jp")
				{
					Lang = Language.JP;
					GD.Print("JP");
				}
			}

			// Wa2Def.LoadSliceData("res://assets/fonts/cn/本体80.wa2tex",Wa2Def.FontSliceData);
			// Wa2Def.LoadSliceData("res://assets/fonts/cn/袋影80.wa2tex",Wa2Def.FontShadowSliceData);
		}
	}
	public void SetFBColor(Color color)
	{
		FBColor = color;
		RenderingServer.GlobalShaderParameterSet("fb", FBColor);
	}
	public Color GetFBColor()
	{
		return FBColor;
	}
	// public void JumpScript(string name)
	// {
	// 	GameFlags = new int[0x1d];
	// 	ScriptStack.Clear();
	// 	Script = new Wa2Script(name);
	// 	ScriptStack.Push(Script);
	// }
	public void StopSkip()
	{
		Skipping = false;
		SkipMode = false;
	}
	public void AddChar(CharItem item)
	{
		for (int i = 0; i < CharItems.Count; i++)
		{
			if (CharItems[i].id == item.id || CharItems[i].pos == item.pos)
			{
				CharItems.RemoveAt(i);
				break;
			}
		}
		CharItems.Add(item);

	}
	public void AddSeInfp(SeInfo seInfo)
	{

	}
	public void RemoveChar(int id)
	{
		for (int i = 0; i < CharItems.Count; i++)
		{
			if (CharItems[i].id == id)
			{
				CharItems.RemoveAt(i);
				return;
			}
		}
	}
	public void ShowSelectMessage(int choiceId)
	{
		SelectIdx = CoreScriptNumber.ChoiceSlot(Script.ScriptName, choiceId);
        ShowSelectMessage();
    }
    // Restore uses the validated persisted choice slot, without consuming or
    // interpreting the retained operand prefix as a new choice argument.
	public void ShowSelectMessage()
	{
		AdvMain.SelectMessageContainer.Show();
		for (int i = 0; i < 3; i++)
		{
			SelectMessage btn = AdvMain.SelectMessageContainer.GetChild<SelectMessage>(i);
			if (i < SelectItems.Count)
			{

				btn.TextLabel.AssignTextValue(SelectItems[i].Text,SelectItems[i].TextSource);
                btn.TextLabel.Update(-1);
				if ((ReadSysFlag(SelectIdx) & (1 << i)) > 0)
				{
					btn.ReadLabel.Show();
				}
				else
				{
					btn.ReadLabel.Hide();
				}
				if (SelectItems[i].V2 == EnhancedRouteHistory.Read(this, SelectItems[i].V1))
				{
					btn.Active();
				}
				else
				{

					btn.DeActive();
				}
				// btn.TextLabel.Update();
				btn.Show();
			}
			else
			{
				btn.Hide();
			}
		}
	}
	public void SetBgmFlag(int id)
	{
		WirtSysFlag(100 + id, 1);
	}
	public int GetBgmFlag(int id)
	{
		return ReadSysFlag(100 + id);
	}
	public void UpdateChar(float time)
	{
		List<int> posList = new();
		foreach (CharItem value in CharItems)
		{
			Wa2Image image = Chars[value.pos];
			image.Show();
			if (time > 0)
			{
				AnimatorMgr.AddCharFeadAnimation(image, Wa2Resource.GetChrImage(value.id, value.no), time);

			}
			else
			{
				image.SetCurTexture(Wa2Resource.GetChrImage(value.id, value.no));
			}
			posList.Add(value.pos);

		}
		for (int i = 0; i < Chars.Length; i++)
		{
			if (posList.Contains(i))
			{
				continue;
			}
			Wa2Image image = Chars[i];
			if (time > 0)
			{
				AnimatorMgr.AddCharFeadAnimation(image, null, time);
			}
			else
			{
				image.SetCurTexture(null);
				image.SetNextTexture(null);
				image.Hide();
			}

		}
	}
	public byte GetCgFlag(int idx)
	{
		SysSav.Seek((ulong)idx + 0x80000);
		return SysSav.Get8();
	}
	public void SetCgFlag(int idx, byte value)
	{
		SysSav.Seek((ulong)idx + 0x80000);
		SysSav.Store8(value);
	}
	public int ReadSysFlag(int idx)
	{

		SysSav.Seek((ulong)idx * 4 + 0x268480);
		return (int)SysSav.Get32();
	}
	public void WirtSysFlag(int idx, int value)
	{
        EnhancedRoutePreparationWorker.ObserveSystemWrite(idx, value);
		SysSav.Seek((ulong)idx * 4 + 0x268480);
		SysSav.Store32((uint)value);
        EnhancedRouteHistory.ObserveWrite(this, idx, value);
	}
	public void SetReadMessage(int idx)
	{
		if (idx >= 4096)
		{
			return;
		}
		int byteIndex = idx / 8;
		if (byteIndex > 512)
		{
			return;
		}
		SysSav.Seek((ulong)(ScriptIdx * 512 + byteIndex));
		byte r = SysSav.Get8();
		int bitOffset = idx % 8;
		byte mask = (byte)(0xFF >> (7));
		r &= (byte)~(mask << (8 - bitOffset - 1));
		r |= (byte)((1 & mask) << (8 - bitOffset - 1));
		SysSav.Seek((ulong)(ScriptIdx * 512 + byteIndex));
		SysSav.Store8(r);
        TrialTrace.ReadBit(ScriptIdx, idx, byteIndex, r);
	}
	public bool GetReadMessage(int idx)
	{
		if (idx >= 4096)
		{
			return false;
		}
		int byteIndex = idx / 8;
		if (byteIndex > 512)
		{
			return false;
		}
		int bitOffset = idx % 8;
		byte mask = (byte)(0xFF >> 7);
		SysSav.Seek((ulong)(ScriptIdx * 512 + byteIndex));
		byte value = (byte)((SysSav.Get8() >> (8 - bitOffset - 1)) & mask);
		return value == 1;
	}
	public override void _ExitTree()
	{
		if (GodotObject.IsInstanceValid(VideoPlayer))
		{
			VideoPlayer.VideoLoaded -= OnVideoLoadStateChanged;
			VideoPlayer.VideoEnded -= OnVideoEnded;
		}
		ClearStorySnow();
		SysSav?.Close();
	}
	public override void _Notification(int what)
	{
		if (what == 1007)
		{
			Back();
		}
	}
	public void Back()
	{
		if (UiMgr.UiQueue.Count == 0) return;
		if (UiMgr.UiQueue.Peek() != null)
		{
			var ui = UiMgr.UiQueue.Peek();
			if (ui is NativeVoiceDramaPlayer drama) { drama.HandleNativeCancel(); return; }
			if (ui is TitleMenu specialTitle && specialTitle.SpecialPages != null &&
				specialTitle.SpecialPages.HandleVoiceSelectorCancel()) return;
			if (ui is VoiceMessageMenu messages && messages.OwnsNativeAdapter)
			{ messages.HandleNativeCancel(); return; }
			if (ui is BasePage)
			{
				// Gallery transitions own their source input gate independently of
				// BasePage's inherited AnimationPlayer. Gate before the cancel cue.
				if (ui is CGModeMenu gallery && !gallery.CanClose) return;
				if (ui is BgmModeMenu music && !music.CanClose) return;
				if (ui is SceneReplayMenu replay && !replay.CanClose) return;
				if (!(ui as BasePage).AnimationPlayer.IsPlaying())
				{
					SoundMgr.PlaySysSe(ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav"));
					(ui as BasePage).Close();
				}

			}
			else if (ui == UiMgr.AdvMain && State == GameState.GAME && !HasSceneAnimation && !VideoPlayer.IsPlaying && AdvMain.State == Wa2AdvMain.AdvState.WAIT_CLICK)
			{
				// Native Escape confirmation wording; original binding/default parity
				// remains separate from the measured system-menu title action.
				UiMgr.OpenConfirm("タイトルに戻りますか？", "", true, () =>
				{
					UiMgr.UIConfirm.Close();
					UiMgr.OpenTitleMenu();
				});
				SoundMgr.PlaySysSe(ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav"));
			}
		}
	}

	public override void _Ready()
	{
		// GD.Print(FrameTime);

		GetTree().SetQuitOnGoBack(false);
		GameSav = new(this);
		if (OS.GetName() == "Android")
		{

			for (int i = 0; i < 100; i++)
			{
				if (System.IO.Directory.Exists(string.Format("/storage/emulated/{0}/Wa2Res/", i)))
				{
					Wa2Resource.ResPath = string.Format("/storage/emulated/{0}/Wa2Res/", i);
					DirAccess dir = DirAccess.Open(Wa2Resource.ResPath);
					dir.MakeDir("sav");
					SavPath = Wa2Resource.ResPath + "sav/";
					break;
				}
			}
			// if (Wa2Resource.ResPath == "")
			// {
			// Wa2Resource.ResPath = OS.GetSystemDir(OS.SystemDir.Documents)+"Wa2Res/";
			// }
			OS.RequestPermissions();
			// while (!OS.GetGrantedPermissions().Contains("android.permission.MANAGE_EXTERNAL_STORAGE") && (!OS.GetGrantedPermissions().Contains("android.permission.READ_EXTERNAL_STORAGE"))) ;
			// await ToSignal(GetTree(), SceneTree.SignalName.OnRequestPermissionsResult);
			// }
		}
		else
		{
			// WA2 research adaptation: explicit read-only data and private save paths.
            Lang = Language.JP;
            Wa2Resource.ResPath = OS.GetEnvironment("WA2_TRIAL_DATA").TrimEnd('/') + "/";
            SavPath = OS.GetEnvironment("WA2_TRIAL_SAVE").TrimEnd('/') + "/";
            if (!System.IO.Directory.Exists(Wa2Resource.ResPath))
                throw new System.IO.DirectoryNotFoundException("WA2_TRIAL_DATA must name an installed component");
            System.IO.Directory.CreateDirectory(SavPath);
		}

	}
	public void InitGame()
	{

        EnhancedFlowTrace.Mark("engine.init.begin");
        EnhancedFlowTrace.Mark("engine.init.preferences.begin");
		Prefs = new Wa2Prefs();
		Prefs.Init(this);
        EnhancedFlowTrace.Mark("engine.init.preferences.end");
        EnhancedFlowTrace.Mark("engine.init.system_save.begin");
		if (!FileAccess.FileExists(SavPath + "sys.sav"))
		{
			SysSav = FileAccess.Open(SavPath + "sys.sav", FileAccess.ModeFlags.Write);
			SysSav.StoreBuffer(new byte[0x26A000]);
			SysSav.Close();
		}
		SysSav = FileAccess.Open(SavPath + "sys.sav", FileAccess.ModeFlags.ReadWrite);
        EnhancedFlowTrace.Mark("engine.init.system_save.end");
        EnhancedFlowTrace.Mark("engine.init.sound.begin");
		SoundMgr.Init(this);
        EnhancedFlowTrace.Mark("engine.init.sound.end");
		// if (SysSav.GetLength() < 0x26A000)
		// {
		// 	SysSav.Seek(SysSav.GetLength() - 1);
		// 	SysSav.StoreBuffer(new byte[0x26A000 - SysSav.GetLength()]);
		// }


        EnhancedFlowTrace.Mark("engine.init.font_map.begin");
		Func = new Wa2Func(this);
		// Script = new Wa2Script(Func);
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
		Wa2Encoding = new();
		Wa2Def.LoadFontMap();
		if (Lang == Language.JP) JapaneseGlyphMap.Apply(Wa2Def.FontMap);
        EnhancedFlowTrace.Mark("engine.init.font_map.end");
        EnhancedFlowTrace.Mark("engine.init.archive_index.begin");
		if (!System.IO.Directory.Exists(ProjectSettings.GlobalizePath(Wa2Resource.ResPath)))
		{
			OpenErrorMessage("资源文件夹不存在,\n路径" + Wa2Resource.ResPath);
		}
		else
		{
            if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special")
            {
                foreach (string archive in new[] { "BGM.PAK", "bak.pak", "script.pak", "grp.pak", "char.pak", "VOICE.PAK", "SE.PAK", "fnt.pak", "patch.pak" })
                    Wa2Resource.LoadPak(archive);
            }
            else
            {
			Wa2Resource.LoadPak("BGM.PAK");
			Wa2Resource.LoadPak("IC/BGM.PAK");
			Wa2Resource.LoadPak("IC/bak.pak");
			Wa2Resource.LoadPak("IC/grp.pak");
			Wa2Resource.LoadPak("IC/char.pak");
			Wa2Resource.LoadPak("IC/VOICE.PAK");
			Wa2Resource.LoadPak("IC/SE.PAK");
			Wa2Resource.LoadPak("bak.pak");
			if (Lang == Language.JP)
			{
				Wa2Resource.LoadPak("script.pak");
			}
			else
			{
				Wa2Resource.LoadPak("ck-gal.pak");
			}

			Wa2Resource.LoadPak("grp.pak");
			Wa2Resource.LoadPak("char.pak");
			Wa2Resource.LoadPak("VOICE.PAK");
			Wa2Resource.LoadPak("SE.PAK");
            }
		}
        EnhancedFlowTrace.Mark("engine.init.archive_index.end");
		// VideoPlayer.Finished += OnVideoFinished;
        EnhancedFlowTrace.Mark("engine.init.adv.begin");
		AdvMain.Init(this);
        EnhancedFlowTrace.Mark("engine.init.adv.end");
        EnhancedFlowTrace.Mark("engine.init.character_nodes.begin");
		Chars = new Wa2Image[Wa2Def.CharPos.Length];
		for (int i = 0; i < Wa2Def.CharPos.Length; i++)
		{
			// Chars[i]=new Wa2Image();
			Chars[i] = CharGroup.GetChild(Wa2Def.CharOrder[i]) as Wa2Image;
			Chars[i].Size = new Vector2(1280, 720);
			Chars[i].SetCurOffset(new Vector2(-Wa2Def.CharPos[i], 0));
			Chars[i].SetNextOffset(new Vector2(-Wa2Def.CharPos[i], 0));
			// Chars[i].ZIndex = -Wa2Def.CharPos[i] + 720;
			Chars[i].SetCenter(true);
			Chars[i].Hide();
			// GD.Print(Chars[i].GetCurOffset());
			// GD.Print(Chars[i].GetNextOffset());
			// CharGroup.AddChild(Chars[i]);
		}
		VideoPlayer.VideoLoaded += OnVideoLoadStateChanged;
		VideoPlayer.VideoEnded += OnVideoEnded;
        EnhancedFlowTrace.Mark("engine.init.character_nodes.end");
        EnhancedFlowTrace.Mark("engine.init.composition.begin");
		sceneColorComposition = new SceneColorComposition(this);
        if(SceneImagePresentation.Enabled)
            sceneImagePresentation=new SceneImagePresentation(Viewport,sceneColorComposition.Body,sceneColorComposition.Presenter,BgTexture);
        EnhancedFlowTrace.Mark("engine.init.composition.end");
		State = GameState.LOGO;
        if (EnhancedRouteCoordinator.IsPreparation)
        {
            var job = EnhancedRouteCoordinator.ReadJob(EnhancedRouteCoordinator.PrepareDirectory);
            EnhancedRoutePreparationWorker.Begin(this, EnhancedRouteCoordinator.PrepareDirectory, job.Request);
        }
        EnhancedFlowTrace.Mark("engine.init.end");
		// GD.Print(Time.GetTicksMsec());
		// GetTree().ChangeSceneToFile("res://scene/as/title_menu.tscn");
	}
	public void ClickAdv(bool click = false)
	{
        if (EnhancedLookup.GameplayBlocked) return;
		if (CoreFault != null) return;
		if (click && State == GameState.GAME && UiMgr.UiQueue.Count > 0 && UiMgr.UiQueue.Peek() == UiMgr.AdvMain)
        {
			InputHost.QueueAdvance();
            if (AutoMode) InputHost.Data.Policy.auto_counter = 0;
        }
		// if(WaitTime){
		// 	return;
		// }
		if (WaitTimer.IsActive() || AdvMain.State == Wa2AdvMain.AdvState.PARSE_TEXT)
		{
			if (!ClickedInWait)
			{
				ClickedInWait = true;
			}
			if (CanSkip() || ClickedInWait)
			{
				if (VideoPlayer.IsPlaying)
				{
					if (!HasPlayMovie || !click)
					{
						ClickedInWait = false;
						return;
					}
					HideVideo();
				}
				AdvMain.Update();
				if (CanSkip())
				{
					AnimatorMgr.FinishAll();
					if (!WaitTimer.IsDone())
					{
						WaitTimer.Done();
						switch (WaitTimer.Type)
						{
							case Wa2WaitTimer.WaitType.WAIT_VOICE:
								// GD.Print("等待语音结束");
								SoundMgr.StopVoice(WaitTimer.Value);
								break;
							case Wa2WaitTimer.WaitType.WAIT_SE:
								// GD.Print("等待音效结束");
								SoundMgr.StopSe(WaitTimer.Value);
								break;
							case Wa2WaitTimer.WaitType.WAIT_TIMER:
								StartTime = (int)Time.GetTicksMsec() - WaitTimer.Value;
								break;
						}
					}
				}

				ClickedInWait = false;
			}
			return;
		}
		if (State == GameState.GAME && UiMgr.UiQueue.Peek() == UiMgr.AdvMain && !AdvMain.SelectMessageContainer.Visible && (AdvMain.State == Wa2AdvMain.AdvState.WAIT_CLICK || CanSkip()))
		{
			bool WaitAnime = HasSceneAnimation;
			if (WaitAnime && !CanSkip())
			{
				return;
			}
			if (CanSkip())
			{
				AnimatorMgr.FinishAll();
			}
			if (AdvMain.State == Wa2AdvMain.AdvState.WAIT_CLICK)
			{
				if (!AdvMain.WaitKey)
				{
					AdvMain.State = Wa2AdvMain.AdvState.END;
				}
				else
				{
					AdvMain.State = Wa2AdvMain.AdvState.PARSE_TEXT;
				}
				if (AutoTimer.IsActive() && !AutoTimer.IsDone())
				{
					AutoTimer.DeActive();
				}
			}
			if (!AdvMain.WaitKey && InScheduledUpdate)
			{
				ScriptParse();
			}

		}
	}

	public void Reset(bool stop = true)
	{
		ResetPresentationCadence();
		if (stop) EnhancedEnglishPanel.CloseForSession(this);
        sceneImagePresentation?.Reset();
        if (stop) ScreenFade.Reset(); else ScreenFade.InitializeNeutral();
        if (stop) Motion.Reset();

		CharItems.Clear();
		SelectItems.Clear();
		VoiceInfos.Clear();
		BgmInfo = new();
		BgInfo = new();
		AdvMain.SetNovelMode(false);
		EffectMode = "";
        if (stop) TrialColor.Reset(); // Original SCall/SLoad preserve measured color state.
		DemoMode = false;
        SkipState.SetDemo(0, 0);
		AdvMain.SetDemoMode(false);
		StartTime = (int)Time.GetTicksMsec();
		SetFBColor(new Color(0.5f, 0.5f, 0.5f, 1));
		ClickedInWait = false;
		SkipDisable = false;
		WaitTimer.DeActive();
		AdvMain.Clear();
		UpdateChar(0);
		EroMode = false;
		// CgMode = false;
		// ReplayMode = 0;
		SubViewport.Position = new Vector2(0, 0);
		AnimatorMgr.FinishAll(true);
		BgTexture.Reset();
		MaskTexture.Reset();
		AdvMain.WaitKey = false;
		AdvMain.State = Wa2AdvMain.AdvState.END;
		AdvMain.TextLabel.Modulate = new Color(1, 1, 1, 1);
		AdvMain.Mask.Modulate = new Color(1, 1, 1, 1);
		ScriptDelta = 0.0f;
		FrameDelta = 0.0f;
		foreach (int key in BmpDict.Keys)
		{
			BmpDict[key].QueueFree();
			BmpDict.Remove(key);
		}
		if (stop)
		{
			StopAutoMode();
			StopSkip();
		}
		SoundMgr.StopAll();
		AdvMain.SelectMessageContainer.Hide();
		ResetWeather();
	}
    private void OnVideoEnded()
    {
        if (_movieStage == MovieStage.Playing) OnVideoFinished();
    }

	public void OnVideoFinished()
	{
		HideVideo();
		if (GameState.LOGO == State)
		{
			State = GameState.OP;
		}
		else if (GameState.OP == State)
		{
			UiMgr.OpenTitleMenu();
		}
	}
	public void HideVideo()
	{
        TrialTrace.MovieClose(this);
        // The original cleanup writes this flag only for an initialized movie.
        // Missing, failed and cancelled asynchronous loads must not unlock it.
        if (_movieStage == MovieStage.Playing && _movieReadFlag >= 200) WirtSysFlag(_movieReadFlag, 1);
        _movieStage = MovieStage.Idle;
        _movieReadFlag = -1;
		_movieLoadingName = "";
		VideoPlayer.Close();
		VideoPlayer.Hide();
		WaitTimer.DeActive();
	}
	public void AddBackLog(BacklogEntry e)
	{
		// GD.Print(Backlogs.Count);
		if (Backlogs.Count > 50)
		{
			Backlogs.RemoveAt(0);
		}
		Backlogs.Add(e);
	}
	public void StartScript(string name, int pos = 0)
	{
		// Validate the complete new root before resetting live state.
		int[] globals = CoreGlobals.LoadInitial(OS.GetEnvironment("WA2_TRIAL_COMPONENT"), Wa2Encoding);
		Wa2Script script = new(name, pos);
        EnhancedRouteHistory.Clear(this);
		EnhancedBacklogWindow.CloseForSession(this);
		EnhancedEnglishPanel.CloseForSession(this);
		SoundMgr.StopBgm();
		Reset(true);
		Calender = new();
		GameFlags = globals;
		Backlogs.Clear();
		ScriptStack.Clear();
		Script = script;
		ScriptStack.Push(Script);
		SetScriptIdx(Script.ScriptName);
		// HasReadMessage = GetReadMessage(CurMessageIdx);
	}
	public void ScriptParse()
	{
		if (CoreFault != null || EnhancedLookup.GameplayBlocked || (InScheduledUpdate && ParsedScheduledUpdate)) return;
		if (Script != null)
		{
			ParsedScheduledUpdate = true;
			InputHost.BeginTick();
			try { TrialCalls.Pump(this); }
			catch (Exception error)
			{
				// Godot catches callback exceptions. Keep the first fault terminal
				// so later frames cannot continue from an already advanced cursor.
				CoreFault = error;
				throw;
			}
			finally { InputHost.EndTick(); }
		}
	}

	// The pinned Windows callers use rate 60. Rendering is retained by Godot;
	// the measured early-return path controls update catchup, not a forced draw.
	// nowMilliseconds is injectable logical input for deterministic verification.
	public int AdvanceScheduledGame(int nowMilliseconds, int maximumUpdates = 8)
	{
		if (maximumUpdates is < 1 or > 8) throw new ArgumentOutOfRangeException(nameof(maximumUpdates));
		if (CoreFault != null || State != GameState.GAME) return 0;
		CoreLogicalNow = nowMilliseconds;
		int updates = 0;
		const int rate = 60;
		// A fresh measured 60 Hz count is at most six (100 ms clamp). This
		// bound also keeps externally restored unusual counts responsive.
		while (updates < maximumUpdates && CoreScheduler.ShouldUpdate(Scheduler, nowMilliseconds,
			() => SkipState.Query(this, false)))
		{
			InScheduledUpdate = true;
			ParsedScheduledUpdate = false;
			try
			{
				// Both original entered gameplay callers pump the VM before
				// scene updates: a new B/BC reaches image tick 1 in this call.
				// Physical display cadence and other dispatcher modes remain
				// separate observations (native_image_publication.py).
				CheckScript(FrameTime);
				UpdateTimer(FrameTime);
				UpdateFrame(FrameTime);
                // Normal music shares one gameplay common-update visit; it
                // never also advances from AudioStreamPlayer render delta.
                SoundMgr.StepMusic();
			}
			catch (Exception error)
			{
				CoreFault ??= error;
				throw;
			}
			finally { InScheduledUpdate = false; }
			updates++;
			// The original update returns its engine state. State 3 is the
			// scenario state; it is not a script command's result operand.
			LastSchedulerDecision = CoreScheduler.ConsumeAfterUpdate(Scheduler,
				nowMilliseconds, rate, State == GameState.GAME ? 3 : 0);
			if (!LastSchedulerDecision.Value.EarlyReturn || State != GameState.GAME) break;
		}
		return updates;
	}
	// Enhanced presents at the display cadence while the original VM keeps its
	// 60 Hz contract. Canonical deadlines prevent sample+16 rounding from slowing
	// gameplay at 90/144 Hz. Matching mode retains the original raw-clock caller.
	public int AdvancePresentedGame(int nowMilliseconds)
	{
		if (!EnhancedRuntime.Enabled || State != GameState.GAME)
		{
			if (presentationCadenceActive) ResetPresentationCadence();
			return AdvanceScheduledGame(nowMilliseconds);
		}
		if (!presentationCadenceActive)
		{
			presentationCadence.Reset(nowMilliseconds);
			presentationCadenceActive = true;
		}
		presentationUpdate ??= AdvancePresentationTick;
		return presentationCadence.Advance(nowMilliseconds, presentationUpdate).Updates;
	}
	private int AdvancePresentationTick(long timestamp, int budget)
	{
		int updates = AdvanceScheduledGame(checked((int)timestamp), budget);
		if (State != GameState.GAME || !EnhancedRuntime.Enabled) ResetPresentationCadence();
		return updates;
	}
	// Called every frame. 'delta' is the elapsed time since the previous frame.
	public void InputKeyHandling()
	{
        if (EnhancedLookup.GameplayBlocked)
        { IsPressed = false; PressedTime = 0; StopSkip(); return; }
		if (UiMgr.UiQueue.Peek() != UiMgr.AdvMain && UiMgr.UiQueue.Peek() != UiMgr.UICalender)
		{
			StopSkip();
			return;
		}
		// GD.Print("pressed:",AdvMain.IsPressed);
		if (IsPressed)
		{
			PressedTime += GetProcessDeltaTime();
		}
		bool longPressSkip = Prefs.GetConfig("checkskip") == 1 && PressedTime >= 0.6f;
		if (Input.IsActionPressed("Skip") || longPressSkip)
		{
			Skipping = true;
		}
		else
		{
			Skipping = false;
		}
	}
	public override void _Process(double delta)
	{
		if (EnhancedRouteCoordinator.GameplayBlocked) return;
		if (CoreFault != null) return;
		if (State != GameState.GAME && presentationCadenceActive) ResetPresentationCadence();
		UpdateSakuraWeatherAnimation(delta);
		if (EnhancedRoutePreparationWorker.Active && EnhancedRoutePreparationWorker.Process(this, delta)) return;
		if (State == GameState.NONE)
		{
			if (OS.GetName() == "Android")
			{
				if (OS.GetGrantedPermissions().Contains("android.permission.MANAGE_EXTERNAL_STORAGE") || (OS.GetGrantedPermissions().Contains("android.permission.READ_EXTERNAL_STORAGE") && OS.GetGrantedPermissions().Contains("android.permission.WRITE_EXTERNAL_STORAGE")))
				{
					InitGame();
				}
			}
			else
			{
				InitGame();
			}

		}
		else if (State == GameState.LOGO)
		{
			if (!WaitTimer.IsActive())
			{
				PlayMovie("mv00");
			}
		}
		else if (State == GameState.OP)
		{
			if (!WaitTimer.IsActive())
			{
				if (ReadSysFlag(220) == 1)
				{
					PlayMovie("mv20");
				}
				else if (ReadSysFlag(210) == 1)
				{
					PlayMovie("mv10");
				}
				else if (ReadSysFlag(202) == 1)
				{
					PlayMovie("mv02");
				}
				else
				{
					UiMgr.OpenTitleMenu();
				}

			}
		}
		else if (State == GameState.TITLE)
		{
			// Disabled Base-only source candidate uses its own finite non-wrap
			// Title sample/deadline gate, never GAME UpdateFrame or replay60Hz.
			UiMgr.TitleMenu.AdvanceBaseTitleCpuSnowCandidate(Time.GetTicksMsec());
		}
		else if (State == GameState.GAME)
		{

			InputKeyHandling();
			AdvancePresentedGame(ReadCoreLogicalClock());
		}
	}
	public void CheckScript(double delta)
	{
		if (CoreFault != null || EnhancedLookup.GameplayBlocked) return;
		// A suspended command retains its owner and polls once at this logical
		// script tick. Presentation gates decide readiness inside its host; they
		// must not prevent the command from observing that readiness at all.
		if (Script?.Command != null && UiMgr.UiQueue.Count > 0 && UiMgr.UiQueue.Peek() == UiMgr.AdvMain)
		{
			ScriptParse();
			return;
		}
		if (AdvMain.State != Wa2AdvMain.AdvState.PARSE_TEXT && !AutoTimer.IsActive() && !WaitTimer.IsActive() && !CanSkip() && !AdvMain.SelectMessageContainer.Visible && (AdvMain.State == Wa2AdvMain.AdvState.END || AdvMain.State == Wa2AdvMain.AdvState.FADE_OUT || (DemoMode && AdvMain.State == Wa2AdvMain.AdvState.WAIT_CLICK)) && UiMgr.UiQueue.Peek() == UiMgr.AdvMain)
		{

			bool flag = !HasSceneAnimation;
			if (flag)
			{
				ScriptParse();
			}
		}
	}
	public bool CanSkip()
	{
        if (EnhancedLookup.GameplayBlocked) return false;
		if (TrialSkip.Enabled) return SkipState.Query(this, true);
		return (SkipMode || Skipping) && (HasReadMessage || (int)Prefs.GetConfig("msg_cut_optin") == 1) && !SkipDisable;
	}
	public void AutoModeStart()
	{

        if (!DemoMode)
        {
            // The original toolbar resets the shared automatic poll counter.
            // Dialogue updates advance it concurrently with text and voice.
            AutoTimer.DeActive();
            InputHost.Data.Policy.auto_counter = 0;
            InputHost.Data.Policy.auto_enabled = AutoMode ? 1 : 0;
            return;
        }
		float autoTime = DemoMode ? 137 * FrameTime : Prefs.GetConfig("auto_max") * FrameTime;
		if (SoundMgr.GetVoiceRemainingTime(0) > 0)
		{
			AutoTimer.Start(SoundMgr.GetVoiceRemainingTime(0) + autoTime);
		}
		else
		{
			AutoTimer.Start(autoTime);
		}
	}
	public void UpdateFrame(double delta)
	{
		FrameDelta += delta;
		if (CanSkip())
		{
			ClickAdv();
		}
		if (FrameDelta >= FrameTime)
		{
			FrameDelta -= FrameTime;
		}
		else
		{
			return;
		}
        foreach(var audio in SoundMgr.SeAudios)audio.StepRestoredLoop(Prefs);
        Motion.Step(this);
        if(sceneImagePresentation?.Step()==true && WeatherInfo!=null)SetWeatherIndex(WeatherInfo.Index);
        StepScreenFade();
        if(storySnow!=null)storySnow.Step(checked(++storySnowVisit));
        TrialTextClock.Before(this, delta);
		AdvMain.Update(true);
        TrialTextClock.After(this);
		if (DemoMode && AdvMain.State == Wa2AdvMain.AdvState.WAIT_CLICK && !AutoTimer.IsActive())
		{
			if (AutoMode || DemoMode)
			{
				AutoModeStart();
			}
		}
	}
	public void UpdateTimer(double delta)
	{
		// GD.Print(EndTime - StartTime);

		if (WaitTimer.IsActive())
		{
			if (!WaitTimer.IsDone())
			{
				WaitTimer.Update((float)delta);
			}
			if (WaitTimer.IsDone())
			{
				WaitTimer.DeActive();
				ScriptParse();
			}
		}

		if (AutoTimer.IsActive() && !EnhancedLookup.GameplayBlocked && UiMgr.UiQueue.Peek() == UiMgr.AdvMain && AdvMain.Visible)
		{
			if (!AutoTimer.IsDone() && (AutoMode || DemoMode))
			{
				AutoTimer.Update((float)delta);
			}
			else
			{
				AutoTimer.DeActive();
				if (AutoMode || DemoMode)
				{
					ClickAdv();
				}
			}
		}
		// UpdateAnimators((float)delta);
	}
	public override void _Input(InputEvent @event)
	{
        if (EnhancedLookup.GameplayBlocked) return;
        if (HandleDialogueCancel(@event)) return;
		if (@event is InputEventKey keyEvent)
		{
            if (HandleDialogueKey(keyEvent)) return;
			if (keyEvent.Keycode == Key.Escape && keyEvent.Pressed && !keyEvent.IsEcho())
			{
				Back();
			}
		}
	}

    private bool HandleDialogueCancel(InputEvent input)
    {
        bool cancel = input is InputEventMouseButton mouse && mouse.Pressed &&
            mouse.ButtonIndex == MouseButton.Right ||
            input is InputEventKey key && key.Pressed && !key.Echo &&
            (key.Keycode == Key.Escape || key.Keycode == Key.Backspace);
        if (!cancel || ((InputEventFromWindow)input).WindowId != GetWindow().GetWindowId() ||
            State != GameState.GAME || Script == null || UiMgr.UiQueue.Count == 0 ||
            UiMgr.UiQueue.Peek() != AdvMain || AdvMain.SelectMessageContainer.Visible ||
            VideoPlayer.IsPlaying || ScreenFade.Active || WaitTimer.IsActive() || HasSceneAnimation)
            return false;
        int action = Prefs.ConfigFile.HasSectionKey("DEFAULT", "R_click") ? Prefs.GetConfig("R_click") : 0;
        if (action < 0 || action > 2) return false;
        var button = action switch {
            0 => AdvMain.OffButton,
            1 => AdvMain.OptionButton,
            _ => AdvMain.SaveButton
        };
        // A configured shortcut must not expose a command hidden or disabled
        // by the current replay/demo context. HIDE restoration uses local
        // visibility because the owning dialogue itself is intentionally hidden.
        if (button == null || button.Disabled || !button.Visible) return false;
        // Reuse only the existing settled actions. Other reveal, choice,
        // movie and wait states retain their previous routing and permissions.
        if (AdvMain.State == Wa2AdvMain.AdvState.HIDE && action == 0)
        {
            GetViewport().SetInputAsHandled();
            AdvMain.Show();
            AdvMain.State = Wa2AdvMain.AdvState.WAIT_CLICK;
            return true;
        }
        if (AdvMain.State != Wa2AdvMain.AdvState.WAIT_CLICK ||
            !AdvMain.IsVisibleInTree() || AdvMain.Modulate.A <= 0 || !button.IsVisibleInTree()) return false;
        GetViewport().SetInputAsHandled();
        switch (action)
        {
            case 0: AdvMain.OnOffButtonDown();break;
            case 1: AdvMain.OnOptionButtonDown();break;
            case 2: AdvMain.OnSaveButtonDown();break;
        }
        return true;
    }

    private bool HandleDialogueKey(InputEventKey key)
    {
        if (!key.Pressed || State != GameState.GAME || UiMgr.UiQueue.Count == 0) return false;
        var owner = UiMgr.UiQueue.Peek();
        var focus = GetViewport().GuiGetFocusOwner();
        // Pages overlay the visible dialogue. A previously clicked toolbar
        // control must not receive keyboard activation behind the owning page.
        // This does not choose an unmeasured default menu selection.
        if (focus != null && focus != owner && !owner.IsAncestorOf(focus)) focus.ReleaseFocus();
        if (owner != AdvMain || AdvMain.SelectMessageContainer.Visible) return false;
        bool enter = key.Keycode is Key.Enter or Key.KpEnter;
        bool space = key.Keycode == Key.Space;
        if (!enter && !space) return false;
        // Original Return is edge-triggered and Alt+Return is not an advance.
        // Consume repeats too, so Godot's retained button focus cannot activate.
        GetViewport().SetInputAsHandled();
        if (key.Echo || key.AltPressed || key.MetaPressed) return true;
        if (AdvMain.State == Wa2AdvMain.AdvState.HIDE && !VideoPlayer.IsPlaying)
        {
            AdvMain.Show();
            AdvMain.State = Wa2AdvMain.AdvState.WAIT_CLICK;
            return true;
        }
        if (space) { AdvMain.OnOffButtonDown(); return true; }
        if (SkipMode && AdvMain.Visible) StopSkip();
        else ClickAdv(true);
        return true;
    }

	public override void _GuiInput(InputEvent @event)
	{
		switch (State)
		{
			case GameState.TITLE:
				break;
			case GameState.LOGO:
			case GameState.OP:
				if (@event is InputEventMouseButton && (@event as InputEventMouseButton).ButtonIndex == MouseButton.Left && @event.IsPressed())
				{
					if (VideoPlayer.IsPlaying && VideoPlayer.CurrentFrame > 0)
					{
						HideVideo();
						// WaitTimer.DeActive();
						if (GameState.LOGO == State)
						{
							State = GameState.OP;
						}
						else if (GameState.OP == State)
						{
							UiMgr.OpenTitleMenu();
						}
					}
				}
				break;
			case GameState.GAME:
				if (@event is InputEventScreenTouch && @event.IsPressed())
				{
					IsPressed = true;
				}
				else
				{
					IsPressed = false;
				}
				if (!IsPressed)
				{
					PressedTime = 0.0;
				}
				if (@event is InputEventMouseButton && (@event as InputEventMouseButton).ButtonIndex == MouseButton.Left && @event.IsPressed())
				{
					bool flag = true;
					IsClick = true;
					if (SkipMode && AdvMain.Visible)
					{
						StopSkip();
						flag = false;
					}
					if (!AdvMain.Visible && !VideoPlayer.IsPlaying && UiMgr.UiQueue.Peek() == UiMgr.AdvMain && AdvMain.State == Wa2AdvMain.AdvState.HIDE)
					{
						AdvMain.Show();
						AdvMain.State = Wa2AdvMain.AdvState.WAIT_CLICK;
						flag = false;
					}
					if (flag)
					{
						ClickAdv(true);
					}
				}
				else
				{
					IsClick = false;
				}
				break;
		}
	}
	public void StopAutoMode()
	{

		AutoMode = false;
		AutoTimer.DeActive();
        InputHost.Data.Policy.auto_counter = 0;
        InputHost.Data.Policy.auto_enabled = 0;

	}
	public void PlayMovie(string name, int readFlag = -1)
	{
        if (_movieStage == MovieStage.Loading && _movieLoadingName == name && _movieReadFlag == readFlag) return;
        if (IsMoviePending || VideoPlayer.IsOpen()) HideVideo();
        _movieReadFlag = readFlag;
        string videoPath = Wa2Resource.ResPath + GetVideoPath(name);
        if (!FileAccess.FileExists(videoPath)) { OnVideoFinished(); return; }

        _movieStage = MovieStage.Loading;
        _movieLoadingName = name;
        VideoPlayer.SetVideoPath(videoPath);
	}

    private void OnVideoLoadStateChanged()
    {
        if (!IsMoviePending) return;
        // VideoPlayback also signals VideoLoaded after a decoder error during
        // playback. It clears IsOpen and filters obsolete replies by request.
        // Treat the failure as completion without setting a watched flag.
        if (!VideoPlayer.IsOpen())
        {
            _movieStage = MovieStage.Idle;
            OnVideoFinished();
            return;
        }
        if (_movieStage != MovieStage.Loading) return;

        _movieStage = MovieStage.Playing;
        _movieLoadingName = "";
        WaitTimer.Start((float)VideoPlayer.GetVideoLength());
        VideoPlayer.Play();
        if (_movieStage == MovieStage.Playing) VideoPlayer.Show();
    }
	// public void Load
	public void RenderImage(int id, int efc, bool updateChar, int type, int frame, int offset, int x, int y, float scaleX, float ScaleY)
	{
        // Finite original/native cohort: character-integration-native-review-
        // base-01. Existing unsupported nonbusy domains retain legacy rendering.
        bool noCurrentCharacters=Chars.All(c=>c.GetCurTexture()==null&&c.GetNextTexture()==null);
        bool measuredCharacterDomain=sceneImagePresentation!=null && OS.GetEnvironment("WA2_TRIAL_COMPONENT")=="base" &&
            efc==1&&frame==30&&updateChar&&id==10010&&type==0&&TimeMode==1&&offset==0&&x==0&&y==0&&scaleX==1&&ScaleY==1&&
            CharItems.Count==1&&CharItems[0].id==2&&CharItems[0].pos==1&&
            CharItems[0].no is 1115 or 1118 or 1113 or 1108 or 1106 &&
            Chars.All(c=>c.GetNextTexture()==null)&&Chars.Count(c=>c.GetCurTexture()!=null)<=1&&
            (noCurrentCharacters||sceneImagePresentation.OwnsMeasuredCharacter(CharGroup,Chars[1]))&&
            !Motion.AnyScriptMotion&&!AnimatorMgr.WaitAnimation()&&
            (WeatherInfo==null||(((byte)WeatherInfo.Flag==0||(byte)WeatherInfo.Flag==4)&&WeatherInfo.Index==0))&&!Rain.Visible&&
            (BgTexture.GetCurTexture()==null||BgTexture.GetCurTexture().GetSize()==new Vector2(1280,720));
        if(sceneImagePresentation?.Busy==true&&(!measuredCharacterDomain||!sceneImagePresentation.CanReplaceCharacters))
            throw new InvalidOperationException("Image interruption requires separate original evidence");
        // Both pinned Japanese APIs treat exactly -1 as the one-tick effect1
        // sentinel, independently of the supplied duration. Other negative
        // effects reached an unmodeled warning boundary and are not normalized.
        // Evidence: image-normalization-review-measured-01.json and live phase05.
        if(efc==-1){efc=1;frame=1;}
		// BgType = type;
		BgInfo.Type = type;
		AnimatorMgr.FinishAll(true);
		Texture2D NextTexture;
		Wa2Image targetTexture;
		if (updateChar)
		{
			targetTexture = BgTexture;
			// UpdateWeatherIndex();
		}
		else
		{
			targetTexture = MaskTexture;
		}
		if (id >= 0)
		{
			if (type == 1)
			{
				BgInfo.Path = string.Format("v{0:D6}.tga", id);
				SetCgFlag(id, 1);
			}
			else if (type == 2)
			{
				BgInfo.Path = string.Format("h{0:D6}.tga", id);
			}
			else
			{
				BgInfo.Path = string.Format("B{0:D4}{1:D1}{2:D1}.tga", id / 10, id % 10, TimeMode);
			}
			TrialColor.SelectBackground(BgInfo.Path, type);
            NextTexture = TrialColor.Enabled ? TrialColor.LoadBackground(BgInfo.Path) : Wa2Resource.GetTgaImage(BgInfo.Path);
		}
		else
		{
			NextTexture = BgTexture.GetCurTexture();

		}
		if (efc >= 128)
		{
			targetTexture.SetMaskTexture(Wa2Resource.GetMaskImage(efc & 0x7f));
		}
		else
		{
			targetTexture.SetMaskTexture(null);
		}
		// Original B/BC pattern argument 4 selects style independently of X.
        int patternStyle = TrialPattern.Enabled && type == 0 && efc >= 128 && offset >= 0 && offset <= 3 ? offset : -1;
        BgInfo.Offset = new Vector2(patternStyle >= 0 ? x : x - offset, y);
		BgInfo.Scale = new Vector2(scaleX, ScaleY);
        bool measuredImage=sceneImagePresentation!=null && SceneImageEffect.Supports(efc) && frame>0 && frame<=36000 &&
            BgInfo.Offset==Vector2.Zero && BgInfo.Scale==Vector2.One && NextTexture.GetSize()==new Vector2(1280,720) &&
            !Motion.AnyScriptMotion && ((CharItems.Count==0&&noCurrentCharacters)||measuredCharacterDomain) &&
            (WeatherInfo==null || (((byte)WeatherInfo.Flag==0 || (byte)WeatherInfo.Flag==4) && WeatherInfo.Index==0)) && !Rain.Visible &&
            (BgTexture.GetCurTexture()==null || BgTexture.GetCurTexture().GetSize()==new Vector2(1280,720));
        if(measuredImage)
        {
            MaskTexture.Hide();MaskTexture.Reset();
            sceneImagePresentation.Begin(NextTexture,efc,frame,updateChar,BgInfo.Offset,BgInfo.Scale,keep=>{
                Motion.CompleteImage(this);
                if(keep){if(WeatherInfo!=null)SetWeatherIndex(WeatherInfo.Index);}else ResetWeather();
            },measuredCharacterDomain?CharGroup:null,measuredCharacterDomain?()=>UpdateChar(0):null);
            Motion.BeginImage(this,BgTexture,BgInfo.Scale,NextTexture.GetSize());
            if(measuredCharacterDomain)CoreScheduler.SignalRunEx(Scheduler);
            return;
        }
		targetTexture.SetNextTexture(NextTexture);
        Motion.BeginImage(this, targetTexture, BgInfo.Scale, NextTexture.GetSize());

		if (!updateChar)
		{
			// MaskTexture.SetCurTexture(CeacheTexture);
			MaskTexture.SetCurOffset(Vector2.Zero);
			MaskTexture.SetCurScale(Vector2.One);
			MaskTexture.SetNextOffset(BgInfo.Offset);
			MaskTexture.SetNextScale(BgInfo.Scale);
			AnimatorMgr.AddMaskFeadAnimation(MaskTexture, BgTexture, BgInfo, TrialMotion.Enabled || patternStyle >= 0 ? frame * (double)FrameTime : frame * FrameTime, patternStyle);
		}
		else
		{
			AnimatorMgr.AddBgFeadAnimation(BgTexture, TrialMotion.Enabled || patternStyle >= 0 ? frame * (double)FrameTime : frame * FrameTime, BgInfo.Offset, BgInfo.Scale, patternStyle);
		}
		if (updateChar)
		{
			UpdateChar(frame * FrameTime);
		}
		else
		{
			ClearChar(frame * FrameTime);
		}
	}
	public bool ClearChar(float time)
	{
		for (int i = 0; i < Chars.Length; i++)
		{
			if (Chars[i].GetCurTexture() == null)
			{
				continue;
			}
			AnimatorMgr.AddCharFeadAnimation(Chars[i], null, time);
		}
		CharItems.Clear();
		return false;
	}
	public void SetScriptIdx(string name)
    {
        int idx = Array.FindIndex(Wa2Def.ScriptList,
            value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) { ScriptIdx = 0; return; }
        if (idx != ScriptIdx)
        {
            if (CurMessageIdx != 0 || ScriptIdx == 29 || ScriptIdx == 30 || ScriptIdx == 31)
                SetReadMessage(CurMessageIdx + 1);
            ScriptIdx = idx;
            CurMessageIdx = 0;
        }
        HasReadMessage = GetReadMessage(CurMessageIdx);
    }

	public void OpenErrorMessage(string message)
	{
		ErrorMessage.Open(message);
	}
	public void InitEffect(int flag, int spdX, int spdY, int a4, int count, int a6, int a7)
	{
		byte type = (byte)flag;
		bool count_80 = (flag & 0x100) != 0;
		int mask = flag & 0xe00;
		switch (type)
		{
			case 0:
				break;
			case 1:
				break;
			case 2:
			case 3:
			case 4:
			case 5:
			case 6:
				break;
			default:
				break;
		}
	}
	public void SetWeather(int flag, int speedX, int speedY, int thrbulence, int count, int flag2, int index)
	{
        StoryMode3Mask0NativeAdapterV1_20261020 prepared=null;
        if(NativePlayerMode.Enabled&&Lang==Language.JP&&
            ProjectSettings.GetSetting("wa2_player/cpu_story_snow",true).AsBool()&&
            StoryMode3Mask0NativeAdapterV1_20261020.Supports(flag,thrbulence,flag2,index))
            prepared=new StoryMode3Mask0NativeAdapterV1_20261020(WeatherRandom,
                GD.Load<Texture2D>("res://assets/grp/weather.wa2tex"),flag,count,speedX,speedY,thrbulence,flag2,index);
        ClearStorySnow();
		var lifecycleAttempt=BeginBaseTitleWeatherLifecycle("SetWeatherAttempt",flag);
		ClearMode4Weather();
		ClearExtraWeatherParticles();
		SakuraWeatherTextures.Clear();
		SakuraWeatherAnimationTime = 0.0;
		SakuraWeatherFrame = -1;
		WeatherParticles.Amount = 1;
		WeatherParticles.Material = null;
		WeatherInfo = new();
		WeatherInfo.Flag = flag & ~0x100;
		WeatherInfo.SpeedX = speedX;
		WeatherInfo.SpeedY = speedY;
		WeatherInfo.Thrbulence = thrbulence;
		WeatherInfo.Count = count;
		WeatherInfo.Flag2 = flag2;
        if(prepared!=null)
        {
            storySnow=prepared;WeatherInfo.Count=Math.Clamp(count,0,400);
            WeatherParticles.Visible=false;WeatherParticles.Emitting=false;
            WeatherParticles.ProcessMaterial=null;WeatherParticles.Texture=null;
            prepared.Attach(WeatherParticles.GetParent());SetWeatherIndex(index);return;
        }
		if ((byte)flag == 4)
		{
			WeatherInfo.Count = Math.Clamp(count, 0, 400);
			WeatherParticles.Visible = false;
			WeatherParticles.Emitting = false;
			WeatherParticles.ProcessMaterial = null;
			WeatherParticles.Texture = null;
			Mode4Weather = new WeatherMode4View {
				Name = "WeatherMode4", TextureFilter = CanvasItem.TextureFilterEnum.Linear,
				// Original mode4 colors particles even when group0 is later
				// colored again by the final scene descriptor.
				Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://shader/bmp_mix.gdshader") },
				Atlas = GD.Load<Texture2D>("res://assets/grp/weather.wa2tex"),
				Model = new WeatherMode4Model(count, 0, speedY, thrbulence, (flag & 0x100) != 0, speedX, WeatherRandom)
			};
			((ShaderMaterial)Mode4Weather.Material).SetShaderParameter("apply_screen_color", true);
			WeatherParticles.GetParent().AddChild(Mode4Weather);
			SetWeatherIndex(index);
			return;
		}
		WeatherParticles.Visible = true;
		WeatherParticles.Emitting = true;
		WeatherParticles.Amount = count;
		ShaderMaterial shaderMaterial = new ShaderMaterial();
		WeatherParticles.ProcessMaterial = shaderMaterial;
		WeatherParticles.Lifetime = 20f;
		if ((flag & 0x100) != 0)
		{
			WeatherParticles.Explosiveness = 0.8f;
		}
		else
		{
			WeatherParticles.Explosiveness = 0.0f;
		}
		switch ((byte)flag)
		{
			case 0:
				Rain.Show();
				Rain.Play();
				break;
			case 1:
				{
					SetupWeatherMode1Layer(WeatherParticles, "res://assets/grp/sakura1_2.wa2tex", 0, Math.Max(1, count / 20), speedX, speedY, flag);
					int remaining = Math.Max(0, count - WeatherParticles.Amount);
					GpuParticles2D layer2 = CreateExtraWeatherParticleLayer();
					SetupWeatherMode1Layer(layer2, "res://assets/grp/sakura2.wa2tex", 1, remaining / 2, speedX, speedY, flag);
					GpuParticles2D layer3 = CreateExtraWeatherParticleLayer();
					SetupWeatherMode1Layer(layer3, "res://assets/grp/sakura3.wa2tex", 2, remaining - remaining / 2, speedX, speedY, flag);
					SetWeatherIndex(index);
					UpdateSakuraWeatherAnimation(0.0);
					break;
				}
			case 3:
				{
					int largeCount = Math.Max(1, count / 32);
					SetupSnowWeatherLayer(WeatherParticles, "res://shader/weather_mode3.gdshader", Math.Max(1, count - largeCount), speedX, speedY, flag & 0xe00, 0, SnowLargeLayerModeExcludeLarge);
					GpuParticles2D largeLayer = CreateExtraWeatherParticleLayer((flag & 0xe00) == 0);
					SetupSnowWeatherLayer(largeLayer, "res://shader/weather_mode3.gdshader", largeCount, speedX, speedY, flag & 0xe00, 0, SnowLargeLayerModeOnlyLarge);
					SetWeatherIndex(index);
					break;
				}
			case 6:
				{
					int largeCount = Math.Max(1, count / 4);
					SetupSnowWeatherLayer(WeatherParticles, "res://shader/weather_mode6.gdshader", Math.Max(1, count - largeCount), speedX, speedY, flag & 0xe00, thrbulence, SnowLargeLayerModeExcludeLarge);
					GpuParticles2D largeLayer = CreateExtraWeatherParticleLayer();
					SetupSnowWeatherLayer(largeLayer, "res://shader/weather_mode6.gdshader", largeCount, speedX, speedY, flag & 0xe00, thrbulence, SnowLargeLayerModeOnlyLarge);
					SetWeatherIndex(index);
					break;
				}
		}

		if(flag==0x603||flag==0x703)CompleteBaseTitleWeatherLifecycle(lifecycleAttempt,1,false);
	}
	public void SetWeatherIndex(int index)
	{
		// Old native slots encoded layer 1 as 1999. Keep those slots readable,
		// while recording the original command value for new saves.
		if (index == 1999) index = 1;
        if(storySnow!=null&&index!=0)
        {TryApplyStorySnowChange(-1000,-1000,-1000,-1000,index,-1000);return;}
		WeatherInfo.Index = index;
		sceneColorComposition?.RouteWeather(WeatherParticles,index);
		sceneColorComposition?.RouteWeather(Mode4Weather,index);
        if(storySnow!=null)
        {sceneColorComposition?.RouteWeather(storySnow.Small,index);sceneColorComposition?.RouteWeather(storySnow.LargeMedium,index);}
		foreach(var layer in ExtraWeatherParticles)sceneColorComposition?.RouteWeather(layer,index);
		if (index == 0)
		{
			WeatherInfo.Index = 0;
			ApplyWeatherParticleZIndex(0);
		}
		else if (index == 1)
		{
			ApplyWeatherParticleZIndex(99);
		}
		else if (index == 2)
		{
			ApplyWeatherParticleZIndex(999);
		}
	}
	private void ApplyWeatherParticleZIndex(int zIndex)
	{
        storySnow?.SetExistingLayerZ(zIndex,CharGroup is CanvasItem chars?chars.ZIndex:1);
		if (Mode4Weather != null) Mode4Weather.ZIndex = zIndex;
		if (WeatherInfo != null && ((byte)WeatherInfo.Flag) == 1 && ExtraWeatherParticles.Count == 2)
		{
			int charZIndex = CharGroup is CanvasItem charCanvasItem ? charCanvasItem.ZIndex : 1;
			int frontZIndex = Math.Max(zIndex, charZIndex + 1);
			int backZIndex = Math.Min(zIndex, charZIndex - 1);
			WeatherParticles.ZIndex = frontZIndex;
			ExtraWeatherParticles[0].ZIndex = frontZIndex;
			ExtraWeatherParticles[1].ZIndex = backZIndex;
			return;
		}
		if (WeatherInfo != null && (((byte)WeatherInfo.Flag) == 3 || ((byte)WeatherInfo.Flag) == 6) && ExtraWeatherParticles.Count == 1)
		{
			int charZIndex = CharGroup is CanvasItem charCanvasItem ? charCanvasItem.ZIndex : 1;
			WeatherParticles.ZIndex = Math.Min(zIndex, charZIndex - 1);
			ExtraWeatherParticles[0].ZIndex = Math.Max(zIndex, charZIndex + 1);
			return;
		}

		WeatherParticles.ZIndex = zIndex;
		foreach (GpuParticles2D particleLayer in ExtraWeatherParticles)
		{
			particleLayer.ZIndex = zIndex;
		}
	}
	private GpuParticles2D CreateExtraWeatherParticleLayer(bool alignMode3Mask0Timing = false)
	{
		GpuParticles2D particleLayer = new()
		{
			Name = "WeatherParticlesExtra",
			Position = WeatherParticles.Position,
			ZIndex = WeatherParticles.ZIndex,
			Lifetime = WeatherParticles.Lifetime,
			Explosiveness = WeatherParticles.Explosiveness,
			Visible = WeatherParticles.Visible,
			Emitting = WeatherParticles.Emitting
		};
		// Mode3/mask0 uses the primary layer's timing configuration.
		if (alignMode3Mask0Timing)
		{
			particleLayer.FixedFps = WeatherParticles.FixedFps;
			particleLayer.Interpolate = WeatherParticles.Interpolate;
			particleLayer.FractDelta = WeatherParticles.FractDelta;
		}
		WeatherParticles.GetParent().AddChild(particleLayer);
		ExtraWeatherParticles.Add(particleLayer);
		return particleLayer;
	}
	private void SetupSnowWeatherLayer(GpuParticles2D particleLayer, string shaderPath, int amount, int speedX, int speedY, int mask, int thrbulence, int largeLayerMode)
	{
		AtlasTexture texture = new()
		{
			Atlas = GD.Load<Texture2D>("res://assets/grp/weather.wa2tex"),
			Region = new Rect2(0, 32, 32, 32)
		};
		ShaderMaterial material = new()
		{
			Shader = GD.Load<Shader>(shaderPath)
		};
		particleLayer.Texture = texture;
		particleLayer.Material = null;
		particleLayer.ProcessMaterial = material;
		particleLayer.Amount = Math.Max(1, amount);
		particleLayer.Lifetime = WeatherParticles.Lifetime;
		particleLayer.Explosiveness = WeatherParticles.Explosiveness;
		particleLayer.Visible = true;
		particleLayer.Emitting = true;
		material.SetShaderParameter("speed_x", speedX);
		material.SetShaderParameter("speed_y", speedY);
		material.SetShaderParameter("mask", mask);
		material.SetShaderParameter("large_layer_mode", largeLayerMode);
		if (thrbulence != 0)
		{
			material.SetShaderParameter("thrbulence", thrbulence);
		}
	}
	private Rect2 GetSakuraParticleRegion(Texture2D atlas, int frame)
	{
		float cellWidth = atlas.GetWidth() / (float)SakuraParticleColumns;
		float cellHeight = atlas.GetHeight() / (float)SakuraParticleRows;
		int column = frame % SakuraParticleColumns;
		int row = frame / SakuraParticleColumns;
		return new Rect2(column * cellWidth, row * cellHeight, cellWidth, cellHeight);
	}
	private void UpdateSakuraWeatherAnimation(double delta)
	{
		if (WeatherInfo == null || ((byte)WeatherInfo.Flag) != 1 || SakuraWeatherTextures.Count == 0)
		{
			return;
		}

		SakuraWeatherAnimationTime += delta;
		int frame = (int)Math.Floor(SakuraWeatherAnimationTime * SakuraParticleFrameRate) % SakuraParticleFrameCount;
		if (frame == SakuraWeatherFrame)
		{
			return;
		}

		SakuraWeatherFrame = frame;
		foreach (AtlasTexture texture in SakuraWeatherTextures)
		{
			if (texture?.Atlas == null)
			{
				continue;
			}
			texture.Region = GetSakuraParticleRegion(texture.Atlas, frame);
		}
	}
	private void SetupWeatherMode1Layer(GpuParticles2D particleLayer, string texturePath, int particleType, int amount, int speedX, int speedY, int flag)
	{
		Texture2D atlas = GD.Load<Texture2D>(texturePath);
		AtlasTexture texture = new()
		{
			Atlas = atlas,
			Region = GetSakuraParticleRegion(atlas, 0)
		};
		ShaderMaterial material = new()
		{
			Shader = GD.Load<Shader>("res://shader/weather_mode1.gdshader")
		};
		amount = Math.Max(1, amount);
		particleLayer.Texture = texture;
		particleLayer.Material = null;
		particleLayer.ProcessMaterial = material;
		particleLayer.Amount = amount;
		particleLayer.Lifetime = WeatherParticles.Lifetime;
		particleLayer.Explosiveness = WeatherParticles.Explosiveness;
		particleLayer.Visible = true;
		particleLayer.Emitting = true;
		material.SetShaderParameter("speed_x", speedX);
		material.SetShaderParameter("speed_y", speedY);
		material.SetShaderParameter("forced_type", particleType);
		material.SetShaderParameter("initial_fill_count", (flag & 0x100) != 0 ? 4 * amount / 5 : 0);
		material.SetShaderParameter("texture_scale", SakuraParticleTextureScale);
		SakuraWeatherTextures.Add(texture);
	}
	private void ClearExtraWeatherParticles()
	{
		foreach (GpuParticles2D particleLayer in ExtraWeatherParticles)
		{
			if (IsInstanceValid(particleLayer))
			{
				particleLayer.QueueFree();
			}
		}
		ExtraWeatherParticles.Clear();
		SakuraWeatherTextures.Clear();
	}
	public void ResetWeather()
	{
		ClearStorySnow();
		var lifecycleAttempt=BeginBaseTitleWeatherLifecycle("ResetWeatherAttempt",0);
		ClearMode4Weather();
		ClearExtraWeatherParticles();
		SakuraWeatherAnimationTime = 0.0;
		SakuraWeatherFrame = -1;
		Rain.Hide();
		Rain.Stop();
		WeatherInfo = null;
		WeatherParticles.Amount = 1;
		WeatherParticles.Visible = false;
		WeatherParticles.Emitting = false;
		WeatherParticles.Material = null;
		WeatherParticles.ProcessMaterial = null;
		CompleteBaseTitleWeatherLifecycle(lifecycleAttempt,0,true);

	}
	public void UpdateWeatherIndex()
	{
		if (WeatherInfo == null)
		{
			return;
		}
		if ((byte)WeatherInfo.Flag == 0)
		{
			ResetWeather();
		}
		else if (WeatherInfo.Index == 2)
		{
			SetWeatherIndex(0);
		}
		else
		{
			ResetWeather();
		}
	}
	public void SetWeatherSpeedX(int val)
	{
		if (val == -1000) return;
        if(TryApplyStorySnowChange(val,-1000,-1000,-1000,-1000,-1000))return;
		WeatherInfo.SpeedX = val;
		Mode4Weather?.Model.SetSpeedX(val);
		if (WeatherParticles.ProcessMaterial != null && WeatherParticles.ProcessMaterial is ShaderMaterial)
		{
			(WeatherParticles.ProcessMaterial as ShaderMaterial).SetShaderParameter("speed_x", val);
		}
		foreach (GpuParticles2D particleLayer in ExtraWeatherParticles)
		{
			if (particleLayer.ProcessMaterial is ShaderMaterial material)
			{
				material.SetShaderParameter("speed_x", val);
			}
		}

	}
	public void SetWeatherSpeedY(int val)
	{
		if (val == -1000) return;
        if(TryApplyStorySnowChange(-1000,val,-1000,-1000,-1000,-1000))return;
		WeatherInfo.SpeedY = val;
		Mode4Weather?.Model.SetSpeedY(val);
		if (WeatherParticles.ProcessMaterial != null && WeatherParticles.ProcessMaterial is ShaderMaterial)
		{
			(WeatherParticles.ProcessMaterial as ShaderMaterial).SetShaderParameter("speed_y", val);
		}
		foreach (GpuParticles2D particleLayer in ExtraWeatherParticles)
		{
			if (particleLayer.ProcessMaterial is ShaderMaterial material)
			{
				material.SetShaderParameter("speed_y", val);
			}
		}

	}
	public void SetWeatherCount(int val)
	{
		if (val == -1000) return;
        if(TryApplyStorySnowChange(-1000,-1000,val,-1000,-1000,-1000))return;
		if (Mode4Weather != null)
		{
			Mode4Weather.Model.SetCount(val);
			WeatherInfo.Count = Mode4Weather.Model.Count;
			return;
		}
		WeatherInfo.Count = val;
		if (((byte)WeatherInfo.Flag) == 1 && ExtraWeatherParticles.Count == 2)
		{
			int largeCount = Math.Max(1, val / 20);
			int remaining = Math.Max(0, val - largeCount);
			WeatherParticles.Amount = largeCount;
			ExtraWeatherParticles[0].Amount = Math.Max(1, remaining / 2);
			ExtraWeatherParticles[1].Amount = Math.Max(1, remaining - remaining / 2);
		}
		else if (((byte)WeatherInfo.Flag) == 3 && ExtraWeatherParticles.Count == 1)
		{
			int largeCount = Math.Max(1, val / 32);
			WeatherParticles.Amount = Math.Max(1, val - largeCount);
			ExtraWeatherParticles[0].Amount = largeCount;
		}
		else if (((byte)WeatherInfo.Flag) == 6 && ExtraWeatherParticles.Count == 1)
		{
			int largeCount = Math.Max(1, val / 4);
			WeatherParticles.Amount = Math.Max(1, val - largeCount);
			ExtraWeatherParticles[0].Amount = largeCount;
		}
		else
		{
			WeatherParticles.Amount = val;
		}
	}
	internal void ClearMode4Weather()
	{
		if (Mode4Weather == null) return;
		var old = Mode4Weather; Mode4Weather = null;
		old.SetPhysicsProcess(false); old.Hide(); old.Atlas = null; old.Model = null;
		old.GetParent()?.RemoveChild(old); old.QueueFree();
	}
	public void SetWeatherTurbulence(int value)
	{
		if (value == -1000) return;
        if(TryApplyStorySnowChange(-1000,-1000,-1000,-1000,-1000,value))return;
		Mode4Weather?.Model.SetTurbulence(value);
	}
    private void ClearStorySnow()
    {
        var old=storySnow;storySnow=null;old?.Dispose();
    }
    // Whole script requests choose CPU or legacy fallback before any target
    // mutation. Unsupported changes restart GPU from latest saveable targets;
    // no particle-state conversion or seamless-continuity claim is made.
    public bool TryApplyStorySnowChange(int x,int y,int count,int group,int index,int turbulence)
    {
        if(storySnow==null||WeatherInfo==null)return false;
        static int Pick(int value,int current)=>value==-1000?current:value;
        int nx=Pick(x,WeatherInfo.SpeedX),ny=Pick(y,WeatherInfo.SpeedY);
        int nc=Math.Clamp(Pick(count,WeatherInfo.Count),0,400);
        int ng=Pick(group,WeatherInfo.Flag2),ni=Pick(index,WeatherInfo.Index);
        int nt=Pick(turbulence,WeatherInfo.Thrbulence);
        if(storySnow.TryChange(x,y,count,group,index,turbulence))
        {
            WeatherInfo.SpeedX=nx;WeatherInfo.SpeedY=ny;WeatherInfo.Count=nc;
            WeatherInfo.Flag2=ng;WeatherInfo.Index=ni;WeatherInfo.Thrbulence=nt;
        }
        else SetWeather(WeatherInfo.Flag,nx,ny,nt,nc,ng,ni);
        return true;
    }
	public void SetWeatherDrawGroup(int value)
	{
        if(value!=-1000&&TryApplyStorySnowChange(-1000,-1000,-1000,value,-1000,-1000))return;
		if (value != -1000) WeatherInfo.Flag2 = value;
	}
}
