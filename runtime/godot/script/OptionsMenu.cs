// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese UI; see ../UPSTREAM.json and ../NOTICE.
using System;
using System.Collections.Generic;
using Godot;
public partial class OptionsMenu : BasePage
{
  [Export]
  public HBoxContainer YesNoBtnList;
  [Export]
  public HBoxContainer MsgWaitBtnList;
  [Export]
  public Wa2Button MsgCutOptinAllBtn;
  [Export]
  public Wa2Button MsgCutOptinReadBtn;
  [Export]
  public Wa2Button WaitFastBtn;
  [Export]
  public Wa2Button WaitNormalBtn;
  [Export]
  public HBoxContainer OptionButtonList;
  [Export]
  public Control PageList;
  [Export]
  public Control CharVoiceList;
  [Export]
  public TextureProgressBar AllVolumeBar;
  [Export]
  public TextureProgressBar BgmVolumeBar;
  [Export]
  public TextureProgressBar SeVolumeBar;
  [Export]
  public TextureProgressBar VoiceVolumeBar;
  [Export]
  public VBoxContainer VolumeBtnList;
  [Export]
  public TextureProgressBar WindowAlphaBar;
  [Export]
  public TextureProgressBar WindowAlphaVisBar;
  [Export]
  public TextureProgressBar WindowAlphaNovelBar;
  [Export]
  public TextureProgressBar AutoMaxBar;
  [Export]
  public HBoxContainer WindowAlphaBtnList;
  [Export]
  public HBoxContainer WindowAlphaVisBtnList;
  [Export]
  public HBoxContainer WindowAlphaNovelBtnList;
  [Export]
  public HBoxContainer AutoMaxBtnList;
  [Export]
  public Wa2Button DefaultBtn;
  [Export]
  public Wa2Button PageVoiceYesBtn;
  [Export]
  public Wa2Button PageVoiceNoBtn;
  [Export]
  public Wa2Button EroVoiceYesBtn;
  [Export]
  public Wa2Button EroVoiceNoBtn;
  [Export]
  public Wa2Button LongPressSkipYesBtn;
  [Export]
  public Wa2Button LongPressSkipNoBtn;

  private TextureProgressBar _commandAlphaBar;
  private TextureRect _guide;
  private readonly Texture2D[] _normalPages = new Texture2D[3];
  private readonly Texture2D[] _hoverPages = new Texture2D[3];
  private readonly Texture2D[] _selectedPages = new Texture2D[3];
  private readonly Texture2D[] _guidePages = new Texture2D[3];
  private readonly List<(TextureProgressBar Bar, int Page, Rect2 Region)> _originalBars = new();
  private readonly Wa2Button[] _rightClickButtons = new Wa2Button[3];
  private int[] _characterVoiceKeys = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
  private int _page;
  private int _guidePage = -1, _guideRow = -1;
  private Window _pointerWindow;
  private Vector2 _pointerPosition;
  private bool _pointerKnown;

  private enum PageTransitionPhase { None, Outgoing, Incoming }
  private PageTransitionPhase _pagePhase;
  private int _requestedPage, _pageCounter;
  private double _pageSeconds;
  private const int OrdinaryPageDuration = 7;
  private const double PageUiRate = 60.0;
  private const int MaxPageTicksPerFrame = 60;
  private bool _pageTransformCaptured;
  private Vector2 _pageRestScale, _pageRestPivot, _pageLocalCenter;
  private Color _pageRestModulate;
  private Control _pagePreviousFocus;
  private readonly List<(Wa2Button Button, bool Blocked)> _pageInput = new();

  private bool OwnsOptions() => IsVisibleInTree() && !AnimationPlayer.IsPlaying() &&
    _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this;

  private void CapturePageTransform()
  {
    // ConfigureOriginalAppearance has already shifted PageList Y by -16.
    // Use its ORIGINAL settled local-to-root transform, never the animated one.
    var original = PageList.GetTransform();
    float determinant = original.Determinant();
    if (!float.IsFinite(determinant) || determinant == 0 ||
      PageList.Scale != Vector2.One || PageList.Rotation != 0)
      throw new InvalidOperationException("Unexpected settled Options content transform");
    _pageRestScale = PageList.Scale;
    _pageRestPivot = PageList.PivotOffset;
    _pageRestModulate = PageList.Modulate;
    _pageLocalCenter = original.AffineInverse() * new Vector2(640, 360);
    if (!float.IsFinite(_pageLocalCenter.X) || !float.IsFinite(_pageLocalCenter.Y))
      throw new InvalidOperationException("Nonfinite Options content center");
    _pageTransformCaptured = true;
  }

  private void LockPageInput()
  {
    _pagePreviousFocus = GetViewport().GuiGetFocusOwner();
    foreach (Wa2Button button in GetAllButtons(this))
    {
      _pageInput.Add((button, button.IsBlockingSignals()));
      // Preserve GUI routing and focus so the activating press can receive its
      // ordinary release. Block callbacks while the page transition owns input.
      button.SetBlockSignals(true);
    }
  }

  private void EndPageTransition(bool restoreFocus)
  {
    _pagePhase = PageTransitionPhase.None;
    _pageCounter = 0; _pageSeconds = 0;
    if (_pageTransformCaptured && GodotObject.IsInstanceValid(PageList))
    {
      PageList.Scale = _pageRestScale;
      PageList.PivotOffset = _pageRestPivot;
      PageList.Modulate = _pageRestModulate;
    }
    foreach (var item in _pageInput)
      if (GodotObject.IsInstanceValid(item.Button))
      {
        item.Button.SetBlockSignals(item.Blocked);
      }
    _pageInput.Clear();
    if (restoreFocus && OwnsOptions() && GodotObject.IsInstanceValid(_pagePreviousFocus) &&
      _pagePreviousFocus.IsVisibleInTree() &&
      _pagePreviousFocus.GetFocusModeWithOverride() != FocusModeEnum.None)
      _pagePreviousFocus.GrabFocus();
    _pagePreviousFocus = null;
    _guideRow = -1; _guidePage = -1;
    _guide?.Hide();
  }

  private static void PageFrame(bool outgoing, int counter, int duration,
    out float scale, out int alpha, out bool threshold)
  {
    threshold = counter >= duration;
    float fraction = outgoing ?
      (threshold ? (duration == 0 ? 0f : 1f) : (float)((double)counter / duration)) :
      (threshold ? 0f : (float)((double)(duration - counter) / duration));
    scale = outgoing ? (float)(1.0 + 0.10000000149011612 * fraction) :
      (float)(1.0 - 0.05000000074505806 * fraction);
    alpha = Math.Clamp((int)(256.0 * (1.0 - fraction)), 0, 255);
  }

  private void ApplyPageFrame(float scale, int alpha)
  {
    PageList.PivotOffset = _pageLocalCenter;
    PageList.Scale = _pageRestScale * scale;
    var color = _pageRestModulate;
    color.A *= alpha / 255.0f;
    PageList.Modulate = color;
  }

  private void StepPageTransition(int duration)
  {
    bool outgoing = _pagePhase == PageTransitionPhase.Outgoing;
    PageFrame(outgoing, ++_pageCounter, duration, out float scale, out int alpha, out bool threshold);
    if (outgoing && threshold)
    {
      ShowPageImmediately(_requestedPage);
      _pagePhase = PageTransitionPhase.Incoming;
      _pageCounter = 0;
    }
    ApplyPageFrame(scale, alpha);
    if (!outgoing && threshold) EndPageTransition(true);
  }

  private void AdvancePageClock(double delta)
  {
    if (_pagePhase == PageTransitionPhase.None) return;
    if (!OwnsOptions()) { _pageSeconds = 0; return; }
    if (!double.IsFinite(delta) || delta <= 0) return;
    // Explicit ordinary native UI policy: 60 updates/s, at most 60 catch-up
    // ticks in one render frame. Original live duration/fast gates remain open.
    _pageSeconds = Math.Min(1.0, _pageSeconds + delta);
    int ticks = Math.Min(MaxPageTicksPerFrame, (int)Math.Floor(_pageSeconds * PageUiRate));
    _pageSeconds -= ticks / PageUiRate;
    for (int tick = 0; tick < ticks && _pagePhase != PageTransitionPhase.None; tick++)
      StepPageTransition(OrdinaryPageDuration);
  }

  public override void _Input(InputEvent input)
  {
    if (_pagePhase != PageTransitionPhase.None && OwnsOptions() &&
      input is InputEventFromWindow windowInput && _pointerWindow != null &&
      windowInput.WindowId == _pointerWindow.GetWindowId() &&
      (input is InputEventKey { Pressed: true } ||
       input is InputEventMouseButton { Pressed: true }))
    {
      GetViewport().SetInputAsHandled();
      return;
    }
    if (input is not InputEventMouseMotion && input is not InputEventMouseButton) return;
    var mouse = (InputEventMouse)input;
    if (_pointerWindow == null || mouse.WindowId != _pointerWindow.GetWindowId()) return;
    // Retain the delivered viewport point while stationary; never replace it
    // with a physical-pointer poll that can disagree with this event stream.
    if (!float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
    _pointerPosition = mouse.Position;_pointerKnown = true;
  }

  private void ClearPointer()
  {
    _pointerKnown = false;_guideRow = -1;_guidePage = -1;
    _guide?.Hide();
  }

  private bool TryPointer(Control target, out Vector2 local)
  {
    local = Vector2.Zero;
    if (!_pointerKnown || !target.IsInsideTree() || target.GetViewport() != GetViewport()) return false;
    var transform = target.GetGlobalTransformWithCanvas();
    float determinant = transform.Determinant();
    if (!float.IsFinite(determinant) || determinant == 0) return false;
    local = transform.AffineInverse() * _pointerPosition;
    return float.IsFinite(local.X) && float.IsFinite(local.Y);
  }

  public override void _ExitTree()
  {
    EndPageTransition(false);
    if (GodotObject.IsInstanceValid(_pointerWindow))
    {
      _pointerWindow.MouseExited -= ClearPointer;
      _pointerWindow.SizeChanged -= ClearPointer;
    }
    _pointerKnown = false;_pointerWindow = null;
  }

  private static AtlasTexture Slice(Texture2D atlas, Rect2 region) =>
    new AtlasTexture { Atlas = atlas, Region = region, FilterClip = true };

  private static Texture2D OriginalTexture(string name) =>
    ResourceLoader.Load<Texture2D>("res://assets/grp/" + name + ".wa2tex");

  private void CreateRightClickButtons()
  {
    // Construct before BasePage gathers its controls, so its ordinary page
    // animation disables these buttons together with the existing controls.
    var page = PageList.GetChild<Control>(1);
    var group = new ButtonGroup { AllowUnpress = false };
    string[] names = { "RightClickHideWindow", "RightClickOptions", "RightClickSave" };
    for (int index = 0; index < _rightClickButtons.Length; index++)
    {
      var region = new Rect2(458 + index * 172, 54, 164, 36);
      var button = new Wa2Button {
        Name = names[index], Position = region.Position, Size = region.Size,
        ToggleMode = true, KeepPressedOutside = true, ButtonGroup = group,
        IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.Scale,
        TexturePressed = Slice(OriginalTexture("sys_03211"), region),
        ClickStream = YesNoBtnList.GetChild<Wa2Button>(0).ClickStream
      };
      page.AddChild(button);
      _rightClickButtons[index] = button;
    }
  }

  private void CreateOriginalFooter()
  {
    // Base original static atlas/destination measurements; fresh Base/Special
    // rendering and physical hit/hover/timing comparisons remain pending.
    Texture2D atlas = OriginalTexture("sys_03020");
    var caption = new TextureRect {
      Name = "OriginalOptionsPageCaption", Position = new Vector2(496, 608),
      Size = new Vector2(288, 40), MouseFilter = MouseFilterEnum.Ignore,
      Texture = Slice(atlas, new Rect2(144, 0, 288, 40))
    };
    AddChild(caption);
    for (int index = 0; index < 2; index++)
    {
      int direction = index == 0 ? 2 : 1;
      int sourceY = index * 64;
      var button = new Wa2Button {
        Name = index == 0 ? "OriginalOptionsPreviousPage" : "OriginalOptionsNextPage",
        Position = new Vector2(index == 0 ? 440 : 792, 600),
        Size = new Vector2(48, 64), IgnoreTextureSize = true,
        StretchMode = TextureButton.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None,
        // The original resets/selects/activates source columns 0/48/96.
        // Godot hover/press mapping and the visual-bounds hit area are native
        // implementation choices pending original live interaction checks.
        TextureNormal = Slice(atlas, new Rect2(0, sourceY, 48, 64)),
        TextureHover = Slice(atlas, new Rect2(48, sourceY, 48, 64)),
        TexturePressed = Slice(atlas, new Rect2(96, sourceY, 48, 64)),
        TextureFocused = null,
        ClickStream = OptionButtonList.GetChild<Wa2Button>(0).ClickStream
      };
      button.ButtonDown += () => ChangeFooterPage(direction);
      AddChild(button);
    }
  }

  private void ChangeFooterPage(int offset)
  {
    // Match the existing foreground/open-close guard; BasePage also gathers
    // these controls before _Ready and ignores their mouse input in transitions.
    if (!IsVisibleInTree() || AnimationPlayer.IsPlaying() ||
      _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this) return;
    UpdatePage((_page + offset) % 3);
  }

  private void ConfigureOriginalButton(Wa2Button button, int page)
  {
    // The page image supplies the normal artwork. The original's separate
    // yellow hover and cyan selection sheets share these exact cell bounds.
    if (button.TexturePressed is not AtlasTexture selected) return;
    // The three new selectors sit over normal artwork already painted by
    // their page. Drawing that partly transparent cell again darkens its edge.
    button.TextureNormal = Array.IndexOf(_rightClickButtons, button) >= 0 ? null :
      Slice(_normalPages[page], selected.Region);
    button.TextureHover = Slice(_hoverPages[page], selected.Region);
    button.TexturePressed = Slice(_selectedPages[page], selected.Region);
    button.TextureFocused = null;
  }

  private void ConfigureOriginalBar(TextureProgressBar bar, int page, int y)
  {
    var region = new Rect2(545, y, 334, 18);
    bar.TextureProgress = Slice(_selectedPages[page], region);
    _originalBars.Add((bar, page, region));
  }

  private void ConfigureOriginalAppearance()
  {
    GetNode<TextureRect>("PageTop").Texture = OriginalTexture("sys_03000");
    // Matched ordinary Wine/native frames place the original page 16 pixels
    // above the scaffold, and its tabs/header strip 32 pixels above it.
    PageList.Position -= new Vector2(0, 16);
    OptionButtonList.Position = new Vector2(OptionButtonList.Position.X, 72);
    GetNode<TextureRect>("TextureRect3").Position = new Vector2(528, 64);
    GetNode<TextureRect>("TextureRect2").Position = new Vector2(528, 64);
    for (int page = 0; page < 3; page++)
    {
      _normalPages[page] = OriginalTexture("sys_0310" + page);
      _hoverPages[page] = OriginalTexture("sys_032" + page + "0");
      _selectedPages[page] = OriginalTexture("sys_032" + page + "1");
      _guidePages[page] = OriginalTexture("sys_0304" + page);
    }
    foreach (Wa2Button button in GetAllButtons(PageList))
    {
      for (int page = 0; page < 3; page++)
        if (PageList.GetChild(page).IsAncestorOf(button))
          ConfigureOriginalButton(button, page);
    }
    // Plus/minus cells have no pressed overlay in the scaffold, and previously
    // reused page 2 artwork even on the page 1 opacity rows.
    HBoxContainer[] pageOneArrows = { AutoMaxBtnList, WindowAlphaBtnList,
      WindowAlphaVisBtnList, WindowAlphaNovelBtnList,
      GetNode<HBoxContainer>("PageList/Option1/HBoxContainer5") };
    int[] pageOneY = { 158, 262, 302, 342, 382 };
    for (int row = 0; row < pageOneArrows.Length; row++)
      for (int column = 0; column < 2; column++)
        ConfigureArrow(pageOneArrows[row].GetChild<Wa2Button>(column), 0,
          new Rect2(column == 0 ? 482 : 890, pageOneY[row], 52, 36));
    for (int row = 0; row < 4; row++)
      for (int column = 0; column < 2; column++)
        ConfigureArrow(VolumeBtnList.GetChild<HBoxContainer>(row).GetChild<Wa2Button>(column), 1,
          new Rect2(column == 0 ? 482 : 890, 118 + row * 40, 52, 36));

    ConfigureOriginalBar(AutoMaxBar, 0, 161);
    ConfigureOriginalBar(WindowAlphaBar, 0, 265);
    ConfigureOriginalBar(WindowAlphaVisBar, 0, 305);
    ConfigureOriginalBar(WindowAlphaNovelBar, 0, 345);
    _commandAlphaBar = GetNode<TextureProgressBar>("PageList/Option1/CmdAlpha");
    _commandAlphaBar.Show();
    ConfigureOriginalBar(_commandAlphaBar, 0, 385);
    ConfigureOriginalBar(AllVolumeBar, 1, 121);
    ConfigureOriginalBar(BgmVolumeBar, 1, 161);
    ConfigureOriginalBar(SeVolumeBar, 1, 201);
    ConfigureOriginalBar(VoiceVolumeBar, 1, 241);

    Texture2D tabs = OriginalTexture("sys_03011");
    for (int tab = 0; tab < 3; tab++)
    {
      var button = OptionButtonList.GetChild<Wa2Button>(tab);
      button.TextureNormal = Slice(tabs, new Rect2(tab * 192, 64, 192, 32));
      button.TextureHover = Slice(tabs, new Rect2(tab * 192, 32, 192, 32));
      button.TexturePressed = Slice(tabs, new Rect2(tab * 192, 0, 192, 32));
      button.TextureFocused = null;
    }
    Texture2D defaults = OriginalTexture("sys_03030");
    DefaultBtn.TextureNormal = Slice(defaults, new Rect2(0, 0, 208, 24));
    DefaultBtn.TextureHover = Slice(defaults, new Rect2(0, 24, 208, 24));
    DefaultBtn.TexturePressed = Slice(defaults, new Rect2(0, 48, 208, 24));
    DefaultBtn.TextureFocused = null;
    _guide = new TextureRect { Name = "OriginalOptionGuide", Visible = false,
      MouseFilter = MouseFilterEnum.Ignore, Position = new Vector2(168, 566),
      Size = new Vector2(944, 24) };
    AddChild(_guide);
  }

  private void ConfigureArrow(Wa2Button button, int page, Rect2 region)
  {
    button.TextureNormal = Slice(_normalPages[page], region);
    button.TextureHover = Slice(_hoverPages[page], region);
    button.TexturePressed = Slice(_selectedPages[page], region);
    button.TextureDisabled = null;
    button.TextureFocused = null;
  }

  private void SetScreenMode(bool fullscreen)
  {
    DisplayServer.WindowSetMode(fullscreen ? DisplayServer.WindowMode.Fullscreen :
      DisplayServer.WindowMode.Windowed);
    ReflectScreenMode();
  }

  private void ReflectScreenMode()
  {
    DisplayServer.WindowMode mode = DisplayServer.WindowGetMode();
    bool fullscreen = mode == DisplayServer.WindowMode.Fullscreen ||
      mode == DisplayServer.WindowMode.ExclusiveFullscreen;
    LongPressSkipNoBtn.ButtonPressed = !fullscreen;
    LongPressSkipYesBtn.ButtonPressed = fullscreen;
  }

  private static void ReflectBar(TextureProgressBar bar, int value, int minimum = 0, int maximum = 256)
  {
    // Showing preferences must never rewrite them through ValueChanged.
    bar.SetValueNoSignal(Math.Clamp((value - minimum) * 21.0 / (maximum - minimum), 0, 21));
  }

  public override void _Process(double delta)
  {
    if (!IsVisibleInTree() || _guide == null) return;
    AdvancePageClock(delta);
    bool active = _pagePhase == PageTransitionPhase.None && !AnimationPlayer.IsPlaying() && _engine.UiMgr.UiQueue.Count > 0 &&
      _engine.UiMgr.UiQueue.Peek() == this;
    Vector2 pointer = new Vector2(-1, -1);
    if (active && TryPointer(PageList.GetChild<Control>(_page), out Vector2 pagePointer)) pointer = pagePointer;
    int row = -1;
    if (pointer.X >= 0 && pointer.X < 1024)
    {
      if (_page == 0)
      {
        if (pointer.Y >= 0 && pointer.Y < 60) row = 0;
        else if (pointer.Y >= 64 && pointer.Y < 116) row = 1;
        else if (pointer.Y >= 116 && pointer.Y < 156) row = 2;
        else if (pointer.Y >= 156 && pointer.Y < 204) row = 3;
        else if (pointer.Y >= 208 && pointer.Y < 262) row = 4;
        else if (pointer.Y >= 262 && pointer.Y < 302) row = 5;
        else if (pointer.Y >= 302 && pointer.Y < 342) row = 6;
        else if (pointer.Y >= 342 && pointer.Y < 382) row = 7;
        else if (pointer.Y >= 382 && pointer.Y < 422) row = 8;
      }
      else if (_page == 1)
      {
        if (pointer.Y >= 0 && pointer.Y < 54) row = 0;
        else if (pointer.Y >= 54 && pointer.Y < 94) row = 1;
        else if (pointer.Y >= 104 && pointer.Y < 290) row = 2;
        else if (pointer.Y >= 296 && pointer.Y < 340) row = 3;
        else if (pointer.Y >= 340 && pointer.Y < 384) row = 4;
      }
      else if (pointer.Y >= 0 && pointer.Y < 420) row = 0;
    }
    if (row != _guideRow || _page != _guidePage)
    {
      _guideRow = row; _guidePage = _page;
      _guide.Visible = row >= 0;
      if (row >= 0) _guide.Texture = Slice(_guidePages[_page], new Rect2(0, row * 24, 944, 24));
    }
    foreach (var item in _originalBars)
      if (item.Page == _page)
      {
        bool hovered = active && TryPointer(item.Bar, out Vector2 barPointer) &&
          new Rect2(Vector2.Zero, item.Bar.Size).HasPoint(barPointer);
        var atlas = hovered ? _hoverPages[item.Page] : _selectedPages[item.Page];
        if (item.Bar.TextureProgress is AtlasTexture current && current.Atlas != atlas)
          item.Bar.TextureProgress = Slice(atlas, item.Region);
      }
  }

  public override void Close()
  {
    EndPageTransition(false);
    base.Close();
    _engine.Prefs.Save();
  }
  public override void _Ready()
  {
    if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "special")
    {
      // Special has seven displayed rows. Retain the native preference keys
      // already consumed by character voice playback and history replay.
      _characterVoiceKeys = new[] { 0, 1, 2, 6, 7, 8, 9 };
      for (int row = _characterVoiceKeys.Length; row < CharVoiceList.GetChildCount(); row++)
        CharVoiceList.GetChild<Control>(row).Hide();
    }
    CreateRightClickButtons();
    CreateOriginalFooter();
    base._Ready();
    _pointerWindow = GetWindow();
    _pointerWindow.MouseExited += ClearPointer;
    _pointerWindow.SizeChanged += ClearPointer;
    ConfigureOriginalAppearance();
    CapturePageTransform();
    for (int index = 0; index < _rightClickButtons.Length; index++)
    {
      int action = index;
      _rightClickButtons[index].Pressed += () => _engine.Prefs.SetConfig("R_click", action);
    }
    DefaultBtn.ButtonDown += OnDefaultBtnDown;
    YesNoBtnList.GetChild<Wa2Button>(0).ButtonDown += () => _engine.Prefs.SetConfig("yes_no", 1);
    YesNoBtnList.GetChild<Wa2Button>(1).ButtonDown += () => _engine.Prefs.SetConfig("yes_no", 0);
    PageVoiceYesBtn.ButtonDown += () => _engine.Prefs.SetConfig("page_voice", 1);
    PageVoiceNoBtn.ButtonDown += () => _engine.Prefs.SetConfig("page_voice", 0);
    EroVoiceYesBtn.ButtonDown += () => _engine.Prefs.SetConfig("ero_voice", 1);
    EroVoiceNoBtn.ButtonDown += () => _engine.Prefs.SetConfig("ero_voice", 0);
    // Retained exported node names predate the original source-asset binding:
    // these two visible controls say Window / Full Screen, not held skip.
    LongPressSkipYesBtn.Pressed += () => SetScreenMode(true);
    LongPressSkipNoBtn.Pressed += () => SetScreenMode(false);
    WindowAlphaBtnList.GetChild<Wa2Button>(0).ButtonDown += () => WindowAlphaBar.Value--;
    WindowAlphaBtnList.GetChild<Wa2Button>(1).ButtonDown += () => WindowAlphaBar.Value++;
    WindowAlphaVisBtnList.GetChild<Wa2Button>(0).ButtonDown += () => WindowAlphaVisBar.Value--;
    WindowAlphaVisBtnList.GetChild<Wa2Button>(1).ButtonDown += () => WindowAlphaVisBar.Value++;
    WindowAlphaNovelBtnList.GetChild<Wa2Button>(0).ButtonDown += () => WindowAlphaNovelBar.Value--;
    WindowAlphaNovelBtnList.GetChild<Wa2Button>(1).ButtonDown += () => WindowAlphaNovelBar.Value++;
    AutoMaxBtnList.GetChild<Wa2Button>(0).ButtonDown += () => AutoMaxBar.Value--;
    AutoMaxBtnList.GetChild<Wa2Button>(1).ButtonDown += () => AutoMaxBar.Value++;
    var commandAlphaButtons = GetNode<HBoxContainer>("PageList/Option1/HBoxContainer5");
    commandAlphaButtons.GetChild<Wa2Button>(0).ButtonDown += () => _commandAlphaBar.Value--;
    commandAlphaButtons.GetChild<Wa2Button>(1).ButtonDown += () => _commandAlphaBar.Value++;
    _commandAlphaBar.ValueChanged += (double val) => {
      _engine.Prefs.SetConfig("win_alpha_command", Math.Clamp((int)(val * 256 / 21), 0, 255));
      _engine.AdvMain.UpdateWindowAlpha();
    };
    WindowAlphaBar.ValueChanged += (double val) => _engine.Prefs.SetWindowAlpha((int)(val * 256 / 21));
    WindowAlphaVisBar.ValueChanged += (double val) => _engine.Prefs.SetWindowAlphaVis((int)(val * 256 / 21));
    WindowAlphaNovelBar.ValueChanged += (double val) => _engine.Prefs.SetWindowAlphaNovel((int)(val * 256 / 21));
    AutoMaxBar.ValueChanged += (double val) => _engine.Prefs.SetConfig("auto_max", 60 + (int)(val * 540 / 21));
    MsgCutOptinAllBtn.ButtonDown += () => _engine.Prefs.SetConfig("msg_cut_optin", 1);
    MsgCutOptinReadBtn.ButtonDown += () => _engine.Prefs.SetConfig("msg_cut_optin", 0);
    WaitFastBtn.ButtonDown += () => _engine.Prefs.SetConfig("wait", 1);
    WaitNormalBtn.ButtonDown += () => _engine.Prefs.SetConfig("wait", 0);
    for (int i = 0; i < 4; i++)
    {
      int idx = i;
      MsgWaitBtnList.GetChild<Wa2Button>(i).ButtonDown += () =>
      {
        _engine.Prefs.SetConfig("msg_wait", _engine.Prefs.GetMsgWaitValue(idx));
      };
    }
    VolumeBtnList.GetChild<HBoxContainer>(0).GetChild<Wa2Button>(0).ButtonDown += () =>
    {
      AllVolumeBar.Value--;
    };
    VolumeBtnList.GetChild<HBoxContainer>(1).GetChild<Wa2Button>(0).ButtonDown += () =>
    {
      BgmVolumeBar.Value--;
    };
    VolumeBtnList.GetChild<HBoxContainer>(2).GetChild<Wa2Button>(0).ButtonDown += () =>
    {
      SeVolumeBar.Value--;
    };
    VolumeBtnList.GetChild<HBoxContainer>(3).GetChild<Wa2Button>(0).ButtonDown += () =>
    {
      VoiceVolumeBar.Value--;
    };
    VolumeBtnList.GetChild<HBoxContainer>(0).GetChild<Wa2Button>(1).ButtonDown += () =>
    {
      AllVolumeBar.Value++;
    };
    VolumeBtnList.GetChild<HBoxContainer>(1).GetChild<Wa2Button>(1).ButtonDown += () =>
    {
      BgmVolumeBar.Value++;
    };
    VolumeBtnList.GetChild<HBoxContainer>(2).GetChild<Wa2Button>(1).ButtonDown += () =>
    {
      SeVolumeBar.Value++;
    };
    VolumeBtnList.GetChild<HBoxContainer>(3).GetChild<Wa2Button>(1).ButtonDown += () =>
    {
      VoiceVolumeBar.Value++;
    };
    AllVolumeBar.ValueChanged += (double val) => _engine.Prefs.SetVolume(0, (int)(val * 256 / 21));
    BgmVolumeBar.ValueChanged += (double val) => _engine.Prefs.SetVolume(1, (int)(val * 256 / 21));
    SeVolumeBar.ValueChanged += (double val) => _engine.Prefs.SetVolume(2, (int)(val * 256 / 21));
    VoiceVolumeBar.ValueChanged += (double val) => _engine.Prefs.SetVolume(3, (int)(val * 256 / 21));

    for (int i = 0; i < _characterVoiceKeys.Length; i++)
    {
      int idx = _characterVoiceKeys[i];
      CharVoiceList.GetChild<HBoxContainer>(i).GetChild<Wa2Button>(0).ButtonDown += () =>
      {
        _engine.Prefs.SetConfig("char_voice" + idx, 1);
      };
      CharVoiceList.GetChild<HBoxContainer>(i).GetChild<Wa2Button>(1).ButtonDown += () =>
    {
      _engine.Prefs.SetConfig("char_voice" + idx, 0);
    };
    }
    for (int i = 0; i < 3; i++)
    {
      int idx = i;
      OptionButtonList.GetChild<Wa2Button>(i).ButtonDown += () =>
      {

        UpdatePage(idx);
      };
    }
  }
  public void UpdatePage(int idx)
  {
    if (idx < 0 || idx >= 3 || !OwnsOptions() ||
      _pagePhase != PageTransitionPhase.None || idx == _page) return;
    _requestedPage = idx;
    _pageCounter = 0; _pageSeconds = 0;
    _pagePhase = PageTransitionPhase.Outgoing;
    _guide?.Hide(); _guideRow = -1; _guidePage = -1;
    LockPageInput();
    for (int index = 0; index < 3; index++)
      OptionButtonList.GetChild<Wa2Button>(index).SetPressedNoSignal(index == idx);
  }

  private void ShowPageImmediately(int idx)
  {
    _page = idx;
    for (int i = 0; i < 3; i++)
    {
      if (i == idx)
      {
        PageList.GetChild<Control>(i).Show();
      }
      else
      {
        PageList.GetChild<Control>(i).Hide();
      }

    }

  }
  public void OnDefaultBtnDown()
  {
    if (_pagePhase != PageTransitionPhase.None) return;
    _engine.UiMgr.OpenConfirm(OriginalUiText.Get(OriginalUiMessage.ResetOptionsConfirm), "", _engine.Prefs.GetConfig("yes_no") == 1, SetDefault);

  }
  public void SetDefault()
  {
    _engine.Prefs.SetDefault();
    // Reflection intentionally emits no slider signals. Apply the reset audio
    // values explicitly so actual bus gains agree with the restored controls.
    _engine.Prefs.SetVolume(0, _engine.Prefs.GetConfig("all_vol"));
    _engine.Prefs.SetVolume(1, _engine.Prefs.GetConfig("bgm_vol"));
    _engine.Prefs.SetVolume(2, _engine.Prefs.GetConfig("se_vol"));
    _engine.Prefs.SetVolume(3, _engine.Prefs.GetConfig("voice_vol"));
    UpdateOption();
    _engine.AdvMain.UpdateWindowAlpha();
    _engine.UiMgr.UIConfirm.Close();
  }
  public void UpdateOption()
  {
    int rightClick = _engine.Prefs.ConfigFile.HasSectionKey("DEFAULT", "R_click") ?
      _engine.Prefs.GetConfig("R_click") : 0;
    for (int index = 0; index < _rightClickButtons.Length; index++)
      _rightClickButtons[index].SetPressedNoSignal(rightClick == index);
    YesNoBtnList.GetChild<Wa2Button>(0).ButtonPressed = _engine.Prefs.GetConfig("yes_no") == 1;
    YesNoBtnList.GetChild<Wa2Button>(1).ButtonPressed = _engine.Prefs.GetConfig("yes_no") == 0;
    ReflectBar(AllVolumeBar, _engine.Prefs.GetConfig("all_vol"));
    ReflectBar(BgmVolumeBar, _engine.Prefs.GetConfig("bgm_vol"));
    ReflectBar(SeVolumeBar, _engine.Prefs.GetConfig("se_vol"));
    ReflectBar(VoiceVolumeBar, _engine.Prefs.GetConfig("voice_vol"));
    ReflectBar(AutoMaxBar, _engine.Prefs.GetConfig("auto_max"), 60, 600);
    ReflectBar(WindowAlphaBar, _engine.Prefs.GetConfig("win_alpha"));
    ReflectBar(WindowAlphaVisBar, _engine.Prefs.GetConfig("win_alpha_vis"));
    ReflectBar(WindowAlphaNovelBar, _engine.Prefs.GetConfig("win_alpha_novel"));
    ReflectBar(_commandAlphaBar, _engine.Prefs.GetConfig("win_alpha_command"), 0, 255);
    ReflectScreenMode();
    MsgWaitBtnList.GetChild<Wa2Button>(_engine.Prefs.GetMsgWaitIdx()).ButtonPressed = true;
    for (int i = 0; i < _characterVoiceKeys.Length; i++)
    {
      if (_engine.Prefs.GetConfig("char_voice" + _characterVoiceKeys[i]) == 1)
      {
        CharVoiceList.GetChild<HBoxContainer>(i).GetChild<Wa2Button>(0).ButtonPressed = true;
      }
      else
      {
        CharVoiceList.GetChild<HBoxContainer>(i).GetChild<Wa2Button>(1).ButtonPressed = true;
      }
    }
    if (_engine.Prefs.GetConfig("msg_cut_optin") == 1)
    {
      MsgCutOptinAllBtn.ButtonPressed = true;
    }
    else
    {
      MsgCutOptinReadBtn.ButtonPressed = true;
    }
    if (_engine.Prefs.GetConfig("wait") == 1)
    {
      WaitFastBtn.ButtonPressed = true;
    }
    else
    {
      WaitNormalBtn.ButtonPressed = true;
    }
    if (_engine.Prefs.GetConfig("page_voice") == 1)
    {
      PageVoiceYesBtn.ButtonPressed = true;
    }
    else
    {
      PageVoiceNoBtn.ButtonPressed = true;

    }
    if (_engine.Prefs.GetConfig("ero_voice") == 1)
    {
       EroVoiceYesBtn.ButtonPressed = true;
    }
    else
    {
      EroVoiceNoBtn.ButtonPressed =  true;
    }
  }

  public override void Open()
  {
    EndPageTransition(false);
    _requestedPage = 0;
    base.Open();
    OptionButtonList.GetChild<Wa2Button>(0).ButtonPressed = true;
    UpdateOption();
    ShowPageImmediately(0);
  }
}
