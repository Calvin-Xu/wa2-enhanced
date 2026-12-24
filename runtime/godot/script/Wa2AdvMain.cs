// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese WA2 compatibility; see ../UPSTREAM.json and ../NOTICE.
using Godot;
using System;
//对话框状态
public partial class Wa2AdvMain : Control
{

	// public bool NovelMode = false;
	[Export]
	public Wa2Button BackLogButton;
	[Export]
	public TextureRect IsReadTexture;
	[Export]
	public TextureRect AutoModeTexture;
	[Export]
	public TextureRect SkipModeTexture;
	[Export]
	public Wa2Button SaveButton;
	[Export]
	public Wa2Button LoadButton;
	[Export]
	public Wa2Button OptionButton;
	[Export]
	public Wa2Button AutoButton;
	[Export]
	public Wa2Button SkipButton;
	[Export]
	public Wa2Button OffButton;
	[Export]
	public VBoxContainer SelectMessageContainer;
	[Export]
	public Wa2Label NameLabel;
	[Export]
	public Wa2Label TextLabel;
	[Export]
	public AnimatedSprite2D WaitSprite;
	[Export]
	public TextureRect Window;
	[Export]
	public Control MessageBox;
	[Export]
	public ColorRect Mask;
	public int PageAnime = 2;
	public bool WaitKey;
	public long WaitMarkerTicks { get; private set; }
	private bool waitMarkersReady;
	// Both measured page ANI programs have 120 one-tick images. They are
	// created together and advance even while hidden. A shared logical age
	// therefore selects their independent images without restarting on a
	// page-type switch. Physical clock pacing remains a separate contract.
	public void InitializeWaitMarkers()
	{
		var frames = new SpriteFrames();
		frames.ClearAll();
		for (int page = 1; page <= 2; page++)
		{
			var data = BmpAnimationData.Parse(Wa2Resource.LoadFileBuffer($"page_0{page}.ani"));
			if (data.Frames.Count != 120) throw new System.IO.InvalidDataException("Unsupported wait-marker cycle");
			var atlas = GD.Load<Texture2D>("res://assets/grp/" + System.IO.Path.ChangeExtension(data.TexturePath, "wa2tex"));
			if (atlas == null) throw new System.IO.InvalidDataException("Wait-marker atlas unavailable");
			string animation = "page" + page;
			frames.AddAnimation(animation);frames.SetAnimationLoop(animation, true);frames.SetAnimationSpeed(animation, 60);
			for (int i = 0; i < data.Frames.Count; i++)
			{
				var info = data.Frames[i];
				if (info.DurationFrame != 1 || info.TextureIdx != i)
					throw new System.IO.InvalidDataException("Unsupported wait-marker program");
				var rect = data.Rectangles[info.TextureIdx];
				if (rect.End.X > atlas.GetWidth() || rect.End.Y > atlas.GetHeight())
					throw new System.IO.InvalidDataException("Wait-marker atlas bounds");
				// Preserve the original blank page-1 image as a real clock step.
				frames.AddFrame(animation, rect.Size == Vector2.Zero ? null : new AtlasTexture { Atlas = atlas, Region = rect });
			}
		}
		WaitSprite.SpriteFrames = frames;WaitSprite.SpeedScale = 0;
		waitMarkersReady = true;ResetWaitMarkerClock();
	}
	public void ResetWaitMarkerClock()
	{
		WaitMarkerTicks = 0;PresentWaitMarker();
	}
	public void AdvanceWaitMarker()
	{
		if (!waitMarkersReady) return;
		WaitMarkerTicks++;PresentWaitMarker();
	}
	private void PresentWaitMarker()
	{
		if (!waitMarkersReady) return;
		WaitSprite.Play(WaitKey ? "page1" : "page2");
		WaitSprite.SetFrameAndProgress((int)(Math.Max(0, WaitMarkerTicks - 1) % 120), 0);
	}
	public override void _PhysicsProcess(double delta) => AdvanceWaitMarker();
	// [Export]
	// public Control DebugUi;
	// 	[Export]
	// public bool Debug;
	private Wa2EngineMain _engine;
    private Wa2Script _choiceOwner;
    public void BindChoice(Wa2Script owner) => _choiceOwner=owner;
	public string OriginText = "";
	public string CurName = "";
	public int TextProgress = 0;
	public int ParseMode = 2;
	public enum AdvState
	{
		PARSE_TEXT = 0,
		FADE_IN = 1,
		FADE_OUT = 2,
		WAIT_CLICK = 3,
		END = 4,
		NONE = 5,
		HIDE = 6
	}
	public AdvState State = AdvState.END;
	private TextureButton[] commandButtons = Array.Empty<TextureButton>();
	private TextureRect commandStrip;
	private Texture2D[] commandNormal = Array.Empty<Texture2D>();
	private Texture2D[] commandHover = Array.Empty<Texture2D>();
	private Texture2D[] commandPressed = Array.Empty<Texture2D>();
	private TextureRect commandHint;
	private AtlasTexture commandHintAtlas;
	private Control quickPreview;
	private TextureRect quickPreviewPanel;
	private AtlasTexture quickPreviewPanelAtlas;
	private TextureRect quickPreviewHeader;
	private AtlasTexture quickPreviewHeaderAtlas;
	private TextureRect quickPreviewImage;
	private Texture2D retainedQuickPreviewTexture;
	private string retainedQuickPreviewPixelsHash;
	private OriginalQuickDate quickPreviewDate;
	private Wa2Label quickPreviewSentence;
	private int previewCommand = -1;
	private Window commandPointerWindow;
	private Vector2 commandPointerPosition;
	private bool commandPointerKnown;
	// Original zero-initialized toolbar counter; UI ownership changes freeze it.
	private int commandFadeStep;
	// Hint and quick-preview counters are separate from the strip. The hint
	// resets after presentation on a hover change; quick data resets before it.
	private int commandHintStep, commandHintDrawStep, quickPreviewStep;
	private int commandPreviousHover = -1, commandOverlayHover = -1;
	public override void _Ready()
	{
		EnhancedLookup.Register(TextLabel);
		commandPointerWindow = GetWindow();
		commandPointerWindow.MouseExited += ClearCommandPointer;
		commandPointerWindow.SizeChanged += ClearCommandPointer;
	}
	public override void _ExitTree()
	{
		if (GodotObject.IsInstanceValid(commandPointerWindow))
		{
			commandPointerWindow.MouseExited -= ClearCommandPointer;
			commandPointerWindow.SizeChanged -= ClearCommandPointer;
		}
		commandPointerKnown = false;commandPointerWindow = null;
	}
	private void ClearCommandPointer()
	{
		commandPointerKnown = false;
		commandHint?.Hide();quickPreview?.Hide();previewCommand = -1;
	}
	public override void _Input(InputEvent input)
	{
        if (EnhancedLookup.GameplayBlocked) return;
		if (TryOpenHistory(input)) return;
		if (input is not InputEventMouseMotion && input is not InputEventMouseButton) return;
		var mouse = (InputEventMouse)input;
		if (commandPointerWindow == null || mouse.WindowId != commandPointerWindow.GetWindowId()) return;
		// Event coordinates already belong to this viewport. Polling the OS
		// pointer can disagree with an otherwise normally delivered mouse event.
		if (!float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
		commandPointerPosition = mouse.Position;commandPointerKnown = true;
	}
	private bool TryOpenHistory(InputEvent input)
	{
		bool older = input is InputEventMouseButton wheel && wheel.Pressed && wheel.ButtonIndex == MouseButton.WheelUp ||
			input is InputEventKey key && key.Pressed && !key.Echo && key.Keycode == Key.Pageup;
		if (!older || commandPointerWindow == null ||
			((InputEventFromWindow)input).WindowId != commandPointerWindow.GetWindowId() ||
			!OwnsCommandToolbar() || State != AdvState.WAIT_CLICK || _engine.ScreenFade.Active ||
			_engine.WaitTimer.IsActive() || _engine.HasSceneAnimation || _engine.Backlogs.Count < 2) return false;
		// Exact Base ordinary handler 0x4118c1 reaches the toolbar-history path
		// for older-page input, with history count >= 2. Native SetMessageEx
		// appends the current message before showing it. Opening is deliberately
		// restricted to this settled native boundary; original repeat cadence,
		// blocked-mode equivalence and Special physical input remain unmeasured.
		// Consume before changing UI ownership so this same event cannot also
		// scroll the newly opened page or activate the dialogue beneath it.
		GetViewport().SetInputAsHandled();
		OnBackLogButtonDown();
		return true;
	}
	private bool TryCommandPointer(Control target, out Vector2 local)
	{
		local = Vector2.Zero;
		if (!commandPointerKnown || !target.IsInsideTree() || target.GetViewport() != GetViewport()) return false;
		var transform = target.GetGlobalTransformWithCanvas();
		float determinant = transform.Determinant();
		if (!float.IsFinite(determinant) || determinant == 0) return false;
		local = transform.AffineInverse() * commandPointerPosition;
		return float.IsFinite(local.X) && float.IsFinite(local.Y);
	}
	private static AtlasTexture CommandCell(Texture2D atlas, Rect2 region) =>
		new AtlasTexture { Atlas = atlas, Region = region, FilterClip = true };
	private static TextureRect CommandImage(string name, Texture2D texture, Vector2 position, Vector2 size) =>
		new TextureRect { Name = name, Texture = texture, Position = position, Size = size,
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
	private void ConfigureCommandToolbar()
	{
		// Original 1280x720 scene descriptors 0x40f..0x417. The scaffold's
		// 48px stretched buttons and save/options ordering differ from both
		// the supplied 40px atlas cells and the measured original bounds.
		var parent = GetNode<Control>("HBoxContainer");
		if (IsReadTexture.Texture is not AtlasTexture statusAtlas)
			throw new System.IO.InvalidDataException("Dialogue status atlas unavailable");
		// Live original scene 0x418 stretches this supplied 120x48 cell
		// across the bottom 48 pixels, one draw order below the icons.
		commandStrip = new TextureRect { Name = "CommandStrip",
			Texture = new AtlasTexture { Atlas = statusAtlas.Atlas, Region = new Rect2(208, 104, 120, 48), FilterClip = true },
			Position = new Vector2(0, 672), Size = new Vector2(1280, 48),
			ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
			StretchMode = TextureRect.StretchModeEnum.Scale, MouseFilter = MouseFilterEnum.Ignore };
		AddChild(commandStrip);MoveChild(commandStrip, parent.GetIndex());
		parent.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
		parent.Position = Vector2.Zero;parent.Size = new Vector2(1280, 720);
		string[] names = { "QSave", "QLoad", "Option", "Save", "Load", "Back", "Auto", "Skip", "Off" };
		int[] positions = { 808, 848, 928, 968, 1008, 1048, 1088, 1128, 1168 };
		commandButtons = new TextureButton[names.Length];
		commandNormal = new Texture2D[names.Length];
		commandHover = new Texture2D[names.Length];
		commandPressed = new Texture2D[names.Length];
		for (int i = 0; i < names.Length; i++)
		{
			var button = parent.GetNode<TextureButton>(names[i]);commandButtons[i] = button;
			if (button.TextureNormal is not AtlasTexture icon)
				throw new System.IO.InvalidDataException("Command icon atlas unavailable");
			// These three supplied rows are shared by the Japanese Base and
			// Special archives. Their state mapping is a source-backed candidate;
			// settled original hover/press timing remains a separate comparison.
			commandNormal[i] = CommandCell(icon.Atlas, new Rect2(i * 40, 0, 40, 40));
			commandHover[i] = CommandCell(icon.Atlas, new Rect2(i * 40, 40, 40, 40));
			commandPressed[i] = CommandCell(icon.Atlas, new Rect2(i * 40, 80, 40, 40));
			button.TextureNormal = commandNormal[i];
			button.TextureHover = commandHover[i];
			button.TexturePressed = commandPressed[i];
			button.TextureDisabled = commandNormal[i];
			// The scaffold's normal-texture focus overlay would cover its new
			// hover/pressed image. No original keyboard-focus art is inferred.
			button.TextureFocused = null;
			button.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
			button.CustomMinimumSize = new Vector2(40, 40);
			button.IgnoreTextureSize = true;button.StretchMode = TextureButton.StretchModeEnum.Scale;
			button.Position = new Vector2(positions[i], 680);button.Size = new Vector2(40, 40);
		}
		SyncQuickCommandAvailability();
		commandButtons[0].ButtonDown += OnQuickSaveButtonDown;
		commandButtons[1].ButtonDown += OnQuickLoadButtonDown;
		var status = GetNode<Control>("HBoxContainer2");
		status.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
		status.Position = Vector2.Zero;status.Size = new Vector2(1280, 720);
		// This is a display-only layer above the command buttons. Its full
		// viewport bounds must not intercept clicks intended for those buttons.
		status.MouseFilter = MouseFilterEnum.Ignore;
		TextureRect[] indicators = { IsReadTexture, AutoModeTexture, SkipModeTexture };
		for (int i = 0; i < indicators.Length; i++)
		{
			var indicator = indicators[i];
			indicator.MouseFilter = MouseFilterEnum.Ignore;
			if (indicator.Texture is not AtlasTexture atlas)
				throw new System.IO.InvalidDataException("Dialogue status atlas unavailable");
			indicator.Texture = new AtlasTexture { Atlas = atlas.Atlas, Region = new Rect2(208 + 40 * i, 64, 40, 40) };
			indicator.SetAnchorsPreset(Control.LayoutPreset.TopLeft);
			indicator.CustomMinimumSize = new Vector2(40, 40);
			indicator.Position = new Vector2(72 + 40 * i, 680);indicator.Size = new Vector2(40, 40);
		}
		// Original label/panel pixels stay in the installed source atlas. All
		// overlays ignore the mouse, so they cannot steal a command or advance.
		commandHintAtlas = CommandCell(statusAtlas.Atlas, new Rect2(0, 0, 208, 16));
		commandHint = CommandImage("CommandHint", commandHintAtlas, new Vector2(944, 664), new Vector2(208, 16));
		AddChild(commandHint);commandHint.Hide();
		quickPreview = new Control { Name = "QuickPreview", MouseFilter = MouseFilterEnum.Ignore };
		quickPreview.Position = new Vector2(480, 664);quickPreview.Size = new Vector2(320, 56);
		quickPreviewPanelAtlas = CommandCell(statusAtlas.Atlas, new Rect2(0, 176, 320, 56));
		quickPreviewPanel = CommandImage("Panel", quickPreviewPanelAtlas, Vector2.Zero, new Vector2(320, 56));
		quickPreview.AddChild(quickPreviewPanel);
		quickPreviewHeaderAtlas = CommandCell(statusAtlas.Atlas, new Rect2(208, 0, 88, 32));
		quickPreviewHeader = CommandImage("Header", quickPreviewHeaderAtlas, new Vector2(8, -16), new Vector2(88, 32));
		quickPreviewImage = CommandImage("Thumbnail", null, new Vector2(24, 6), new Vector2(64, 36));
		quickPreview.AddChild(quickPreviewImage);
		quickPreviewDate = new OriginalQuickDate { Name = "SavedDate", Position = new Vector2(96, 8),
			TextureFilter = CanvasItem.TextureFilterEnum.Linear };
		quickPreview.AddChild(quickPreviewDate);
		// Original descriptor51, identical to the picker summary caller. The
		// separate native glyph compensation places scene570,684 at574,688.
		quickPreviewSentence = new Wa2Label { Name = "FirstSentence", Visible = false,
			Position = new Vector2(94, 24), ParserOrigin = Vector2I.Zero,
			FontSize = 28, DescriptorFontSize = 28, BodySourceSize = 34, Rect1Size = 40,
			MaxChars = 22, MaxLines = 1, LineSpacing = 0, ParagraphSpacing = 0,
			Shadow = false, Color = Colors.White, Segment = -1,
			TextureFilter = CanvasItem.TextureFilterEnum.Linear };
		quickPreview.AddChild(quickPreviewSentence);
		// The header arrow overlaps the thumbnail. Keep it in the foreground
		// within this preview, without raising it above unrelated modal UI.
		quickPreview.AddChild(quickPreviewHeader);
		AddChild(quickPreview);quickPreview.Hide();
		// Dedicated visibility bit: ordinary rendering keeps these branches;
		// the independent screenshot viewport excludes them without a hide frame.
		foreach (var control in new CanvasItem[] { parent, status, commandStrip, commandHint, quickPreview })
			EnhancedScreenshot.Exclude(control);
		// These exact cells already have durable offline artwork. Ask for
		// cache-only residency while the dialogue toolbar is still hidden;
		// visible normals come first, followed by its less common states.
		foreach (var texture in commandNormal) EnhancedArtwork.PrewarmUi(texture);
		EnhancedArtwork.PrewarmUi(commandStrip.Texture);
		foreach (var indicator in indicators) EnhancedArtwork.PrewarmUi(indicator.Texture);
		foreach (var texture in commandHover) EnhancedArtwork.PrewarmUi(texture);
		foreach (var texture in commandPressed) EnhancedArtwork.PrewarmUi(texture);
		for (int row = 0; row < 11; row++)
		{
			using var cell = CommandCell(statusAtlas.Atlas, new Rect2(0, row * 16, 208, 16));
			EnhancedArtwork.PrewarmUi(cell);
		}
		for (int row = 0; row < 2; row++)
		{
			using var header = CommandCell(statusAtlas.Atlas, new Rect2(208, row * 32, 88, 32));
			using var panel = CommandCell(statusAtlas.Atlas, new Rect2(0, 176 + row * 56, 320, 56));
			EnhancedArtwork.PrewarmUi(header); EnhancedArtwork.PrewarmUi(panel);
		}
		// The save service exists before this hidden toolbar is configured.
		// Read only its display prefix now, so an unchanged personal preview
		// can reuse a saved upscale before the first QSave/QLoad hover.
		RefreshQuickPreview();
	}
	private bool OwnsCommandToolbar() => _engine != null && IsVisibleInTree() && Modulate.A > 0 &&
		State != AdvState.HIDE && _engine.State == Wa2EngineMain.GameState.GAME &&
		_engine.Script != null && !_engine.IsMoviePending &&
		_engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this;
	private bool QuickCommandVisible(TextureButton normalButton) => _engine != null &&
		!_engine.DemoMode && _engine.ReplayMode == 0 && normalButton != null && normalButton.Visible;
	private bool QuickCommandAvailable(TextureButton normalButton) => QuickCommandVisible(normalButton) &&
		normalButton.IsVisibleInTree() && !normalButton.Disabled;
	private void SyncQuickCommandAvailability()
	{
		if (commandButtons.Length < 2) return;
		// Quick actions follow their corresponding ordinary command's local
		// visibility and disabled state. This closes a preexisting native mode
		// bypass; it does not claim original quick-button parity in these modes.
		commandButtons[0].Visible = QuickCommandVisible(SaveButton);
		commandButtons[1].Visible = QuickCommandVisible(LoadButton);
		commandButtons[0].Disabled = SaveButton.Disabled;
		commandButtons[1].Disabled = LoadButton.Disabled;
		if ((previewCommand == 0 && !QuickCommandAvailable(SaveButton)) ||
			(previewCommand == 1 && !QuickCommandAvailable(LoadButton)))
		{
			commandHint?.Hide();quickPreview?.Hide();previewCommand = -1;
		}
	}
	private bool CommandAvailable(int index)
	{
		if (commandButtons[index].Disabled || !commandButtons[index].IsVisibleInTree()) return false;
		bool settled = State == AdvState.WAIT_CLICK || SelectMessageContainer.Visible;
		return index switch
		{
			0 or 1 => QuickCommandAvailable(index == 0 ? SaveButton : LoadButton) &&
				!_engine.ScreenFade.Active && !_engine.WaitTimer.IsActive() &&
				!_engine.HasSceneAnimation && (settled || State == AdvState.PARSE_TEXT),
			2 => !_engine.ScreenFade.Active,
			3 or 4 => !_engine.ScreenFade.Active && settled && !_engine.WaitTimer.IsActive(),
			5 => _engine.Backlogs.Count > 0,
			7 => TrialSkip.Enabled || _engine.HasReadMessage || _engine.Prefs.GetConfig("msg_cut_optin") != 0,
			8 => State == AdvState.WAIT_CLICK,
			_ => true
		};
	}
	private void StepCommandToolbarFade()
	{
		// Original Base 0x411332 / Special 0x410c87: one integer step per
		// normal reveal/WAIT update, not per render frame or elapsed-time tween.
		// Keep the existing event-pointer and foreground UI ownership guards.
		if (commandStrip == null || !OwnsCommandToolbar() ||
			(State != AdvState.PARSE_TEXT && State != AdvState.WAIT_CLICK)) return;
		bool overStrip = TryCommandPointer(this, out Vector2 mouse) &&
			new Rect2(0, 664, 1280, 56).HasPoint(mouse);
		commandFadeStep = Math.Clamp(commandFadeStep + (overStrip ? 1 : -1), 0, 16);
	}
	private float CommandToolbarAlpha()
	{
		int idle = Math.Clamp(_engine.Prefs.GetConfig("win_alpha_command"), 0, 255);
		// Both original integer setters clamp the full-hover target256 to255.
		int alpha = (16 - commandFadeStep) * idle / 16 + 16 * commandFadeStep;
		return Math.Clamp(alpha, 0, 255) / 255f;
	}
	private int FindCommandHover()
	{
		if (!OwnsCommandToolbar()) return -1;
		for (int i = 0; i < commandButtons.Length; i++)
			if (CommandAvailable(i) && TryCommandPointer(commandButtons[i], out Vector2 local) &&
				new Rect2(Vector2.Zero, commandButtons[i].Size).HasPoint(local)) return i;
		return -1;
	}
	private void StepCommandOverlays()
	{
		if (commandHint == null || !OwnsCommandToolbar() ||
			(State != AdvState.PARSE_TEXT && State != AdvState.WAIT_CLICK)) return;
		int hovered = FindCommandHover();
		commandHintDrawStep = 0;
		if (hovered >= 0)
		{
			commandHintStep = Math.Min(commandHintStep + 1, 16);
			commandHintDrawStep = commandHintStep;
		}
		if (hovered is 0 or 1)
		{
			if (hovered != commandPreviousHover) quickPreviewStep = 0;
			quickPreviewStep = Math.Min(quickPreviewStep + 1, 16);
		}
		else quickPreviewStep = Math.Max(quickPreviewStep - 1, 0);
		// Both original common tails update previous hover after this late reset.
		if (hovered != commandPreviousHover) commandHintStep = 0;
		commandPreviousHover = hovered;commandOverlayHover = hovered;
	}
	public override void _Process(double delta) => UpdateCommandToolbarPresentation();
	private void UpdateCommandToolbarPresentation()
	{
		if (_engine == null || commandStrip == null) return;
		SyncQuickCommandAvailability();
		bool owns = OwnsCommandToolbar();
		// Rendering and preference refresh present the retained logical level;
		// neither path advances its counter or writes the saved preference.
		float alpha = CommandToolbarAlpha();
		commandStrip.SelfModulate = new Color(1, 1, 1, alpha);
		int hovered = FindCommandHover();
		for (int i = 0; i < commandButtons.Length; i++)
		{
			var button = commandButtons[i];
			bool available = owns && CommandAvailable(i);
			button.TextureHover = available ? commandHover[i] : commandNormal[i];
			button.TexturePressed = available ? commandPressed[i] : commandNormal[i];
			button.SelfModulate = new Color(1, 1, 1, alpha);
		}
		if (hovered < 0 || hovered != commandOverlayHover)
		{
			commandHint.Hide();quickPreview.Hide();previewCommand = -1;return;
		}
		int label = hovered switch
		{
			6 => _engine.AutoMode ? 7 : 6,
			7 => _engine.SkipMode ? 9 : 8,
			8 => 10,
			_ => hovered
		};
		commandHintAtlas.Region = new Rect2(0, label * 16, 208, 16);
		int hintRemaining = 16 - commandHintDrawStep;
		commandHint.Position = new Vector2(4 * (250 - hintRemaining * hintRemaining / 16), 664);
		commandHint.SelfModulate = new Color(1, 1, 1, Math.Min(16 * commandHintDrawStep, 255) / 255f);
		commandHint.Show();
		if (hovered > 1) { quickPreview.Hide();previewCommand = -1;return; }
		if (previewCommand != hovered)
		{
			previewCommand = hovered;RefreshQuickPreview();
		}
		quickPreviewHeaderAtlas.Region = new Rect2(208, hovered * 32, 88, 32);
		int bodyOffset = 2 * (16 - quickPreviewStep);
		quickPreviewPanel.Position = new Vector2(0, bodyOffset);
		quickPreviewDate.Position = new Vector2(96, 8 + bodyOffset);
		quickPreviewSentence.Position = new Vector2(94, 24 + bodyOffset);
		quickPreviewImage.Position = new Vector2(24, 6 + bodyOffset);
		quickPreviewHeader.Position = new Vector2(8, -16 - bodyOffset);
		quickPreview.Modulate = new Color(1, 1, 1, Math.Min(16 * quickPreviewStep, 255) / 255f);
		quickPreview.Show();
	}
	private void RefreshQuickPreview()
	{
		quickPreviewPanelAtlas.Region = new Rect2(0, 176, 320, 56);
		quickPreviewImage.Texture = null;quickPreviewImage.Hide();quickPreviewDate.Hide();
		quickPreviewSentence.Clear();quickPreviewSentence.Hide();
		// Display-only prefix read. It neither validates nor applies a load,
		// creates a save, changes a newest-slot marker, or updates preferences.
		try
		{
			if (!_engine.GameSav.HasQuickSave) return;
			using var file = FileAccess.Open(_engine.GameSav.QuickPath, FileAccess.ModeFlags.Read);
			if (file == null || file.GetLength() < 0x1B438 || file.GetLength() > 64 * 1024 * 1024) return;
			int year = (int)file.Get32(), month = (int)file.Get32();file.Get32();
			int day = (int)file.Get32(), hour = (int)file.Get32(), minute = (int)file.Get32();
			int second = (int)file.Get32(), millisecond = (int)file.Get32();
			var date = new DateTime(year, month, day, hour, minute, second, millisecond);
			byte[] pixels = file.GetBuffer(256 * 144 * 3);
			if (pixels.Length != 256 * 144 * 3) return;
			string pixelsHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(pixels));
			if (!GodotObject.IsInstanceValid(retainedQuickPreviewTexture) || retainedQuickPreviewPixelsHash != pixelsHash)
			{
				using var image = Image.CreateFromData(256, 144, false, Image.Format.Rgb8, pixels);
				retainedQuickPreviewTexture = EnhancedArtwork.PreparePreview(image, ImageTexture.CreateFromImage(image), prewarm: true);
				retainedQuickPreviewPixelsHash = pixelsHash;
			}
			quickPreviewImage.Texture = retainedQuickPreviewTexture;
			quickPreviewPanelAtlas.Region = new Rect2(0, 232, 320, 56);
			quickPreviewImage.Show();
			// Optional display layers cannot change quick-action availability or
			// the actual load's complete-file validation. Native offsets differ
			// from the original header; reuse the native picker's bounded adapter.
			try { quickPreviewDate.SetDate(date);quickPreviewDate.Show(); }
			catch (Exception) { quickPreviewDate.Hide(); }
			try
			{
				file.Seek(32 + 256 * 144 * 3 + 8 + 16);
				byte[] field = file.GetBuffer(1024);
				if (LoadSaveMenu.TryQuickSummary(field, out var summary))
				{
					quickPreviewSentence.SetEncodedText(summary);quickPreviewSentence.Show();
				}
			}
			catch (Exception) { quickPreviewSentence.Clear();quickPreviewSentence.Hide(); }
		}
		catch (Exception)
		{
			// An unavailable/corrupt preview must not interrupt gameplay. The
			// actual load retains its independent complete-file validation.
			quickPreviewImage.Texture = null;quickPreviewImage.Hide();quickPreviewDate.Hide();
			quickPreviewSentence.Clear();quickPreviewSentence.Hide();
		}
	}
	public void UpdateWindowAlpha()
	{
		UpdateCommandToolbarPresentation();
		if (_engine.BgInfo.Type == 1)
		{
			SetWindowAlpha(_engine.Prefs.GetConfig("win_alpha_vis"));
		}
		else
		{
			if (_engine.NovelMode)
			{
				Mask.SelfModulate = new Color(1, 1, 1, Math.Clamp(_engine.Prefs.GetConfig("win_alpha_novel"), 0, 255) / 255f);
			}
			else
			{
				SetWindowAlpha(_engine.Prefs.GetConfig("win_alpha"));
			}
		}
	}
	// public bool Active;
	public void SetNovelMode(bool flag)
	{
		_engine.NovelMode = flag;
        // Live original descriptors: dialogue 28x4, novel 40x15, with
        // the same 28-pixel font and 14-pixel paragraph spacing.
        TextLabel.FontSize = 28;
        TextLabel.DescriptorFontSize = 28;
        TextLabel.ParagraphSpacing = 14;
        TextLabel.LineSpacing = 0;
        TextLabel.MaxLines = flag ? 15 : 4;
		if (flag)
		{
			MessageBox.Hide();
			TextLabel.Position = new Vector2(79, 44);
			Mask.Show();
			TextLabel.MaxChars = 40;
		}
		else
		{
			MessageBox.Show();
			Mask.Hide();
			TextLabel.FontSize = 28;
			TextLabel.MaxChars = 28;
			// WA2 research: measured normal-dialogue placement, IC/Special reference crops.
            TextLabel.Position = new Vector2(278, 554);
            NameLabel.Position = new Vector2(278, 512);
            NameLabel.LineSpacing = 2; // measured normal-name crop, separate from body layout
            // Live original descriptor 0/1 colors at IC 1001:0 and Special
            // 6001:0; packed original BGR is decoded to RGB here.
            TextLabel.ShadowColor = new Color(33 / 255f, 46 / 255f, 56 / 255f, 1);
            NameLabel.ShadowColor = Colors.Black;
		}
	}
	public void Init(Wa2EngineMain e)
	{
		_engine = e;
		ConfigureCommandToolbar();
		// The original novel solid mask retains fixed-function alpha state.
		// Six live settings and both original draw paths support this curve;
		// apply it only to this mask, after its animated modulation.
		Mask.Material = new ShaderMaterial { Shader = new Shader { Code =
			"shader_type canvas_item; render_mode unshaded; void fragment() { COLOR.a *= COLOR.a; }" } };
		Visible = false;
		WaitSprite.Hide();
		InitializeWaitMarkers();
		Modulate = new Color(1, 1, 1, 0);
		LoadButton.ButtonDown += OnLoadButtonDown;
		SaveButton.ButtonDown += OnSaveButtonDown;
		AutoButton.ButtonDown += OnAutoButtonDown;
		SkipButton.ButtonDown += OnSkipButtonDown;
		OffButton.ButtonDown += OnOffButtonDown;
		OptionButton.ButtonDown += OnOptionButtonDown;
		BackLogButton.ButtonDown += OnBackLogButtonDown;
		for (int i = 0; i < SelectMessageContainer.GetChildCount(); i++)
		{
			int idx = i;
			SelectMessageContainer.GetChild<SelectMessage>(i).ButtonDown += () => OnSelectMessageButtonDown(idx);
		}
	}
	public void OnOptionButtonDown()
	{
        if (_engine.ScreenFade.Active) return;
        // In both originals a click on Options during reveal belongs to the
        // dialogue first. It completes the current text; a later click opens
        // the menu. Do not create a menu-owned partial reveal on this path.
        if (State == AdvState.PARSE_TEXT && _engine.UiMgr.UiQueue.Count > 0 &&
            _engine.UiMgr.UiQueue.Peek() == this)
        {
            _engine.ClickAdv(true);
            return;
        }
        if (_engine.AutoMode) _engine.InputHost.Data.Policy.auto_counter = 0;
		_engine.UiMgr.OpenOptionsMenu();
	}
	public void OnAutoButtonDown()
	{
		_engine.AutoMode = !_engine.AutoMode;
		if (_engine.AutoMode)
		{
			_engine.StopSkip();
			_engine.AutoModeStart();
		}
        else _engine.StopAutoMode();
	}
	public void OnBackLogButtonDown()
	{
		if (_engine.Backlogs.Count <= 0)
		{
			return;
		}
		if (_engine.NovelMode)
		{
			_engine.UiMgr.OpenNovelBackLog();
		}
		else
		{
			_engine.UiMgr.OpenBackLog();
		}

	}
	public void OnSkipButtonDown()
	{
		_engine.AutoTimer.DeActive();
		if (!TrialSkip.Enabled && !_engine.HasReadMessage && _engine.Prefs.GetConfig("msg_cut_optin") == 0)
		{
			_engine.SkipMode = false;
		}
		else
		{
			_engine.SkipMode = !_engine.SkipMode;
		}
	}
	public void OnSelectMessageButtonDown(int idx)
	{

		for (int i = 0; i < SelectMessageContainer.GetChildCount(); i++)
		{
			SelectMessageContainer.GetChild<SelectMessage>(i).Hide();
		}
        if(_choiceOwner==null)throw new InvalidOperationException("Choice has no owning invocation");
        CoreCommands.CompleteChoice(_choiceOwner,idx);
        _choiceOwner=null;
		_engine.WirtSysFlag(_engine.SelectIdx, (1 << idx) | _engine.ReadSysFlag(_engine.SelectIdx));
		_engine.SelectItems.Clear();
		SelectMessageContainer.Hide();
		State = AdvState.END;
	}

	public void OnOffButtonDown()
	{
		if (State == AdvState.WAIT_CLICK)
		{
			HideAdv();
		}

	}
	public void HideAdv()
	{
		State = AdvState.HIDE;
		_engine.StopSkip();
		_engine.StopAutoMode();
		_engine.AdvMain.Hide();
	}
	public void ClearText()
	{
		TextLabel.SetText("");
		NameLabel.SetText("");
		TextProgress = 0;
		TextLabel.Segment = 0;
	}
	public void SetDemoMode(bool b)
	{
		if (b)
		{
			LoadButton.Visible = false;
			SaveButton.Visible = false;
			AutoButton.Visible = false;
			OffButton.Visible = false;
			BackLogButton.Visible = false;
			OptionButton.Visible = false;
		}
		else
		{
			if (_engine.ReplayMode == 0)
			{
				LoadButton.Visible = true;
				SaveButton.Visible = true;
			}

			AutoButton.Visible = true;
			OffButton.Visible = true;
			BackLogButton.Visible = true;
			OptionButton.Visible = true;

		}
		SyncQuickCommandAvailability();
	}

	public void Update(bool scheduled = false)
	{
		if (scheduled) StepCommandToolbarFade();
		if (scheduled) StepCommandOverlays();
        bool automatic = scheduled && !EnhancedLookup.GameplayBlocked && _engine.AutoMode && !_engine.DemoMode && Visible &&
            _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this &&
            !SelectMessageContainer.Visible;
        bool autoPoll = false;
        var autoState = _engine.InputHost.Data.Policy;
        if (automatic && (State == AdvState.PARSE_TEXT || State == AdvState.WAIT_CLICK))
        {
            autoState.auto_enabled = 1;
            autoState.auto_limit = (int)_engine.Prefs.GetConfig("auto_max");
            autoPoll = CoreDialogueAuto.Poll(autoState);
        }
		if (State == AdvState.WAIT_CLICK && !SelectMessageContainer.Visible && !_engine.CanSkip() && !_engine.AutoMode && !_engine.DemoMode)
		{
			WaitSprite.Show();
		}
		else
		{
			WaitSprite.Hide();
		}
		switch (State)
		{
			case AdvState.PARSE_TEXT:
				TextParseResult r;
				int magWait = _engine.Prefs.GetMsgWait();
				if (_engine.CanSkip() || _engine.ClickedInWait || magWait == 0)
				{
					TextProgress += 9999;
					r = TextLabel.SubmitProgress(TextProgress);
				}
				else
				{
					if (_engine.DemoMode)
					{
						TextProgress += 2;
					}
					else
					{
						TextProgress += magWait;
						// GD.Print(TextProgress);
					}
					r = TextLabel.SubmitProgress(TextProgress);
				}
				if (r.ParseEnd)
				{
					if (r.WaitKey)
					{
						TextLabel.Segment++;
						TextProgress = 0;
						State = AdvState.WAIT_CLICK;
						WaitKey = true;

					}
					else if (ParseMode == 2)
					{
						TextLabel.Segment++;
						TextProgress = 0;
						State = AdvState.WAIT_CLICK;

						WaitKey = false;
					}
					else if (ParseMode == 1)
					{
						TextLabel.Segment++;
						TextProgress = 0;
						State = AdvState.END;
						WaitKey = false;
					}
					if (_engine.Backlogs.Count > 0)
					{
						_engine.Backlogs[^1].Segment = Math.Max(0, TextLabel.Segment - 1);
					}
				}

				break;
			case AdvState.FADE_IN:
				break;
			case AdvState.FADE_OUT:
				break;
			case AdvState.WAIT_CLICK:
				r = TextLabel.UpdateWaiting();
				WaitSprite.Position = TextLabel.Position + r.EndPosition;
				PresentWaitMarker();
                if (automatic)
                {
                    // Finished/stop releases the stream; a duration estimate
                    // is insufficient for the actual channel-lifetime gate.
                    bool voiceReady = _engine.Prefs.GetConfig("voice") != 1 ||
                        _engine.SoundMgr.GetVoicePlayer(0).Stream == null;
                    // Expiry consumes the counter even if animation still
                    // prevents the subsequent dialogue-state transition.
                    if (CoreDialogueAuto.ConsumeReady(autoState, autoPoll, voiceReady) && !_engine.HasSceneAnimation)
                        State = WaitKey ? AdvState.PARSE_TEXT : AdvState.END;
                }
				break;
			case AdvState.END:

				break;
			case AdvState.HIDE:
				break;
		}

		AutoModeTexture.Visible = _engine.AutoMode;
		SkipModeTexture.Visible = _engine.SkipMode;
		IsReadTexture.Visible = _engine.HasReadMessage;
	}
	public void Clear()
	{
		ClearText();
		// TextLabel.Segment = 0;
		Modulate = new Color(1, 1, 1, 0);
	}
	public void AdvShow(bool fade = true)
	{

		if (!Visible || Modulate.A < 1)
		{
			// TextLabel.Clear();
			if (fade)
			{
				AdvFade(0.2f, true);
			}
			else
			{
				Visible = true;
				Modulate = new Color(1, 1, 1, 1);
				State = AdvState.WAIT_CLICK;
			}
		}
		else
		{
			State = AdvState.PARSE_TEXT;
			NameLabel.Update(-1);

		}
		if (_engine.ReplayMode > 0 ||_engine.DemoMode)
		{
			SaveButton.Hide();
			LoadButton.Hide();
		}
		else
		{
			SaveButton.Show();
			LoadButton.Show();
		}
		SyncQuickCommandAvailability();
	}
	public void AdvHide(float time = 0.2f)
	{
		AdvFade(time, false);
	}
	public void NeveHide(float time)
	{
		_engine.AnimatorMgr.AddFeadAnimation(Mask, time, 0.0f);
	}
	public void NeveShow(float time)
	{
		_engine.AnimatorMgr.AddFeadAnimation(Mask, time, 1.0f);
	}
	public void AdvFade(float time, bool fadein)
	{
		_engine.AnimatorMgr.AddAdvFeadAnimation(this, time, fadein);
	}
	public void NovelHide(float time)
	{
		_engine.AnimatorMgr.AddFeadAnimation(Mask, time, 0f);
		_engine.AnimatorMgr.AddFeadAnimation(TextLabel, time, 0f);
	}
	public void NovelShow(float time)
	{
		_engine.AnimatorMgr.AddFeadAnimation(Mask, time, 1f);
		_engine.AnimatorMgr.AddFeadAnimation(TextLabel, time, 1f);
	}
	public void ShowText(bool fade = true, bool recordRead = true)
	{


		// ClearText();
		// TextLabel.Modulate=new Color(1, 1, 1, 1);
		// Mask.Modulate = new Color(1, 1, 1, 1);
		if (_engine.NovelMode && Mask.Modulate.A < 1)
		{
			NovelShow(0.2f);
		}
		if (!fade)
		{
			NameLabel.Update(-1);
		}
		AdvShow(fade);
		if (_engine.GetReadMessage(_engine.CurMessageIdx))
		{
			_engine.HasReadMessage = true;
		}
		else
		{
			_engine.HasReadMessage = false;
			if (recordRead) _engine.SetReadMessage(_engine.CurMessageIdx);
			if (recordRead && !TrialSkip.Enabled && _engine.Prefs.GetConfig("msg_cut_optin") == 0)
			{
				_engine.StopSkip();
			}
		}
		UpdateWindowAlpha();
	}
	public void OnSaveButtonDown()
	{
		if (_engine.IsMoviePending || _engine.ScreenFade.Active || (State != AdvState.WAIT_CLICK && !_engine.AdvMain.SelectMessageContainer.Visible) || _engine.WaitTimer.IsActive())
		{
			return;
		}
		_engine.UiMgr.OpenSaveMenu();
	}
    public string LastQuickError { get; private set; }
    private bool QuickActionBoundary(TextureButton normalButton)
    {
        // Check the matching visible action before even completing a reveal.
        if (!QuickCommandAvailable(normalButton)) return false;
        if (_engine.State != Wa2EngineMain.GameState.GAME || _engine.Script == null ||
            _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this ||
            _engine.IsMoviePending) return false;
        if (State == AdvState.PARSE_TEXT) { _engine.ClickAdv(true);return false; }
        return (State == AdvState.WAIT_CLICK || SelectMessageContainer.Visible) &&
            !_engine.WaitTimer.IsActive() && !_engine.HasSceneAnimation;
    }
    private void QuickFailure(Exception error, bool saving)
    {
        LastQuickError = error.GetType().Name + ": " + error.Message;
        GD.Print("Native quick action failed: ", LastQuickError);
        var confirm = _engine.UiMgr.UIConfirm;
        // Authored native-format diagnostics; never claim an original string.
        confirm.ShowFailure(saving ? "保存に失敗しました。" : "読み込みに失敗しました。");
    }
    public void OnQuickSaveButtonDown()
    {
        if (!QuickActionBoundary(SaveButton)) return;
        LastQuickError = null;
        try { _engine.GameSav.SaveQuick();previewCommand = -1; }
        catch (Exception error) { QuickFailure(error, true); }
    }
    public void OnQuickLoadButtonDown()
    {
        if (!QuickActionBoundary(LoadButton) || !_engine.GameSav.HasQuickSave) return;
        LastQuickError = null;
        _engine.UiMgr.OpenConfirm(OriginalUiText.Get(OriginalUiMessage.QuickLoadConfirm), "",
            _engine.Prefs.GetConfig("yes_no") == 1, () => {
                // Keep the owning modal until every byte/resource validates.
                // A damaged file must leave the live scene and slot intact.
                Wa2GameSav.PreparedLoad prepared;
                try { prepared = _engine.GameSav.PrepareQuickLoad(); }
                catch (Exception error) { QuickFailure(error, false);return; }
                if (_engine.GameSav.TryApplyPlayerLoad(prepared) is Exception applyError)
                {
                    QuickFailure(applyError, false);
                    return;
                }
                _engine.UiMgr.UIConfirm.Close();
            });
    }
	public void OnLoadButtonDown()
	{
		if (_engine.IsMoviePending || _engine.ScreenFade.Active || (State != AdvState.WAIT_CLICK && !_engine.AdvMain.SelectMessageContainer.Visible) || _engine.WaitTimer.IsActive())
		{
			return;
		}
		_engine.UiMgr.OpenLoadMenu();
	}
	public void SetWindowAlpha(int alpha)
	{
		// Original panel descriptor clamps to an 8-bit diffuse alpha.
        Window.Modulate = new Color(1, 1, 1, Math.Clamp(alpha, 0, 255) / 255f);
	}
}
