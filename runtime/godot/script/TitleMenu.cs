// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for measured original Japanese title policy; see ../UPSTREAM.json.
using Godot;
using System.Threading.Tasks;



public partial class TitleMenu : Control
{
	[Export]
	public Wa2Button CgModeButton;
	[Export]
	public Wa2Button BgmModeButton;
	[Export]
	public Control MenuBttons;
	[Export]
	public Control InitalStart;
	[Export]
	public AnimationPlayer AnimationPlayer;
	[Export]
	public Wa2Button StartButton;
	[Export]
	public Wa2Button LoadtButton;
	[Export]
	public Wa2Button OptionsButton;
	[Export]
	public Wa2Button QuitButton;
	[Export]
	public Wa2Button ICButton;
	[Export]
	public Wa2Button CcButton;
	[Export]
	public Wa2Button CodeaButton;
	[Export]
	public Wa2Button StartBackButton;
	[Export]
	public Wa2Button SpecialBackButton;
	[Export]
	public Wa2Button SpecialButton;
	[Export]
	public Control Special;
	[Export]
	public Control DigitalNovel;
	[Export]
	public Wa2Button DigitalNovelButton;
	[Export]
	public Wa2Button DigitalNovelBackButton;
	[Export]
	public Wa2Button DigitalNovel1Button;
	[Export]
	public Wa2Button DigitalNovel2Button;
	[Export]
	public Wa2Button SceneReplayButton;
	[Export]
	public Wa2Button VoiceMessageButton;
	private Wa2EngineMain _engine;
	private bool NativeBase => NativePlayerMode.Enabled && OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base";
	private bool NativeSpecial => NativePlayerMode.Enabled && OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special";
	public NativeSpecialTitle SpecialPages { get; private set; }
	private NativeSpecialVoiceHost _specialVoiceHost;
	private NativeTitlePolicy Policy => NativeTitlePolicy.Read(_engine.ReadSysFlag);
	private bool _starting;
	private ShaderMaterial _observedBaseTitleSnowMaterial;
	// Corrected title snow is shared by matching and future Enhanced modes.
	// Shared low600 selection is best-effort; Special low603 has the same fixed request shape.
	private bool BaseTitleCpuSnowEnabled =>
		ProjectSettings.GetSetting("wa2_player/cpu_title_snow", true).AsBool();
	private BaseTitleCpuSnowAdapterCandidateV1_20261020 _baseTitleCpuSnow;
	private ColorRect _baseTitleCpuBackground;
	private ShaderMaterial _baseTitleCpuBackgroundMaterial;
	private readonly EnhancedPresentationCadence _titlePresentationCadence = new();
	private System.Func<long, int, int> _titlePresentationUpdate;
	private bool _titlePresentationActive;
	private void ResetTitlePresentationCadence()
	{
		_titlePresentationCadence.Reset(0);
		_titlePresentationActive = false;
	}
	private BaseTitleLow600HostControllerV2_20261020.OpenToken BeginBaseTitleCpuOpen()
	{
		ResetTitlePresentationCadence();
		// Narrow ordinary proposal is ReplayMode0 only. Selected replay703 keeps
		// the null-token legacy path until its source arrival is qualified.
		if (!BaseTitleCpuSnowEnabled || !(NativeBase || NativeSpecial) ||
			_engine.Lang != Wa2EngineMain.Language.JP || _engine.ReplayMode != 0)
		{
			RetireBaseTitleCpuSnow(); // Restore exact original GPU before a null-token legacy opening.
			return null;
		}
		_baseTitleCpuBackground = GetNode<ColorRect>("ColorRect");
		if (_baseTitleCpuBackground.Material is not ShaderMaterial material)
			throw new System.InvalidOperationException("Exact Title background ShaderMaterial required");
		_baseTitleCpuBackgroundMaterial = material;
		_baseTitleCpuSnow ??= new BaseTitleCpuSnowAdapterCandidateV1_20261020(this, AnimationPlayer, _engine);
		return _baseTitleCpuSnow.BeginOpen();
	}
	private bool IsBaseTitleCpuOpenCurrent(BaseTitleLow600HostControllerV2_20261020.OpenToken token, bool requireSession)
	{
		return token != null && _baseTitleCpuSnow != null && token.Epoch == _baseTitleCpuSnow.Epoch &&
			(!requireSession || _baseTitleCpuSnow.IsCurrentSession(token)) && IsVisibleInTree() && (NativeBase || NativeSpecial) &&
			_engine.Lang == Wa2EngineMain.Language.JP && _engine.ReplayMode == 0 &&
			_engine.State == Wa2EngineMain.GameState.TITLE && _engine.Script == null && !_starting;
	}
	private static bool BaseTitleCpuAnimationFinished(Variant[] completion, string expected) =>
		completion != null && completion.Length == 1 && completion[0].AsStringName().ToString() == expected;
	private void RetireBaseTitleCpuSnow()
	{
		ResetTitlePresentationCadence();
		_baseTitleCpuSnow?.Retire();
	}
	internal void InvalidateBaseTitleCpuWeatherLifecycleCandidate() => RetireBaseTitleCpuSnow();
	private bool TryReadBaseTitleBackgroundSourceY(out float sourceY)
	{
		sourceY=0;
		if (!GodotObject.IsInstanceValid(_baseTitleCpuBackground) ||
			!GodotObject.IsInstanceValid(_baseTitleCpuBackgroundMaterial) ||
			!ReferenceEquals(GetNodeOrNull<ColorRect>("ColorRect"),_baseTitleCpuBackground) ||
			!ReferenceEquals(_baseTitleCpuBackground.Material,_baseTitleCpuBackgroundMaterial)) return false;
		Variant value=_baseTitleCpuBackgroundMaterial.GetShaderParameter("cur_offset");
		if (value.VariantType != Variant.Type.Vector2) return false;
		sourceY=value.AsVector2().Y;return float.IsFinite(sourceY);
	}
	public int AdvanceBaseTitleCpuSnowCandidate(ulong rawMilliseconds)
	{
		if (!EnhancedRuntime.Enabled)
		{
			if (_titlePresentationActive) ResetTitlePresentationCadence();
			return AdvanceBaseTitleCpuSnowAtSample(rawMilliseconds);
		}
		// Keep the measured host's own positive signed-time admission unchanged.
		if (rawMilliseconds > long.MaxValue) throw new System.ArgumentOutOfRangeException(nameof(rawMilliseconds));
		long sample = (long)rawMilliseconds;
		if (!_titlePresentationActive)
		{
			_titlePresentationCadence.Reset(sample);
			_titlePresentationActive = true;
		}
		_titlePresentationUpdate ??= (time, _) => AdvanceBaseTitleCpuSnowAtSample(checked((ulong)time));
		return _titlePresentationCadence.Advance(sample, _titlePresentationUpdate).Updates;
	}
	private int AdvanceBaseTitleCpuSnowAtSample(ulong rawMilliseconds)
	{
		if (!BaseTitleCpuSnowEnabled) { RetireBaseTitleCpuSnow(); return 0; }
		// Modal menus keep this exact Title visible; ambient weather continues.
		if (!(NativeBase || NativeSpecial) || _engine.Lang != Wa2EngineMain.Language.JP ||
			_engine.State != Wa2EngineMain.GameState.TITLE || !IsVisibleInTree() ||
			_engine.Script != null || !GodotObject.IsInstanceValid(_engine.UiMgr) ||
			!ReferenceEquals(_engine.UiMgr.TitleMenu, this) || _baseTitleCpuSnow == null) return 0;
		bool hasSourceY=TryReadBaseTitleBackgroundSourceY(out float sourceY);
		// Conditional request precedes the SAME sampled visit's weather attempt.
		// Do not start a new request while a story transition is already closing.
		if (!_starting && _baseTitleCpuSnow.TryObserveOrdinaryArrival(rawMilliseconds,hasSourceY,sourceY,out int advanced)) return advanced;
		return _baseTitleCpuSnow.VisitFromTitleProcess(rawMilliseconds);
	}

	// Base ordinary replay handoff only. The menu owns
	// actual eligibility/selection/raw30; Title owns distinct later callbacks.
	private enum NativeReplayStage { None, MenuCleanup, Fade, StartDispatcher }
	private NativeReplayStage _nativeReplayStage;
	private SceneReplayMenu _nativeReplayOwner;
	private NativeSceneReplayPolicy.EntryRequest _nativeReplayRequest;
	private bool _nativeReplayOrdinaryTitle;
	private int _nativeReplayFadeCounter;
	private double _nativeReplaySeconds;
	private const double NativeReplayUpdateRate = 60.0;
	private const int NativeReplayMaxCatchupUpdates = 60;

	private void ConfigureNativeReplayHandoff()
	{
		if (!NativeBase || _engine.Lang != Wa2EngineMain.Language.JP) return;
		SceneReplayMenu menu = _engine.UiMgr.SceneReplayMenu;
		if (!GodotObject.IsInstanceValid(menu))
			throw new System.InvalidOperationException("Native replay menu owner unavailable");
		// This Base package is the bundled IC/CC/Coda dataset. Its installed IC
		// capability admits category0; this is neither a new SYS unlock nor a
		// claim that the original two installation globals were native fields.
		menu.OriginalIcAvailable = () => NativeBase;
		menu.QualifiedReplayHandoff = request => QueueNativeReplayHandoff(menu, request);
	}

	private bool NativeReplayTitleContext() => NativeBase &&
		_engine.Lang == Wa2EngineMain.Language.JP && IsVisibleInTree() &&
		_engine.State == Wa2EngineMain.GameState.TITLE && _engine.Script == null;

	private void QueueNativeReplayHandoff(SceneReplayMenu menu,
		NativeSceneReplayPolicy.EntryRequest request)
	{
		// Only the actual top menu's ordinary activation can set this private
		// latch. No save/load field, SYS value or original global is fabricated.
		if (_starting || _nativeReplayStage != NativeReplayStage.None ||
			!NativeReplayTitleContext() || !GodotObject.IsInstanceValid(menu) ||
			menu != _engine.UiMgr.SceneReplayMenu || !menu.IsVisibleInTree() ||
			_engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != menu ||
			!NativeSceneReplayTitleStartPolicy.ValidRequest(request) ||
			_engine.ReplayMode != request.ReplayMode)
			throw new System.InvalidOperationException("Replay handoff lacks ordinary Title/menu context");
		_nativeReplayOwner = menu;
		_nativeReplayRequest = request;
		_nativeReplayOrdinaryTitle = true;
		_nativeReplayFadeCounter = 0;
		_nativeReplaySeconds = 0;
		_nativeReplayStage = NativeReplayStage.MenuCleanup;
		_starting = true;
		ClearBasePointerSound();
		// Do not pop/hide in this input callback, play a duplicate cue/raw30,
		// start a script, or advance the Title fade here.
	}

	private void NativeReplaySourceCallback()
	{
		if (!NativeReplayTitleContext() || !_starting || !_nativeReplayOrdinaryTitle ||
			!GodotObject.IsInstanceValid(_nativeReplayOwner) ||
			_nativeReplayOwner != _engine.UiMgr.SceneReplayMenu ||
			!NativeSceneReplayTitleStartPolicy.ValidRequest(_nativeReplayRequest) ||
			_engine.ReplayMode != _nativeReplayRequest.ReplayMode ||
			_engine.UiMgr.UiQueue.Count == 0)
			throw new System.InvalidOperationException("Replay Title context changed before source callback");
		if (_nativeReplayStage == NativeReplayStage.MenuCleanup)
		{
			if (_engine.UiMgr.UiQueue.Peek() != _nativeReplayOwner || !_nativeReplayOwner.IsVisibleInTree())
				throw new System.InvalidOperationException("Replay menu no longer owns its cleanup");
			_nativeReplayOwner.FaseClose(); // NEXT callback after activation.
			if (_engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this)
				throw new System.InvalidOperationException("Replay cleanup did not restore Title ownership");
			AnimationPlayer.Stop();
			RetireBaseTitleCpuSnow(); // Conservative candidate replay invalidation, not original timing acceptance.
			Scale = Vector2.One;
			Modulate = Colors.White;
			_nativeReplayStage = NativeReplayStage.Fade;
			return; // No c1 in the menu cleanup callback.
		}
		if (_engine.UiMgr.UiQueue.Peek() != this)
			throw new System.InvalidOperationException("Title lost replay fade/cleanup ownership");
		if (_nativeReplayStage == NativeReplayStage.Fade)
		{
			var frame = NativeSceneReplayTitleStartPolicy.Advance(_nativeReplayFadeCounter);
			if (frame.RawMusicStop.HasValue)
				_engine.SoundMgr.StopScriptBgm(frame.RawMusicStop.Value); // c1=29; c45=0.
			float brightness = frame.RelativeRgbBrightness;
			Modulate = new Color(brightness, brightness, brightness, 1);
			_nativeReplayFadeCounter = frame.Counter;
			// The menu has been popped; Title is the sole menu music-step owner
			// for these fade callbacks. Actual Wine scheduler/audio parity OPEN.
			_engine.SoundMgr.StepMusic();
			if (frame.CleanupOnFollowingCallback)
				_nativeReplayStage = NativeReplayStage.StartDispatcher;
			return; // c45 stays on Title RGB0; final cleanup is a later callback.
		}
		if (_nativeReplayStage != NativeReplayStage.StartDispatcher ||
			!NativeSceneReplayTitleStartPolicy.CanStartAfterCleanup(_nativeReplayRequest,
				NativeSceneReplayPolicy.SourceTitleGameKind,
				_nativeReplayOrdinaryTitle ? 0 : 1, _nativeReplayFadeCounter))
			throw new System.InvalidOperationException("Replay dispatcher start admission failed");
		// Native ordinary reset path: StartScript validates the root, then resets
		// Calendar/GameFlags/backlog/stack. It preserves the selected ReplayMode.
		// Original406db0 calendar/resource-state equivalence remains unaccepted.
		_engine.StartScript(_nativeReplayRequest.Script); // Always original9999.
		_engine.UiMgr.OpenGame(); // The ordinary game scheduler owns dispatch.
		if (IsVisibleInTree())
			throw new System.InvalidOperationException("Visible Title remained after replay OpenGame");
		Modulate = Colors.White; // Only AFTER the Title is hidden.
		_nativeReplayStage = NativeReplayStage.None;
		_nativeReplayOwner = null;
		_nativeReplayRequest = default;
		_nativeReplayOrdinaryTitle = false;
		_nativeReplaySeconds = 0;
		_starting = false;
	}

	private void AdvanceNativeReplayHandoff(double delta)
	{
		if (_nativeReplayStage == NativeReplayStage.None) return;
		if (!double.IsFinite(delta) || delta < 0)
			throw new System.ArgumentOutOfRangeException(nameof(delta));
		// Explicit native60Hz/catchup policy, not an original wall-clock proof.
		_nativeReplaySeconds = System.Math.Min(1, _nativeReplaySeconds + delta);
		int updates = 0;
		while (_nativeReplaySeconds >= 1 / NativeReplayUpdateRate &&
			updates++ < NativeReplayMaxCatchupUpdates && _nativeReplayStage != NativeReplayStage.None)
		{
			_nativeReplaySeconds -= 1 / NativeReplayUpdateRate;
			NativeReplaySourceCallback();
		}
	}


	// Base main-page presentation only. The inherited buttons, their handlers,
	// availability policy and animation alpha/input tracks remain the owners.
	private sealed class BaseMainRow
	{
		public Wa2Button Button;
		public AtlasTexture NormalLabel;
		public AtlasTexture SelectedLabel;
		public TextureRect Label;
		public TextureRect SelectedBackground;
	}
	private BaseMainRow[] _baseMainRows;
	private TextureRect _baseMainDescription;
	private AtlasTexture[] _baseMainDescriptions;
	private Window _baseMainWindow;
	private Vector2 _baseMainPointer;
	private bool _baseMainPointerKnown;
	private AudioStream _basePointerHoverStream;
	private Wa2Button _basePointerSoundSelection, _basePointerSoundPrevious;
	private ulong _basePointerMotionRevision, _basePointerSoundRevision;

	private bool BasePointerSoundInputAvailable() => NativeBase &&
		_engine.Lang == Wa2EngineMain.Language.JP && !_starting && IsVisibleInTree() &&
		_engine.State == Wa2EngineMain.GameState.TITLE &&
		_engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this &&
		AnimationPlayer.CurrentAnimation != "close" &&
		GodotObject.IsInstanceValid(_baseMainWindow) && _baseMainWindow.HasFocus();

	private void ClearBasePointerSound()
	{
		_basePointerSoundPrevious = null;
		_basePointerSoundRevision = _basePointerMotionRevision;
	}

	private void RefreshBasePointerSound()
	{
		// Original selected-ID changes use resident cue9211. Requiring new
		// owned-window motion is native safety, not original keyboard parity.
		bool moved = _basePointerSoundRevision != _basePointerMotionRevision;
		_basePointerSoundRevision = _basePointerMotionRevision;
		if (moved && _basePointerSoundSelection != null &&
			_basePointerSoundSelection != _basePointerSoundPrevious)
		{
			_basePointerHoverStream ??= ResourceLoader.Load<AudioStream>("res://assets/se/SE_9211.wa2wav");
			_engine.SoundMgr.PlaySysSe(_basePointerHoverStream);
		}
		_basePointerSoundPrevious = _basePointerSoundSelection;
	}

	private static AtlasTexture MainSlice(Texture2D atlas, int x, int y, int width, int height) =>
		new() { Atlas = atlas, Region = new Rect2(x, y, width, height) };

	private static TextureRect MainImage(string name, Texture2D texture, Vector2 position, Vector2 size) =>
		new() {
			Name = name, Texture = texture, Position = position, Size = size,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			MouseFilter = MouseFilterEnum.Ignore
		};

	private static Texture2D MainRawAtlas(string path, Vector2I extent)
	{
		// These are UI atlas pixels, independent of the active story EffectMode.
		byte[] bytes = Wa2Resource.LoadFileBuffer(path);
		using var image = new Image();
		if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok || image.GetSize() != extent)
			throw new System.IO.InvalidDataException("Original Base main-page atlas unavailable: " + path);
		return EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), path);
	}

	private void ConfigureBaseMainHover()
	{
		if (_baseMainRows != null || !NativeBase || _engine.Lang != Wa2EngineMain.Language.JP) return;
		// Open() is called after Engine.InitGame loads the archive catalogue;
		// child _Ready would be too early for raw archive UI texture loading.
		var labels = MainRawAtlas("T0100.tga", new Vector2I(640, 640));
		var backgrounds = MainRawAtlas("T0101.tga", new Vector2I(320, 80));
		var descriptions = MainRawAtlas("T0200.tga", new Vector2I(288, 320));
		var captions = MainRawAtlas("T0201.tga", new Vector2I(288, 160));

		// The original main rectangles and quads use the 1280x720 game plane.
		// Only MenuBttons is normalized; chapter/bonus/Special pages stay intact.
		MenuBttons.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
		MenuBttons.Position = Vector2.Zero;
		MenuBttons.Size = new Vector2(1280, 720);
		MenuBttons.Scale = Vector2.One;
		MenuBttons.PivotOffset = Vector2.Zero;
		MenuBttons.CustomMinimumSize = Vector2.Zero;
		var caption = MenuBttons.GetNode<TextureRect>("TextureRect3");
		caption.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
		caption.Position = new Vector2(496, 608);
		caption.Size = new Vector2(288, 40);
		caption.Texture = MainSlice(captions, 0, 0, 288, 40);
		caption.MouseFilter = MouseFilterEnum.Ignore;

		Wa2Button[] buttons = { StartButton, LoadtButton, OptionsButton, SpecialButton, QuitButton };
		int[] slots = { 0, 1, 2, 3, 5 };
		_baseMainRows = new BaseMainRow[buttons.Length];
		_baseMainDescriptions = new AtlasTexture[buttons.Length];
		for (int i = 0; i < buttons.Length; i++)
		{
			var button = buttons[i];
			if (button.GetParent() != MenuBttons)
				throw new System.InvalidOperationException("Unexpected Base main-page button owner");
			// The full 320px artwork must not enlarge the original 140x32 hit.
			// Null textures make these same TextureButtons transparent hit owners.
			button.TextureNormal = null;
			button.TextureHover = null;
			button.TexturePressed = null;
			button.TextureDisabled = null;
			button.TextureFocused = null;
			button.IgnoreTextureSize = true;
			button.CustomMinimumSize = Vector2.Zero;
			button.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
			button.Position = new Vector2(570, 360 + 40 * slots[i]);
			button.Size = new Vector2(140, 32);
			button.GetNode<TextureRect>("TextureRect").Hide();
			var normal = MainImage("OriginalNormalBackground", MainSlice(backgrounds, 0, 0, 320, 40),
				new Vector2(-90, 0), new Vector2(320, 40));
			var selected = MainImage("OriginalSelectedBackground", MainSlice(backgrounds, 0, 40, 320, 40),
				new Vector2(-90, 0), new Vector2(320, 40));
			// Source31+i property3: enabled ADD, SRCALPHA/ONE. Keep it a
			// separate layer between normal104e and label1050 (selected104f).
			selected.Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
			selected.Hide();
			var normalLabel = MainSlice(labels, 0, i * 40, 320, 40);
			var selectedLabel = MainSlice(labels, 320, i * 40, 320, 40);
			var label = MainImage("OriginalLabel", normalLabel, new Vector2(-90, 0), new Vector2(320, 40));
			button.AddChild(normal);
			button.AddChild(selected);
			button.AddChild(label);
			EnhancedTitleVectorLabel.Attach(label, false, i);
			_baseMainRows[i] = new BaseMainRow {
				Button = button, NormalLabel = normalLabel, SelectedLabel = selectedLabel,
				Label = label, SelectedBackground = selected
			};
			_baseMainDescriptions[i] = MainSlice(descriptions, 0, i * 20, 288, 20);
		}
		_baseMainDescription = MainImage("OriginalMainDescription", _baseMainDescriptions[0],
			new Vector2(496, 608), new Vector2(288, 20));
		MenuBttons.AddChild(_baseMainDescription);
		_baseMainDescription.Hide();
		_baseMainWindow = GetWindow();
		_baseMainWindow.MouseExited += ClearBaseMainPointer;
		_baseMainWindow.SizeChanged += ClearBaseMainPointer;
		_baseMainWindow.FocusExited += ClearBaseMainPointer;
	}

	private void ClearBaseMainPointer()
	{
		_baseMainPointerKnown = false;
		ClearBasePointerSound();
		if (_baseMainRows == null) return;
		foreach (var row in _baseMainRows)
		{
			row.Label.Texture = row.NormalLabel;
			row.SelectedBackground.Hide();
		}
		_baseMainDescription?.Hide();
	}

	public override void _ExitTree()
	{
		_baseTitleCpuSnow?.DisposeForTreeExit();
		if (GodotObject.IsInstanceValid(_baseMainWindow))
		{
			_baseMainWindow.MouseExited -= ClearBaseMainPointer;
			_baseMainWindow.SizeChanged -= ClearBaseMainPointer;
			_baseMainWindow.FocusExited -= ClearBaseMainPointer;
		}
		_baseMainPointerKnown = false;
	}

	public override void _Input(InputEvent input)
	{
		if (_baseMainRows == null || !GodotObject.IsInstanceValid(_baseMainWindow) ||
			input is not InputEventMouse mouse ||
			input is not InputEventMouseMotion && input is not InputEventMouseButton ||
			mouse.WindowId != _baseMainWindow.GetWindowId() ||
			!float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
		if (!BasePointerSoundInputAvailable())
			ClearBasePointerSound();
		else if (input is InputEventMouseButton)
			_basePointerSoundRevision = _basePointerMotionRevision;
		else if (input is InputEventMouseMotion motion &&
			float.IsFinite(motion.Relative.X) && float.IsFinite(motion.Relative.Y) &&
			motion.Relative != Vector2.Zero &&
			(!_baseMainPointerKnown || mouse.Position != _baseMainPointer))
			_basePointerMotionRevision++;
		_baseMainPointer = mouse.Position;
		_baseMainPointerKnown = true;
	}


	private void RefreshBaseMainHover()
	{
		if (_baseMainRows == null) return;
		bool active = NativeBase && _engine.Lang == Wa2EngineMain.Language.JP && !_starting &&
			IsVisibleInTree() && MenuBttons.IsVisibleInTree() &&
			_engine.State == Wa2EngineMain.GameState.TITLE &&
			_engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this &&
			AnimationPlayer.CurrentAnimation != "close" &&
			GodotObject.IsInstanceValid(_baseMainWindow) &&
			_baseMainPointerKnown && _baseMainWindow.HasFocus();
		int selected = -1;
		if (active)
			for (int i = 0; i < _baseMainRows.Length; i++)
			{
				var button = _baseMainRows[i].Button;
				if (button.Disabled || !button.IsVisibleInTree() ||
					button.MouseFilter == MouseFilterEnum.Ignore) continue;
				var transform = button.GetGlobalTransformWithCanvas();
				float determinant = transform.Determinant();
				if (!float.IsFinite(determinant) || determinant == 0) continue;
				Vector2 point = transform.AffineInverse() * _baseMainPointer;
				if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) continue;
				if (new Rect2(Vector2.Zero, button.Size).HasPoint(point))
				{
					selected = i;
					break;
				}
			}
		for (int i = 0; i < _baseMainRows.Length; i++)
		{
			var row = _baseMainRows[i];
			bool highlight = i == selected;
			row.Label.Texture = highlight ? row.SelectedLabel : row.NormalLabel;
			row.SelectedBackground.Visible = highlight;
		}
		_baseMainDescription.Visible = selected >= 0;
		if (selected >= 0)
		{
			_baseMainDescription.Texture = _baseMainDescriptions[selected];
			_basePointerSoundSelection = _baseMainRows[selected].Button;
		}
	}

	public override void _Process(double delta)
	{
		AdvanceNativeReplayHandoff(delta);
		_basePointerSoundSelection = null;
		RefreshBaseMainHover();
		RefreshBaseSubpageHover();
		RefreshBasePointerSound();
	}

	// Independently bound Base Chapter(state18), Bonus(state17) and two-novel(state19)
	// settled presentation. Main04, its event pointer and all button actions stay owners.
	// Special title pages remain separately owned.
	private sealed class BaseSubpageRow
	{
		public Wa2Button Button;
		public AtlasTexture NormalLabel;
		public AtlasTexture SelectedLabel;
		public TextureRect Label;
		public TextureRect SelectedBackground;
	}
	private sealed class BaseSubpage
	{
		public Control Owner;
		public BaseSubpageRow[] Rows;
		public TextureRect Description;
		public AtlasTexture[] Descriptions;
	}
	private BaseSubpage[] _baseSubpages;
	private Window _baseSubpageWindow;

	private BaseSubpage BuildBaseSubpage(Control owner, Wa2Button[] buttons,
		int[] slots, int[] atlasRows, int[] hitWidths, int captionY,
		Texture2D labels, Texture2D backgrounds, Texture2D descriptions, Texture2D captions)
	{
		if (buttons.Length != slots.Length || buttons.Length != atlasRows.Length ||
			buttons.Length != hitWidths.Length)
			throw new System.InvalidOperationException("Unexpected Base title subpage table");
		owner.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
		owner.Position = Vector2.Zero;
		owner.Size = new Vector2(1280, 720);
		owner.Scale = Vector2.One;
		owner.PivotOffset = Vector2.Zero;
		owner.CustomMinimumSize = Vector2.Zero;
		var caption = owner.GetNode<TextureRect>("TextureRect3");
		caption.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
		caption.Position = new Vector2(496, 608);
		caption.Size = new Vector2(288, 40);
		caption.Texture = MainSlice(captions, 0, captionY, 288, 40);
		caption.MouseFilter = MouseFilterEnum.Ignore;
		var page = new BaseSubpage {
			Owner = owner, Rows = new BaseSubpageRow[buttons.Length],
			Descriptions = new AtlasTexture[buttons.Length]
		};
		for (int i = 0; i < buttons.Length; i++)
		{
			var button = buttons[i];
			if (button.GetParent() != owner || hitWidths[i] <= 0)
				throw new System.InvalidOperationException("Unexpected Base title subpage button owner");
			// The original source explicitly supplies32px hit height. Bonus
			// table second cells40 are not substituted for that call argument.
			int hitX = 640 - hitWidths[i] / 2;
			button.TextureNormal = null;
			button.TextureHover = null;
			button.TexturePressed = null;
			button.TextureDisabled = null;
			button.TextureFocused = null;
			button.IgnoreTextureSize = true;
			button.CustomMinimumSize = Vector2.Zero;
			button.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
			button.Position = new Vector2(hitX, 360 + 40 * slots[i]);
			button.Size = new Vector2(hitWidths[i], 32);
			button.GetNode<TextureRect>("TextureRect").Hide();
			var artPosition = new Vector2(480 - hitX, 0);
			var normal = MainImage("OriginalSubpageNormalBackground",
				MainSlice(backgrounds, 0, 0, 320, 40), artPosition, new Vector2(320, 40));
			var selected = MainImage("OriginalSubpageSelectedBackground",
				MainSlice(backgrounds, 0, 40, 320, 40), artPosition, new Vector2(320, 40));
			selected.Material = new CanvasItemMaterial { BlendMode = CanvasItemMaterial.BlendModeEnum.Add };
			selected.Hide();
			var normalLabel = MainSlice(labels, 0, atlasRows[i] * 40, 320, 40);
			var selectedLabel = MainSlice(labels, 320, atlasRows[i] * 40, 320, 40);
			var label = MainImage("OriginalSubpageLabel", normalLabel, artPosition, new Vector2(320, 40));
			button.AddChild(normal);
			button.AddChild(selected);
			button.AddChild(label);
			EnhancedTitleVectorLabel.Attach(label, false, atlasRows[i]);
			page.Rows[i] = new BaseSubpageRow {
				Button = button, NormalLabel = normalLabel, SelectedLabel = selectedLabel,
				Label = label, SelectedBackground = selected
			};
			page.Descriptions[i] = MainSlice(descriptions, 0, atlasRows[i] * 20, 288, 20);
		}
		page.Description = MainImage("OriginalSubpageDescription", page.Descriptions[0],
			new Vector2(496, 608), new Vector2(288, 20));
		owner.AddChild(page.Description);
		page.Description.Hide();
		return page;
	}

	private void ConfigureBaseSubpageHover()
	{
		if (_baseSubpages != null || !NativeBase || _engine.Lang != Wa2EngineMain.Language.JP) return;
		if (_baseMainRows == null || _baseMainDescriptions == null ||
			!GodotObject.IsInstanceValid(_baseMainWindow))
			throw new System.InvalidOperationException("Base main atlases must be ready before subpages");
		// These are the same raw atlases already authenticated and loaded by
		// Main04.Open. Reuse their texture objects; do not change story effects.
		Texture2D labels = _baseMainRows[0].NormalLabel.Atlas;
		Texture2D backgrounds = ((AtlasTexture)_baseMainRows[0].SelectedBackground.Texture).Atlas;
		Texture2D descriptions = _baseMainDescriptions[0].Atlas;
		Texture2D captions = ((AtlasTexture)MenuBttons.GetNode<TextureRect>("TextureRect3").Texture).Atlas;
		_baseSubpages = new[] {
			BuildBaseSubpage(InitalStart,
				new[] { ICButton, CcButton, CodeaButton, StartBackButton },
				new[] { 0, 1, 2, 5 }, new[] { 5, 6, 7, 8 }, new[] { 300, 240, 100, 65 }, 40,
				labels, backgrounds, descriptions, captions),
			BuildBaseSubpage(Special,
				new[] { DigitalNovelButton, CgModeButton, SceneReplayButton, BgmModeButton, VoiceMessageButton, SpecialBackButton },
				new[] { 0, 1, 2, 3, 4, 5 }, new[] { 9, 10, 11, 12, 13, 8 },
				new[] { 180, 140, 180, 140, 200, 65 }, 80,
				labels, backgrounds, descriptions, captions),
			BuildBaseSubpage(DigitalNovel,
				new[] { DigitalNovel1Button, DigitalNovel2Button, DigitalNovelBackButton },
				new[] { 0, 1, 5 }, new[] { 14, 15, 8 }, new[] { 300, 240, 65 }, 120,
				labels, backgrounds, descriptions, captions)
		};
		_baseSubpageWindow = _baseMainWindow;
		_baseSubpageWindow.MouseExited += ClearBaseSubpageHover;
		_baseSubpageWindow.SizeChanged += ClearBaseSubpageHover;
		_baseSubpageWindow.FocusExited += ClearBaseSubpageHover;
		TreeExiting += DisconnectBaseSubpageHover;
	}

	private void ClearBaseSubpageHover()
	{
		if (_baseSubpages == null) return;
		foreach (var page in _baseSubpages)
		{
			foreach (var row in page.Rows)
			{
				row.Label.Texture = row.NormalLabel;
				row.SelectedBackground.Hide();
			}
			page.Description.Hide();
		}
	}

	private void DisconnectBaseSubpageHover()
	{
		if (GodotObject.IsInstanceValid(_baseSubpageWindow))
		{
			_baseSubpageWindow.MouseExited -= ClearBaseSubpageHover;
			_baseSubpageWindow.SizeChanged -= ClearBaseSubpageHover;
			_baseSubpageWindow.FocusExited -= ClearBaseSubpageHover;
		}
		TreeExiting -= DisconnectBaseSubpageHover;
	}

	private void RefreshBaseSubpageHover()
	{
		if (_baseSubpages == null) return;
		// Reuse Main04's exact-window finite-event pointer. A modal, focus loss,
		// exit or resize cannot gain a stale or another-window hover owner.
		bool active = NativeBase && _engine.Lang == Wa2EngineMain.Language.JP && !_starting &&
			IsVisibleInTree() && _engine.State == Wa2EngineMain.GameState.TITLE &&
			_engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this &&
			AnimationPlayer.CurrentAnimation != "close" && _baseMainPointerKnown &&
			GodotObject.IsInstanceValid(_baseSubpageWindow) && _baseSubpageWindow.HasFocus();
		foreach (var page in _baseSubpages)
		{
			int selected = -1;
			if (active && page.Owner.IsVisibleInTree())
				for (int i = 0; i < page.Rows.Length; i++)
				{
					var button = page.Rows[i].Button;
					if (button.Disabled || !button.IsVisibleInTree() ||
						button.MouseFilter == MouseFilterEnum.Ignore) continue;
					var transform = button.GetGlobalTransformWithCanvas();
					float determinant = transform.Determinant();
					if (!float.IsFinite(determinant) || determinant == 0) continue;
					Vector2 point = transform.AffineInverse() * _baseMainPointer;
					if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) continue;
					if (new Rect2(Vector2.Zero, button.Size).HasPoint(point))
					{
						selected = i;
						break;
					}
				}
			for (int i = 0; i < page.Rows.Length; i++)
			{
				var row = page.Rows[i];
				bool highlight = i == selected;
				row.Label.Texture = highlight ? row.SelectedLabel : row.NormalLabel;
				row.SelectedBackground.Visible = highlight;
			}
			page.Description.Visible = selected >= 0;
			if (selected >= 0)
			{
				page.Description.Texture = page.Descriptions[selected];
				_basePointerSoundSelection = page.Rows[selected].Button;
			}
		}
	}

	private static void Availability(Wa2Button button, bool enabled)
	{
		button.Disabled = !enabled;
		button.Visible = enabled;
	}
	public void RefreshNativeAvailability()
	{
		if (!NativeBase) return;
		var policy = Policy;
		Availability(SpecialButton, policy.ChapterSelection);
		Availability(CcButton, policy.ChapterSelection);
		Availability(CodeaButton, policy.Coda);
		Availability(CgModeButton, policy.CgAndReplay);
		Availability(SceneReplayButton, policy.CgAndReplay);
		Availability(VoiceMessageButton, policy.VoiceMessages);
	}


	public override void _Ready()
	{
		_engine = Wa2EngineMain.Engine;
		VisibilityChanged += () => { if (!IsVisibleInTree()) RetireBaseTitleCpuSnow(); };
		StartButton.ButtonDown += OnStartButtonDown;
		StartBackButton.ButtonDown += OnStartBackButtonDown;
		QuitButton.ButtonDown += OnQuitButtonDown;
		ICButton.ButtonDown += OnIcButtonDown;
		CcButton.ButtonDown += OnCCButtonDown;
		SpecialButton.ButtonDown += OnSpecialButtonDown;
		SpecialBackButton.ButtonDown += OnSpecialBackButtonDown;
		// As1Button.ButtonDown += OnAs1ButtonDown;
		// As2Button.ButtonDown += OnAs2ButtonDown;
		DigitalNovel1Button.ButtonDown += OnDigitalNovel1ButtonDown;
		DigitalNovel2Button.ButtonDown += OnDigitalNovel2ButtonDown;
		DigitalNovelButton.ButtonDown += OnDigitalNovelButtonDown;
		DigitalNovelBackButton.ButtonDown += OnDigitalNovelBackButtonDown;
		OptionsButton.ButtonDown += OnOptionsButtonDown;
		BgmModeButton.ButtonDown += OnBgmModeButtonDown;
		CodeaButton.ButtonDown += OnCodeaButtonDown;
		LoadtButton.ButtonDown += OnLoadButtonDown;
		CgModeButton.ButtonDown += OnCgModeButtonDown;
		SceneReplayButton.ButtonDown += OnSceneReplayButtonDown;
		VoiceMessageButton.ButtonDown+=OnVoiceMessageButtonDown;
	}
	public void OnSceneReplayButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.CgAndReplay) return;
		ConfigureNativeReplayHandoff();
		_engine.UiMgr.OpenSceneReplayMenu();
	}
	public void OnVoiceMessageButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.VoiceMessages) return;
		_engine.UiMgr.OpenVoiceMessageMenu();
	}
	public void OnDigitalNovelButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.ChapterSelection) return;
		ClearBasePointerSound();
		Special.Hide();
		DigitalNovel.Show();
	}
	public void OnDigitalNovelBackButtonDown()
	{
		if (_starting) return;
		ClearBasePointerSound();
		DigitalNovel.Hide();
		Special.Show();

	}
	public void OnOptionsButtonDown()
	{
		if (_starting) return;
		_engine.UiMgr.OpenOptionsMenu();
	}
	public void OnCgModeButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.CgAndReplay) return;
		_engine.UiMgr.OpenCGModeMenu();
	}
	public void OnBgmModeButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.ChapterSelection) return;
		_engine.UiMgr.OpenBgmModeMenu();
	}
	public void OnLoadButtonDown()
	{
		if (_starting) return;
		_engine.UiMgr.OpenLoadMenu();
	}
	internal bool HasPendingTransition => _starting;
	private ProcessModeEnum? specialLoadProcessMode;
	internal bool TryBeginLoadTransition()
	{
		if (_starting || _engine.State != Wa2EngineMain.GameState.TITLE || !IsVisibleInTree()) return false;
		_starting = true;
		ClearBasePointerSound();
		if (GodotObject.IsInstanceValid(SpecialPages))
		{
			specialLoadProcessMode = SpecialPages.ProcessMode;
			SpecialPages.ProcessMode = ProcessModeEnum.Disabled;
		}
		return true;
	}
	internal void EndLoadTransition()
	{
		if (specialLoadProcessMode is ProcessModeEnum previous && GodotObject.IsInstanceValid(SpecialPages))
			SpecialPages.ProcessMode = previous;
		specialLoadProcessMode = null;
		_starting = false;
	}
	public void OnSpecialButtonDown()
	{
		if (_starting) return;
		if (NativeBase && !Policy.ChapterSelection) return;
		ClearBasePointerSound();
		RefreshNativeAvailability();
		MenuBttons.Hide();
		Special.Show();
	}
	public void OnCodeaButtonDown()
	{
		if (!_starting && (!NativeBase || Policy.Coda)) StartOrdinaryStory("3001");
	}
	public void OnCCButtonDown()
	{
		if (!_starting && (!NativeBase || Policy.ChapterSelection)) StartOrdinaryStory("2001");
	}
	public void OnDigitalNovel1ButtonDown()
	{
		if (!_starting && (!NativeBase || Policy.ChapterSelection)) StartOrdinaryStory("5000");
	}
	public void OnDigitalNovel2ButtonDown()
	{
		if (!_starting && (!NativeBase || Policy.ChapterSelection)) StartOrdinaryStory("5100");
	}
	public void OnIcButtonDown() => StartOrdinaryStory("1001");

	private bool CanResumeStoryStartTitle() => GodotObject.IsInstanceValid(this) && IsInsideTree() && IsVisibleInTree() &&
		GodotObject.IsInstanceValid(_engine) && ReferenceEquals(_engine, Wa2EngineMain.Engine) &&
		_engine.State == Wa2EngineMain.GameState.TITLE && _engine.CoreFault == null;

	private bool OwnsStoryStartTitle() => CanResumeStoryStartTitle() &&
		_engine.UiMgr.UiQueue.TryPeek(out var top) && top == this;

	private async void StartOrdinaryStory(string script, bool special = false)
	{
		if (_starting || !OwnsStoryStartTitle() || AnimationPlayer.IsPlaying()) return;
		_starting = true;
		var player = AnimationPlayer;
		var tree = GetTree();
		var close = new TaskCompletionSource<bool>();
		void Finished(StringName animation) => close.TrySetResult(animation == "close");
		void CheckClose()
		{
			// Stop and replacement need not emit AnimationFinished. Keep the
			// real close signal as the synchronous success edge.
			if (!OwnsStoryStartTitle() || !GodotObject.IsInstanceValid(player) ||
				!player.IsPlaying() || player.CurrentAnimation != "close") close.TrySetResult(false);
		}
		System.Exception failure = null;
		bool reopen = false;
		try
		{
			player.AnimationFinished += Finished;
			tree.ProcessFrame += CheckClose;
			ClearBasePointerSound();
			if (special)
			{
				_specialVoiceHost?.RetireForStoryTransition();
				SpecialPages.Hide();
			}
			_engine.SoundMgr.StopBgm();
			player.Play("close");
			bool closed = await close.Task;
			if (!OwnsStoryStartTitle())
			{
				// A newer page owns the UI. Wait for it to leave rather than
				// popping it or opening Title above it. Never retry the story.
				while (CanResumeStoryStartTitle() && !OwnsStoryStartTitle())
					await ToSignal(tree, SceneTree.SignalName.ProcessFrame);
				reopen = OwnsStoryStartTitle();
			}
			else
			{
				if (!closed) throw new System.InvalidOperationException("Title close animation was interrupted");
				EnhancedFlowTrace.Mark("title.story_start.commit.begin");
				_engine.StartScript(script);
				_engine.UiMgr.OpenGame();
				EnhancedFlowTrace.Mark("title.story_start.end");
			}
		}
		catch (System.Exception error) { failure = error; }
		finally
		{
			if (GodotObject.IsInstanceValid(player)) player.AnimationFinished -= Finished;
			if (GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= CheckClose;
			_starting = false;
		}
		if (reopen && OwnsStoryStartTitle())
		{
			// A fresh title opening consumes the engine's weather reset.
			// Leave the newer menu alone until Title owns the stack again.
			try { _engine.UiMgr.OpenTitleMenu(); return; }
			catch (System.Exception error) { failure = error; }
		}
		if (failure == null || !GodotObject.IsInstanceValid(this) || !IsInsideTree() ||
			!GodotObject.IsInstanceValid(_engine) || !ReferenceEquals(_engine, Wa2EngineMain.Engine)) return;
		GD.Print("Native story start failed: ", failure.Message);
		try { _engine.UiMgr.ReturnToTitleAfterSceneFailure(); }
		catch (System.Exception recoveryError)
		{
			_engine.BlockAfterLoadRecoveryFailure(new System.AggregateException(
				"Native story start could not return to title", failure, recoveryError));
		}
		_engine.UiMgr.UIConfirm.ShowFailure("開始できませんでした。");
	}
	// public async void OnAs1ButtonDown()
	// {
	// 	_engine.SoundMgr.StopBgm();
	// 	AnimationPlayer.Play("close");
	// 	await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
	// 	_engine.StartScript("6001");
	// 	_engine.UiMgr.OpenGame();

	// }
	// public async void OnAs2ButtonDown()
	// {
	// 	_engine.SoundMgr.StopBgm();
	// 	AnimationPlayer.Play("close");
	// 	await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
	// 	_engine.StartScript("6101");
	// 	_engine.UiMgr.OpenGame();

	// }
	public void OnQuitButtonDown()
	{
		if (_starting) return;
		TrialQuit.Request(this, "title_menu");
	}
	public void OnStartBackButtonDown()
	{
		if (_starting) return;
		ClearBasePointerSound();
		MenuBttons.Show();
		InitalStart.Hide();
	}
	public void OnSpecialBackButtonDown()
	{
		if (_starting) return;
		ClearBasePointerSound();
		MenuBttons.Show();
		Special.Hide();
	}
	public void OnStartButtonDown()
	{
		if (_starting) return;
		ClearBasePointerSound();
		if (NativeBase && !Policy.ChapterSelection)
		{
			OnIcButtonDown();
			return;
		}
		RefreshNativeAvailability();
		MenuBttons.Hide();
		InitalStart.Show();
	}
	private void ConfigureObservedBaseTitleSnow()
	{
		if (!NativeBase || _engine.Lang != Wa2EngineMain.Language.JP) return;
		// Observed ordinary Wine low preset, not CPU-clock/global snow parity.
		// Called after RESET: clone its disabled configuration into a fresh GPU
		// generation, then let the existing open/close tracks own emission.
		var previous = GetNode<GpuParticles2D>("GPUParticles2D");
		var index = previous.GetIndex();
		var snow = (GpuParticles2D)previous.Duplicate();
		if (_observedBaseTitleSnowMaterial == null)
		{
			_observedBaseTitleSnowMaterial = (ShaderMaterial)snow.ProcessMaterial.Duplicate(false);
			_observedBaseTitleSnowMaterial.Shader = GD.Load<Shader>("res://shader/native_title_mode3.gdshader");
		}
		// Configure while detached; do not expose an intermediate live material.
		snow.ProcessMaterial = _observedBaseTitleSnowMaterial;
		snow.Amount = 200;
		snow.Explosiveness = 1f;
		_observedBaseTitleSnowMaterial.SetShaderParameter("speed_x", 0f);
		_observedBaseTitleSnowMaterial.SetShaderParameter("speed_y", 5f);
		_observedBaseTitleSnowMaterial.SetShaderParameter("mask", 0x600);
		RemoveChild(previous);
		previous.QueueFree();
		snow.Name = "GPUParticles2D";
		AddChild(snow);
		MoveChild(snow, index);
		// Rebind the existing value/method tracks to this exact replacement name.
		AnimationPlayer.ClearCaches();
	}

	public async void Open()
	{
		ClearBasePointerSound();
		if (NativeSpecial)
		{
			if (SpecialPages == null)
			{
				SpecialPages = new NativeSpecialTitle();
				AddChild(SpecialPages);
				MoveChild(SpecialPages, GetChildCount() - 2); // Keep the close overlay above the pages.
				SpecialPages.Initialize(this, _engine);
			}
			SpecialPages.Hide();
            var specialCpuOpen = BeginBaseTitleCpuOpen();
			Show();
			AnimationPlayer.Play("RESET");
            var specialResetCompletion = await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
            if (specialCpuOpen != null)
            {
                if (!BaseTitleCpuAnimationFinished(specialResetCompletion,"RESET") ||
                    !IsBaseTitleCpuOpenCurrent(specialCpuOpen,false)) return;
                if (!_baseTitleCpuSnow.CompleteResetWithoutRequest(specialCpuOpen)) return;
                if (!IsBaseTitleCpuOpenCurrent(specialCpuOpen,true)) return;
            }
			MenuBttons.Hide(); InitalStart.Hide(); Special.Hide(); DigitalNovel.Hide();
			_engine.SoundMgr.StopBgm();
			AnimationPlayer.Play("open");
            var specialOpenCompletion = await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
            if (specialCpuOpen != null &&
                (!BaseTitleCpuAnimationFinished(specialOpenCompletion,"open") ||
                 !IsBaseTitleCpuOpenCurrent(specialCpuOpen,true))) return;
			if (_specialVoiceHost == null)
			{
				_specialVoiceHost = new NativeSpecialVoiceHost { Name = "NativeSpecialVoiceHost" };
				AddChild(_specialVoiceHost);
				try { _specialVoiceHost.Initialize(_engine); }
				catch (System.Exception error) when (error is System.IO.InvalidDataException || error is System.IO.IOException)
				{
					_specialVoiceHost.QueueFree(); _specialVoiceHost = null;
					GD.PushWarning("Special Voice namespace admission failed; Voice remains unavailable.");
				}
			}
			SpecialPages.InstallVoiceResourceOwner(_specialVoiceHost?.ResourceOwner);
			SpecialPages.ShowPage(NativeSpecialTitle.Page.Main);
			_engine.SoundMgr.PlayBgm(31);
			_engine.ReplayMode = 0;
			return;
		}
		if (NativeBase)
		{
			ConfigureNativeReplayHandoff();
			ConfigureBaseMainHover();
			ConfigureBaseSubpageHover();
			InitalStart.Hide();
			Special.Hide();
			DigitalNovel.Hide();
			MenuBttons.Show();
			RefreshNativeAvailability();
		}
		var cpuOpen = BeginBaseTitleCpuOpen();
		Show();
		AnimationPlayer.Play("RESET");
		var resetCompletion = await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
		if (cpuOpen != null)
		{
			if (!BaseTitleCpuAnimationFinished(resetCompletion, "RESET") || !IsBaseTitleCpuOpenCurrent(cpuOpen, false)) return;
			if (!_baseTitleCpuSnow.CompleteResetWithoutRequest(cpuOpen)) return;
			if (!IsBaseTitleCpuOpenCurrent(cpuOpen, true)) return;
		}
		else ConfigureObservedBaseTitleSnow();
		_engine.SoundMgr.StopBgm();
		if (_engine.ReplayMode > 0)
		{
			AnimationPlayer.Play("open");
			AnimationPlayer.Advance(AnimationPlayer.CurrentAnimation.Length);
			if (cpuOpen != null && !IsBaseTitleCpuOpenCurrent(cpuOpen, true)) return;
			_engine.UiMgr.OpenSceneReplayMenu();
		}
		else
		{
			// AnimationPlayer.Play("logo");
			// await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
			AnimationPlayer.Play("open");
			var openCompletion = await ToSignal(AnimationPlayer, AnimationPlayer.SignalName.AnimationFinished);
			if (cpuOpen != null && (!BaseTitleCpuAnimationFinished(openCompletion, "open") || !IsBaseTitleCpuOpenCurrent(cpuOpen, true))) return;
			_engine.SoundMgr.PlayBgm(31);
		}

		_engine.ReplayMode = 0;
	}

	public void StartSpecialScript(string script)
	{
		if (!NativeSpecial || script is not ("4000" or "6001" or "6101" or
			"5400" or "5000" or "5300" or "5200" or "5100" or "7300" or "7000" or "7100" or "7200")) return;
		StartOrdinaryStory(script, special: true);
	}

	// Called every frame. 'delta' is the elapsed time since the previous frame.
	// public override void _Process(double delta)
	// {
	// }
	public override void _GuiInput(InputEvent @event)
	{
		if (_starting) return;

		if (@event is InputEventMouseButton && (@event as InputEventMouseButton).ButtonIndex == MouseButton.Left && @event.IsPressed())
		{
			if (AnimationPlayer.CurrentAnimation != "close")
			{
				AnimationPlayer.Advance(AnimationPlayer.CurrentAnimation.Length);
			}

		}

	}
}
