// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for original Japanese UI; see ../UPSTREAM.json and ../NOTICE.

using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;
public enum DataMode
{
  Save,
  Load
}

public partial class LoadSaveMenu : BasePage
{
  // [Export]
  // public Wa2Button ConfirmBtn;
  // [Export]
  // public Wa2Button CancelBtn;
  // [Export]

  // public Label ConfirmLabel;
  // [Export]
  // public Control ConfirmMessage;
  // [Export]
  // public Control TipMessage;

  // [Export]
  // public ColorRect Mask;
  // [Export]
  // public Label TipLabel;
  public TextureRect PageBottom;
  [Export]
  public TextureRect PageTop;
  [Export]
  public GridContainer DataSlots;
  [Export]
  public HBoxContainer Tabs;
  [Export]
  public TextureRect NewDataTexture;

  public int _pageNum = 0;

  private DataMode _mode;
  private int _selectIdx;
  private int _newDataIdx;
  private Control _quickTile;
  private Wa2Button _quickButton;
  private TextureRect _quickPanel, _quickThumbnail;
  private Label _quickDate;
  private OriginalQuickDate _quickDateSprite;
  private Wa2Label _quickSentence;
  private Texture2D _quickPanelAtlas, _footerAtlas;
  private bool _quickPreviewAvailable;
  private TextureRect _numberedHover;
  private Window _hoverWindow;
  private Vector2 _hoverPointer;
  private bool _hoverPointerKnown;
  public string LastLoadError { get; private set; }
  public string LastSaveError { get; private set; }
  // Both Japanese originals enumerate down the first column before the second.
  // The grid itself is row-major; filenames and logical slot identities stay fixed.
  private int LogicalSlot(int visualIndex) => visualIndex % 2 * 5 + visualIndex / 2;
  private static AtlasTexture Slice(Texture2D atlas, Rect2 region) =>
    new AtlasTexture { Atlas = atlas, Region = region, FilterClip = true };
  private static Texture2D OriginalTexture(string name) =>
    ResourceLoader.Load<Texture2D>("res://assets/grp/" + name + ".wa2tex");

  private bool IsTopPage(Control page) =>
    _engine.UiMgr.UiQueue.TryPeek(out var top) && top == page;

  private bool OwnsPicker() => IsVisibleInTree() && !AnimationPlayer.IsPlaying() && IsTopPage(this);

  // Both Japanese originals use the separately measured same page equations.
  private enum NumberedPagePhase { None, Outgoing, Incoming }
  private NumberedPagePhase _numberedPagePhase;
  private int _requestedPage, _numberedPageDirection, _numberedPageCounter;
  private double _numberedPageSeconds;
  private const int OrdinaryNumberedPageDuration = 7;
  private const double NumberedPageUiRate = 60.0;
  private const int MaxNumberedPageTicksPerFrame = 60;
  private Control _numberedPagePreviousFocus;
  private readonly List<(Wa2Button Button, bool Blocked)> _numberedPageInput = new();
  private readonly List<(Control Target, Vector2 Position, Vector2 Scale,
    Vector2 Pivot, Color Modulate)> _numberedPageVisuals = new();

  private bool CanAnimateNumberedPages() => NativePlayerMode.Enabled &&
    OS.GetEnvironment("WA2_TRIAL_COMPONENT") is ("base" or "special") &&
    _engine.Lang == Wa2EngineMain.Language.JP && (_mode is DataMode.Save or DataMode.Load) &&
    _numberedHover != null && DataSlots.GetChildCount() == 10;

  private bool CaptureNumberedPageVisuals()
  {
    _numberedPageVisuals.Clear();
    foreach (Control target in new Control[] { DataSlots, NewDataTexture, _numberedHover })
    {
      if (!GodotObject.IsInstanceValid(target) || target.Scale != Vector2.One ||
        target.Rotation != 0 || !float.IsFinite(target.Position.X) ||
        !float.IsFinite(target.Position.Y) || !float.IsFinite(target.PivotOffset.X) ||
        !float.IsFinite(target.PivotOffset.Y))
      {
        _numberedPageVisuals.Clear();
        return false;
      }
      _numberedPageVisuals.Add((target, target.Position, target.Scale,
        target.PivotOffset, target.Modulate));
    }
    return true;
  }

  private void RestoreNumberedPageVisuals()
  {
    foreach (var item in _numberedPageVisuals)
      if (GodotObject.IsInstanceValid(item.Target))
      {
        item.Target.Position = item.Position;
        item.Target.Scale = item.Scale;
        item.Target.PivotOffset = item.Pivot;
        item.Target.Modulate = item.Modulate;
      }
  }

  private void SynchronizeNumberedPageTabs(int page)
  {
    for (int index = 0; index < 10; index++)
    {
      var button = Tabs.GetChild<Wa2Button>(index);
      button.SetPressedNoSignal(index == page);
      // Keep the next ButtonDown correct even before another process frame.
      if (_pickerTabButtons != null)
        button.ClickStream = index == page ? null : _pickerPageClickStream;
    }
  }

  private void LockNumberedPageInput()
  {
    _numberedPagePreviousFocus = GetViewport().GuiGetFocusOwner();
    foreach (Wa2Button button in GetAllButtons(this))
    {
      _numberedPageInput.Add((button, button.IsBlockingSignals()));
      // Keep MouseFilter, FocusMode and focus owner: the initiating control
      // must receive its ordinary release while callbacks are blocked.
      button.SetBlockSignals(true);
    }
  }

  private void EndNumberedPageTransition(bool restoreFocus, bool completed = false)
  {
    bool active = _numberedPagePhase != NumberedPagePhase.None;
    _numberedPagePhase = NumberedPagePhase.None;
    _numberedPageCounter = 0; _numberedPageSeconds = 0;
    RestoreNumberedPageVisuals();
    _numberedPageVisuals.Clear();
    if (active && GodotObject.IsInstanceValid(_numberedHover))
    {
      // Known page-entry paths clear the original hover flag. On completion
      // its last incoming anchor is 40,104 until the next settled hover update.
      _numberedHover.Hide();
      if (completed) _numberedHover.Position = new Vector2(40, 104);
    }
    foreach (var item in _numberedPageInput)
      if (GodotObject.IsInstanceValid(item.Button))
        item.Button.SetBlockSignals(item.Blocked);
    _numberedPageInput.Clear();
    _requestedPage = _pageNum;
    if (active) SynchronizeNumberedPageTabs(_pageNum);
    if (restoreFocus && OwnsPicker() && GodotObject.IsInstanceValid(_numberedPagePreviousFocus) &&
      _numberedPagePreviousFocus.IsVisibleInTree() &&
      _numberedPagePreviousFocus.GetFocusModeWithOverride() != FocusModeEnum.None)
      _numberedPagePreviousFocus.GrabFocus();
    _numberedPagePreviousFocus = null;
  }

  private static void NumberedPageFrame(bool outgoing, int counter, int duration,
    out float fraction, out float scale, out int alpha, out bool threshold)
  {
    threshold = counter >= duration;
    fraction = outgoing ?
      (threshold ? (duration == 0 ? 0f : 1f) : (float)((double)counter / duration)) :
      (threshold ? 0f : (float)((double)(duration - counter) / duration));
    scale = outgoing ? (float)(1.0 - 0.07000000029802322 * fraction) :
      (float)(1.0 + 0.10000000149011612 * fraction);
    alpha = Math.Clamp((int)(256.0 * (1.0 - fraction)), 0, 255);
  }

  private void ApplyNumberedPageFrame(bool outgoing, float fraction, float scale, int alpha)
  {
    float deltaX = (outgoing ? 32f : -32f) * _numberedPageDirection * fraction;
    if (_numberedPageDirection != 0) scale = 1f;
    foreach (var item in _numberedPageVisuals)
    {
      if (!GodotObject.IsInstanceValid(item.Target)) continue;
      bool hover = item.Target == _numberedHover;
      // Root-space affine policy keeps the existing grid/NEW layout intact.
      // Hover holds its outgoing anchor; incoming uses its own absolute one.
      Vector2 anchor = hover && !outgoing ? new Vector2(40, 104) : item.Position;
      float offset = hover && outgoing ? 0f : deltaX;
      item.Target.Position = anchor + new Vector2(offset, 0);
      item.Target.PivotOffset = new Vector2(640, 360) - anchor;
      item.Target.Scale = item.Scale * scale;
      var color = item.Modulate;
      color.A *= alpha / 255.0f;
      item.Target.Modulate = color;
    }
  }

  private void StepNumberedPageTransition(int duration)
  {
    bool outgoing = _numberedPagePhase == NumberedPagePhase.Outgoing;
    NumberedPageFrame(outgoing, ++_numberedPageCounter, duration,
      out float fraction, out float scale, out int alpha, out bool threshold);
    if (outgoing && threshold)
    {
      RestoreNumberedPageVisuals();
      _pageNum = _requestedPage;
      try
      {
        // Exactly one unchanged ten-slot bind at midpoint. No newest scan,
        // quick-preview refresh, capture or genuine Save/Load action here.
        UpdatePage();
        if (!CaptureNumberedPageVisuals()) { EndNumberedPageTransition(false); return; }
      }
      catch
      {
        EndNumberedPageTransition(false);
        throw;
      }
      _numberedPagePhase = NumberedPagePhase.Incoming;
      _numberedPageCounter = 0;
    }
    ApplyNumberedPageFrame(outgoing, fraction, scale, alpha);
    if (!outgoing && threshold) EndNumberedPageTransition(true, completed: true);
  }

  private void AdvanceNumberedPageClock(double delta)
  {
    if (_numberedPagePhase == NumberedPagePhase.None) return;
    if (!OwnsPicker() || !GodotObject.IsInstanceValid(_hoverWindow) || !_hoverWindow.HasFocus())
    { _numberedPageSeconds = 0; return; }
    if (!double.IsFinite(delta) || delta <= 0) return;
    // Explicit native policy, not an observed original cadence or counter carry:
    // reset at request, 7 ticks per phase, 60 ticks/s, at most 60 catch-up ticks/frame.
    _numberedPageSeconds = Math.Min(1.0, _numberedPageSeconds + delta);
    int ticks = Math.Min(MaxNumberedPageTicksPerFrame,
      (int)Math.Floor(_numberedPageSeconds * NumberedPageUiRate));
    _numberedPageSeconds -= ticks / NumberedPageUiRate;
    for (int tick = 0; tick < ticks && _numberedPagePhase != NumberedPagePhase.None; tick++)
      StepNumberedPageTransition(OrdinaryNumberedPageDuration);
  }

  private void RequestNumberedPage(int page, int direction)
  {
    if (page < 0 || page >= 10 || direction is < -1 or > 1 || !OwnsPicker() ||
      _numberedPagePhase != NumberedPagePhase.None) return;
    if (page == _pageNum) { SynchronizeNumberedPageTabs(page); return; }
    ClearPickerSound();
    _requestedPage = page;
    if (!CanAnimateNumberedPages() || !CaptureNumberedPageVisuals())
    {
      // Unqualified modes/components and unexpected transforms keep the
      // existing immediate binder rather than enabling a guessed transition.
      _pageNum = page;
      SynchronizeNumberedPageTabs(page);
      UpdatePage();
      return;
    }
    _numberedPageDirection = direction;
    _numberedPageCounter = 0; _numberedPageSeconds = 0;
    _numberedPagePhase = NumberedPagePhase.Outgoing;
    // Original settled processing clears 4a9 before these tab/footer requests.
    // Do not recompute pointer hover until the next settled native update.
    _numberedHover.Hide();
    LockNumberedPageInput();
    SynchronizeNumberedPageTabs(page);
  }

  public override void Close()
  {
    EndNumberedPageTransition(false);
    base.Close();
  }

  public override void FaseClose()
  {
    EndNumberedPageTransition(false);
    if (IsTopPage(this)) base.FaseClose();
  }

  public override void OnCloseAnimationFinished()
  {
    if (IsTopPage(this)) base.OnCloseAnimationFinished();
  }

  // Own Base/Special settled selector paths use cue9211; native pointer
  // ownership is deliberately independent of card validity and backend IO.
  private AudioStream _pickerHoverStream, _pickerPageClickStream;
  private Wa2Button _pickerSoundPrevious;
  private Wa2Button[] _pickerFooterButtons;
  private ulong _pickerMotionRevision, _pickerSoundRevision;

  private bool PickerSoundInputAvailable() => _pickerTabButtons != null &&
    _numberedPagePhase == NumberedPagePhase.None && OwnsPicker() &&
    GodotObject.IsInstanceValid(_pickerControlsWindow) && _pickerControlsWindow.HasFocus();

  private void ClearPickerSound()
  {
    _pickerSoundPrevious = null;
    _pickerSoundRevision = _pickerMotionRevision;
  }

  private void RefreshOriginalPickerSound()
  {
    if (!PickerSoundInputAvailable() || !_pickerControlsPointerKnown)
    {
      ClearPickerSound();
      return;
    }
    Wa2Button selected = null;
    // The original enumerates all ten rectangles, including empty cards.
    // Disabled/hidden native controls never acquire an audio selection.
    for (int i = 0; i < DataSlots.GetChildCount(); i++)
    {
      var button = DataSlots.GetChild<Wa2Button>(i);
      if (PickerControlsPointerHits(button)) { selected = button; break; }
    }
    if (selected == null)
      foreach (var button in _pickerTabButtons)
        if (PickerControlsPointerHits(button)) { selected = button; break; }
    if (selected == null && PickerControlsPointerHits(ExitBtn)) selected = ExitBtn;
    if (selected == null && _pickerFooterButtons != null)
      foreach (var button in _pickerFooterButtons)
        if (PickerControlsPointerHits(button)) { selected = button; break; }
    if (selected == null && _quickButton != null && PickerControlsPointerHits(_quickButton))
      selected = _quickButton;
    bool moved = _pickerMotionRevision != _pickerSoundRevision;
    _pickerSoundRevision = _pickerMotionRevision;
    if (moved && selected != null && selected != _pickerSoundPrevious)
    {
      _pickerHoverStream ??= ResourceLoader.Load<AudioStream>("res://assets/se/SE_9211.wa2wav");
      _engine.SoundMgr.PlaySysSe(_pickerHoverStream);
    }
    _pickerSoundPrevious = selected;
  }

  // Original-backed presentation for this picker only. The inherited
  // BasePage Exit action and every existing page/backend callback stay owners.
  private Wa2Button[] _pickerTabButtons;
  private AtlasTexture[] _pickerTabNormal, _pickerTabSelected, _pickerTabHover;
  private AtlasTexture _pickerExitNormal, _pickerExitHover;
  private Window _pickerControlsWindow;
  private Vector2 _pickerControlsPointer;
  private bool _pickerControlsPointerKnown;

  private static Texture2D PickerRawAtlas(string path, Vector2I extent)
  {
    // UI atlas pixels are independent of the active story EffectMode.
    byte[] bytes = Wa2Resource.LoadFileBuffer(path);
    using var image = new Image();
    if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok || image.GetSize() != extent)
      throw new System.IO.InvalidDataException("Original picker atlas unavailable: " + path);
    return EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), path);
  }

  private void CreateOriginalPickerControls()
  {
    if (_pickerTabButtons != null || !NativePlayerMode.Enabled ||
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") is not ("base" or "special") ||
        _engine.Lang != Wa2EngineMain.Language.JP) return;
    // One-time setup belongs to Open(), after ordinary archive initialization.
    // The direct-resource host also preloads the catalogue before main.tscn;
    // this later lifetime does not assert an observed child-Ready failure.
    // Both exact archive parents were independently measured: 640x96 and56x72.
    var tabs = PickerRawAtlas("sys_01021.tga", new Vector2I(640, 96));
    var exit = PickerRawAtlas("sys_09100.tga", new Vector2I(56, 72));
    if (Tabs.GetChildCount() != 10)
      throw new InvalidOperationException("Unexpected original picker tab count");
    Tabs.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
    Tabs.Position = new Vector2(624, 72);
    Tabs.Size = new Vector2(640, 32);
    Tabs.Scale = Vector2.One;
    Tabs.PivotOffset = Vector2.Zero;
    _pickerPageClickStream = Tabs.GetChild<Wa2Button>(0).ClickStream;
    _pickerTabButtons = new Wa2Button[10];
    _pickerTabNormal = new AtlasTexture[10];
    _pickerTabSelected = new AtlasTexture[10];
    _pickerTabHover = new AtlasTexture[10];
    for (int i = 0; i < 10; i++)
    {
      var button = Tabs.GetChild<Wa2Button>(i);
      // Retain the same ten Toggle/ButtonGroup owners and their existing
      // callbacks; their texture fallback cannot override source row priority.
      button.IgnoreTextureSize = true;
      button.CustomMinimumSize = new Vector2(64, 32);
      _pickerTabButtons[i] = button;
      _pickerTabSelected[i] = Slice(tabs, new Rect2(64 * i, 0, 64, 32));
      _pickerTabHover[i] = Slice(tabs, new Rect2(64 * i, 32, 64, 32));
      _pickerTabNormal[i] = Slice(tabs, new Rect2(64 * i, 64, 64, 32));
    }
    _pickerExitNormal = Slice(exit, new Rect2(0, 0, 56, 24));
    _pickerExitHover = Slice(exit, new Rect2(0, 24, 56, 24));
    // The inherited pressed texture (row48) and ButtonDown->Close path stay
    // untouched. Their draw lifetime is not accepted as an original held state.
    _pickerControlsWindow = GetWindow();
    _pickerControlsWindow.MouseExited += ClearPickerControlsPointer;
    _pickerControlsWindow.SizeChanged += ClearPickerControlsPointer;
    _pickerControlsWindow.FocusExited += ClearPickerControlsPointer;
    ApplyPickerControlArt(-1, false);
  }

  private void ApplyPickerControlArt(int hoveredTab, bool exitHovered)
  {
    if (_pickerTabButtons == null) return;
    for (int i = 0; i < _pickerTabButtons.Length; i++)
    {
      // The current page wins, including when its own rectangle is hovered.
      int selectedPage = _numberedPagePhase == NumberedPagePhase.None ? _pageNum : _requestedPage;
      var texture = i == selectedPage ? _pickerTabSelected[i] :
        i == hoveredTab ? _pickerTabHover[i] : _pickerTabNormal[i];
      var button = _pickerTabButtons[i];
      // Page activation uses9015 only for an actual page change.
      button.ClickStream = i == selectedPage ? null : _pickerPageClickStream;
      button.TextureNormal = texture;
      button.TextureHover = texture;
      button.TexturePressed = texture;
    }
    var exitTexture = exitHovered ? _pickerExitHover : _pickerExitNormal;
    ExitBtn.TextureNormal = exitTexture;
    ExitBtn.TextureHover = exitTexture;
  }

  private void ClearPickerControlsPointer()
  {
    ClearPickerSound();
    _pickerControlsPointerKnown = false;
    ApplyPickerControlArt(-1, false);
  }

  private void DisconnectPickerControlsPointer()
  {
    if (!GodotObject.IsInstanceValid(_pickerControlsWindow)) return;
    _pickerControlsWindow.MouseExited -= ClearPickerControlsPointer;
    _pickerControlsWindow.SizeChanged -= ClearPickerControlsPointer;
    _pickerControlsWindow.FocusExited -= ClearPickerControlsPointer;
  }

  private void TrackPickerControlsPointer(InputEvent input)
  {
    if (_pickerTabButtons == null || !GodotObject.IsInstanceValid(_pickerControlsWindow) ||
        input is not InputEventMouse mouse ||
        input is not InputEventMouseMotion && input is not InputEventMouseButton ||
        mouse.WindowId != _pickerControlsWindow.GetWindowId() ||
        !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
    if (!PickerSoundInputAvailable()) ClearPickerSound();
    else if (input is InputEventMouseButton)
      _pickerSoundRevision = _pickerMotionRevision; // Consume motion; retain the current row.
    else if (input is InputEventMouseMotion motion &&
      float.IsFinite(motion.Relative.X) && float.IsFinite(motion.Relative.Y) &&
      motion.Relative != Vector2.Zero &&
      (!_pickerControlsPointerKnown || mouse.Position != _pickerControlsPointer))
      _pickerMotionRevision++;
    _pickerControlsPointer = mouse.Position;
    _pickerControlsPointerKnown = true;
  }

  private bool PickerControlsPointerHits(Wa2Button button)
  {
    if (button.Disabled || !button.IsVisibleInTree() || button.MouseFilter == MouseFilterEnum.Ignore)
      return false;
    var transform = button.GetGlobalTransformWithCanvas();
    float determinant = transform.Determinant();
    if (!float.IsFinite(determinant) || determinant == 0) return false;
    Vector2 point = transform.AffineInverse() * _pickerControlsPointer;
    return float.IsFinite(point.X) && float.IsFinite(point.Y) &&
      new Rect2(Vector2.Zero, button.Size).HasPoint(point);
  }

  private void RefreshOriginalPickerControls()
  {
    if (_pickerTabButtons == null) return;
    int hovered = -1;
    bool exitHovered = false;
    // Existing picker admission stays authoritative. Native window guards
    // protect ownership; they do not redefine the original availability flag.
    if (OwnsPicker() && _pickerControlsPointerKnown &&
        GodotObject.IsInstanceValid(_pickerControlsWindow) && _pickerControlsWindow.HasFocus())
    {
      for (int i = 0; i < _pickerTabButtons.Length; i++)
        if (PickerControlsPointerHits(_pickerTabButtons[i])) { hovered = i; break; }
      exitHovered = PickerControlsPointerHits(ExitBtn);
    }
    ApplyPickerControlArt(hovered, exitHovered);
  }

  private void CreateOriginalNumberedHover()
  {
    string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
    if (component is not ("base" or "special") ||
        _engine.Lang != Wa2EngineMain.Language.JP) return;
    // Both original Japanese numbered-card grids and hit rectangles use this
    // geometry and overlay role. Keep logical slots/backend unchanged.
    DataSlots.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
    DataSlots.Position = new Vector2(8, 112);DataSlots.Size = new Vector2(1264, 480);
    _numberedHover = new TextureRect { Name = "OriginalNumberedHover", Visible = false,
      Size = new Vector2(632, 96), MouseFilter = MouseFilterEnum.Ignore,
      ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
      StretchMode = TextureRect.StretchModeEnum.Scale };
    AddChild(_numberedHover);
    // Keep the independent native latest-save marker above this overlay.
    MoveChild(_numberedHover, NewDataTexture.GetIndex());
    _hoverWindow = GetWindow();
    _hoverWindow.MouseExited += ClearNumberedHoverPointer;
    _hoverWindow.SizeChanged += ClearNumberedHoverPointer;
    _hoverWindow.FocusExited += ClearNumberedHoverPointer;
  }
  private void ClearNumberedHoverPointer()
  {
    _hoverPointerKnown = false;_numberedHover?.Hide();
  }
  public override void _ExitTree()
  {
    EndNumberedPageTransition(false);
    DisconnectPickerControlsPointer();
    if (GodotObject.IsInstanceValid(_hoverWindow))
    {
      _hoverWindow.MouseExited -= ClearNumberedHoverPointer;
      _hoverWindow.SizeChanged -= ClearNumberedHoverPointer;
      _hoverWindow.FocusExited -= ClearNumberedHoverPointer;
    }
  }
  public override void _Input(InputEvent input)
  {
    if (_numberedPagePhase != NumberedPagePhase.None && OwnsPicker() &&
      input is InputEventFromWindow windowInput && GodotObject.IsInstanceValid(_hoverWindow) &&
      windowInput.WindowId == _hoverWindow.GetWindowId() &&
      (input is InputEventKey { Pressed: true } ||
       input is InputEventMouseButton { Pressed: true }))
    {
      GetViewport().SetInputAsHandled();
      return;
    }
    TrackPickerControlsPointer(input);
    if (_numberedHover == null || input is not InputEventMouse mouse ||
        input is not InputEventMouseMotion && input is not InputEventMouseButton ||
        mouse.WindowId != _hoverWindow.GetWindowId() ||
        !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
    _hoverPointer = mouse.Position;_hoverPointerKnown = true;
  }
  public override void _Process(double delta)
  {
    RefreshOriginalPickerControls();
    RefreshOriginalPickerSound();
    bool wasTransitioning = _numberedPagePhase != NumberedPagePhase.None;
    AdvanceNumberedPageClock(delta);
    if (wasTransitioning || _numberedHover == null) return;
    _numberedHover.Hide();
    if (!OwnsPicker() || !_hoverPointerKnown || !_hoverWindow.HasFocus()) return;
    var transform = GetGlobalTransformWithCanvas();
    float determinant = transform.Determinant();
    if (!float.IsFinite(determinant) || determinant == 0) return;
    Vector2 point = transform.AffineInverse() * _hoverPointer;
    if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) ||
        !new Rect2(8, 112, 1264, 480).HasPoint(point)) return;
    int column = (int)(point.X - 8) / 632, row = (int)(point.Y - 112) / 96;
    _numberedHover.Position = new Vector2(8 + 632 * column, 112 + 96 * row);
    _numberedHover.Show(); // Empty cards still hover; Load validity stays separate.
  }

  private void CreateOriginalFooter()
  {
    // Base original constructor/control measurements. Physical hover/press
    // timing and Special original agreement remain separate live comparisons.
    _footerAtlas = OriginalTexture("sys_01022");
    PageBottom = new TextureRect {
      Name = "OriginalSaveLoadPageCaption", Position = new Vector2(496, 608),
      Size = new Vector2(288, 40), MouseFilter = MouseFilterEnum.Ignore
    };
    AddChild(PageBottom);
    _pickerFooterButtons = new Wa2Button[2];
    for (int index = 0; index < 2; index++)
    {
      int offset = index == 0 ? 9 : 1;
      int sourceY = index * 64;
      var button = new Wa2Button {
        Name = index == 0 ? "OriginalSaveLoadPreviousPage" : "OriginalSaveLoadNextPage",
        Position = new Vector2(index == 0 ? 440 : 792, 600),
        Size = new Vector2(48, 64), IgnoreTextureSize = true,
        StretchMode = TextureButton.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None,
        TextureNormal = Slice(_footerAtlas, new Rect2(0, sourceY, 48, 64)),
        TextureHover = Slice(_footerAtlas, new Rect2(48, sourceY, 48, 64)),
        TexturePressed = Slice(_footerAtlas, new Rect2(96, sourceY, 48, 64)),
        TextureFocused = null, ClickStream = Tabs.GetChild<Wa2Button>(0).ClickStream
      };
      _pickerFooterButtons[index] = button;
      button.ButtonDown += () => ChangeFooterPage(offset);
      AddChild(button);
    }

    // Reuse the actual native dialogue status atlas. The original texture268
    // variant selector is not yet authenticated by these Base measurements.
    if (Wa2EngineMain.Engine.AdvMain.IsReadTexture.Texture is not AtlasTexture status)
      throw new System.IO.InvalidDataException("Quick-data panel atlas unavailable");
    _quickPanelAtlas = status.Atlas;
    _quickTile = new Control { Name = "OriginalLoadQuickData", Visible = false,
      Position = new Vector2(16, 608), Size = new Vector2(320, 56),
      MouseFilter = MouseFilterEnum.Ignore };
    _quickPanel = new TextureRect { Name = "Panel", Size = new Vector2(320, 56),
      MouseFilter = MouseFilterEnum.Ignore,
      Texture = Slice(_quickPanelAtlas, new Rect2(0, 176, 320, 56)) };
    _quickTile.AddChild(_quickPanel);
    _quickTile.AddChild(new TextureRect { Name = "QuickLabel",
      Position = new Vector2(0, -16), Size = new Vector2(112, 16),
      Texture = OriginalTexture("sys_02031"), MouseFilter = MouseFilterEnum.Ignore });
    Texture2D hover = OriginalTexture("sys_02030");
    _quickButton = new Wa2Button { Name = "QuickDataLoad", Size = new Vector2(320, 56),
      IgnoreTextureSize = true, StretchMode = TextureButton.StretchModeEnum.Scale,
      MouseFilter = MouseFilterEnum.Ignore, FocusMode = FocusModeEnum.None,
      TextureHover = Slice(hover, new Rect2(0, 0, 320, 56)),
      TexturePressed = Slice(hover, new Rect2(0, 0, 320, 56)),
      TextureFocused = null, ClickStream = Tabs.GetChild<Wa2Button>(0).ClickStream };
    _quickButton.ButtonDown += OnQuickDataDown;
    _quickThumbnail = new TextureRect { Name = "Thumbnail", Position = new Vector2(24, 6),
      Size = new Vector2(64, 36), MouseFilter = MouseFilterEnum.Ignore,
      ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
      StretchMode = TextureRect.StretchModeEnum.Scale };
    _quickTile.AddChild(_quickThumbnail);
    _quickDate = new Label { Name = "SavedDate", Position = new Vector2(96, 8),
      Size = new Vector2(224, 16), MouseFilter = MouseFilterEnum.Ignore };
    _quickDate.AddThemeFontSizeOverride("font_size", 16);
    _quickTile.AddChild(_quickDate);
    // Descriptor51 has font28/crop34/cell40, 22 columns and one line.
    // The original wraps its byte-limited summary in F10. Its scene origin
    // (106,628) plus the existing native 4px compensation is local (94,24).
    _quickSentence = new Wa2Label { Name = "FirstSentence", Visible = false,
      Position = new Vector2(94, 24), ParserOrigin = Vector2I.Zero,
      FontSize = 28, DescriptorFontSize = 28, BodySourceSize = 34, Rect1Size = 40,
      MaxChars = 22, MaxLines = 1, LineSpacing = 0, ParagraphSpacing = 0,
      Shadow = false, Color = Colors.White, Segment = -1,
      TextureFilter = CanvasItem.TextureFilterEnum.Linear };
    _quickTile.AddChild(_quickSentence);
    // The hover border and folder badge are foreground artwork. The badge
    // overlaps the thumbnail, which must not cover it.
    _quickTile.AddChild(_quickButton);
    // Both Japanese quick-date consumers use the qualified original sprite
    // atlas. The quick label uses its measured whole texture. Text/source limitations
    // stay separate from full-core quick-load validation and live pixel parity.
    AddChild(_quickTile);
  }

  private void ChangeFooterPage(int offset)
  {
    if (!OwnsPicker()) return;
    RequestNumberedPage((_pageNum + offset) % 10, offset == 9 ? 1 : -1);
  }

  private void ShowQuickDate(DateTime saved)
  {
    if (OS.GetEnvironment("WA2_TRIAL_COMPONENT") is not ("base" or "special") ||
        _engine.Lang != Wa2EngineMain.Language.JP)
    {
      _quickDateSprite?.Hide();
      _quickDate.Show();
      return;
    }
    _quickDate.Hide();
    // Optional font setup runs after preview availability. Its failure must
    // not invalidate the thumbnail, quick tile or full-core load preflight.
    try
    {
      if (_quickDateSprite == null)
      {
        _quickDateSprite = new OriginalQuickDate { Name = "OriginalQuickSavedDate",
          Position = new Vector2(96, 8), Visible = false };
        _quickTile.AddChild(_quickDateSprite);
        _quickTile.MoveChild(_quickDateSprite, _quickButton.GetIndex());
      }
      _quickDateSprite.SetDate(saved);
      _quickDateSprite.Show();
    }
    catch (Exception)
    {
      _quickDateSprite?.Hide();
    }
  }

  private void RefreshQuickPreview()
  {
    _quickTile.Visible = _mode == DataMode.Load;
    _quickPreviewAvailable = false;
    _quickButton.Disabled = true;
    _quickThumbnail.Texture = null;
    _quickThumbnail.Hide();_quickDate.Hide();
    _quickDateSprite?.Hide();
    _quickSentence.SetText("");_quickSentence.Hide();
    _quickPanel.Texture = Slice(_quickPanelAtlas, new Rect2(0, 176, 320, 56));
    if (_mode != DataMode.Load) return;
    // Explicit-path, display-only bounded prefix read. It does not decode or
    // accept a core, apply a load, write a save, or affect the numbered NEW mark.
    try
    {
      if (!_engine.GameSav.HasQuickSave) return;
      string path = _engine.GameSav.QuickPath;
      using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
      byte[] prefix = SceneSaveReader.ReadPreview(file);
      if (prefix == null || !SceneSaveReader.TryPreviewDate(prefix, out DateTime saved) ||
          BinaryPrimitives.ReadInt32LittleEndian(prefix.AsSpan(8, 4)) != (int)saved.DayOfWeek) return;
      byte[] pixels = prefix.AsSpan(SceneSaveReader.TimestampBytes, SceneSaveReader.ThumbnailBytes).ToArray();
      using var image = Image.CreateFromData(256, 144, false, Image.Format.Rgb8, pixels);
      _quickThumbnail.Texture = EnhancedArtwork.PreparePreview(image, ImageTexture.CreateFromImage(image));
      _quickDate.Text = saved.ToString("yyyy MM/dd HH:mm", CultureInfo.InvariantCulture);
      _quickPanel.Texture = Slice(_quickPanelAtlas, new Rect2(0, 232, 320, 56));
      _quickThumbnail.Show();
      _quickPreviewAvailable = true;
      _quickButton.Disabled = false;
      ShowQuickDate(saved);
      // Summary decoding/rendering is optional display data, independent of
      // the established date/thumbnail and the actual load's core preflight.
      try
      {
        if (TryQuickSummary(prefix.AsSpan(SceneSaveReader.PreviewBytes - 1024), out var summary))
        {
          _quickSentence.SetEncodedText(summary);
          _quickSentence.Show();
        }
      }
      catch (Exception)
      {
        _quickSentence.Hide();
        _quickSentence.Clear();
      }
    }
    catch (Exception)
    {
      // Malformed preview stays empty and non-actionable; a valid-looking
      // preview never substitutes for the actual load's full core preflight.
      _quickPreviewAvailable = false;
      _quickButton.Disabled = true;
      _quickPanel.Texture = Slice(_quickPanelAtlas, new Rect2(0, 176, 320, 56));
      _quickThumbnail.Texture = null;
      _quickThumbnail.Hide();_quickDate.Hide();
      _quickDateSprite?.Hide();
      _quickSentence.SetText("");_quickSentence.Hide();
    }
  }

  internal static bool TryQuickSummary(ReadOnlySpan<byte> nativeField, out JapaneseTextSource summary)
  {
    summary = null;
    if (nativeField.Length != 1024) return false;
    int end = 0;
    while (end < nativeField.Length && (nativeField[end] != 0 || nativeField[end + 1] != 0)) end += 2;
    string text;
    try { text = new System.Text.UnicodeEncoding(false, false, true).GetString(nativeField[..end]); }
    catch (System.Text.DecoderFallbackException) { return false; }
    // The native field is semantic UTF-16, not retained original CP932 bytes.
    // Use only a strict round-tripping canonical spelling; do not invent glyphs
    // for unencodable text or claim recovery of original raw-byte aliases.
    if (!JapaneseTextSource.TryFromText(text, out var source)) return false;
    byte[] encoded = source.CopyBytes();
    if (!string.Equals(JapaneseTextSource.FromBytes(encoded).Text, text, StringComparison.Ordinal)) return false;
    int start = encoded.Length >= 2 && encoded[0] == 0x81 && encoded[1] == 0x40 ? 2 : 0;
    byte[] bytes = new byte[64];
    Array.Copy(encoded, start, bytes, 0, Math.Min(26, encoded.Length - start));
    int cursor = 0, openTags = 0;
    bool truncated = false;
    while (bytes[cursor] != 0)
    {
      byte first = bytes[cursor];
      if (first == 0x0a || first == 0x5c && bytes[cursor + 1] == 0x6e) break;
      // The summary writer's upper bound is DC, unlike the parser's DD bound.
      bool single = first < 0x80 || first >= 0xb1 && first < 0xdd;
      if (single)
      {
        if (first == 0x3c) openTags++;
        else if (first == 0x3e) openTags--;
        if (cursor >= 24) { truncated = true; break; }
        cursor++;
      }
      else
      {
        if (cursor >= 23) { truncated = true; break; }
        cursor += 2;
      }
    }
    // Original summary preparation closes any open tags before its optional
    // CP932 ellipsis. The bounded 26-byte input and 64-byte field contain this.
    while (openTags-- > 0) bytes[cursor++] = 0x3e;
    if (truncated) { bytes[cursor++] = 0x81; bytes[cursor++] = 0x63; }
    // The writer's DD two-byte branch can advance across NUL padding. The
    // original caller then formats this buffer through %s, so its first NUL,
    // not the scanner cursor, bounds the text embedded in the F10 wrapper.
    int summaryLength = 0;
    while (summaryLength < cursor && bytes[summaryLength] != 0) summaryLength++;
    byte[] wrapped = new byte[summaryLength + 5];
    wrapped[0] = 0x3c; wrapped[1] = 0x46; wrapped[2] = 0x31; wrapped[3] = 0x30;
    Array.Copy(bytes, 0, wrapped, 4, summaryLength);
    wrapped[^1] = 0x3e;
    summary = JapaneseTextSource.FromBytes(wrapped);
    return true;
  }

  private void OnQuickDataDown()
  {
    if (_numberedPagePhase != NumberedPagePhase.None || !OwnsPicker() ||
      _mode != DataMode.Load || !_quickPreviewAvailable ||
      !_engine.GameSav.HasQuickSave || _engine.State is not
      (Wa2EngineMain.GameState.TITLE or Wa2EngineMain.GameState.GAME)) return;
    _selectIdx = -1;
    // Picker quick data joins the ordinary Load confirmation. Do not route
    // through ADV's quick button or weaken its separate dialogue owner guard.
    _engine.UiMgr.OpenConfirm(OriginalUiText.Get(OriginalUiMessage.LoadConfirm),
      OriginalUiText.Get(OriginalUiMessage.LoadDone),
      _engine.Prefs.GetConfig("yes_no") == 1, LoadData);
  }
  // public void OnCancelBtnDown()
  // {
  //   Mask.Hide();
  //   ConfirmMessage.Hide();
  // }
  // public void OnConfirmBtnDown()
  // {
  //   if (_mode == DataMode.Save)
  //   {
  //     _engine.GameSav.SaveData(_selectIdx);

  //   }
  //   if (_mode == DataMode.Load && _engine.State == Wa2EngineMain.GameState.TITLE)
  //   {
  //     _engine.SoundMgr.StopBgm();
  //   }
  //   ShowTipMessage();
  //   ConfirmMessage.Hide();
  // }
  public override void _Ready()
  {
    EnhancedFlowTrace.Mark("loadmenu.ready.begin");
    // CancelBtn.ButtonDown += OnCancelBtnDown;
    // ConfirmBtn.ButtonDown += OnConfirmBtnDown;
    EnhancedFlowTrace.Mark("loadmenu.footer.begin");
    CreateOriginalFooter();
    EnhancedFlowTrace.Mark("loadmenu.footer.end");
    base._Ready();
    CreateOriginalNumberedHover();
    for (int i = 0; i < 10; i++)
    {
      int idx = LogicalSlot(i);
      DataSlots.GetChild<Wa2Button>(i).ButtonDown += () => OnDataSlotDown(idx);
    }
    for (int i = 0; i < 10; i++)
    {
      int idx = i;
      Tabs.GetChild<Wa2Button>(i).ButtonDown += () =>
      {
        RequestNumberedPage(idx, 0);
      };
    }
    EnhancedFlowTrace.Mark("loadmenu.ready.end");
  }
  public async void SaveData()
  {
    var confirm = _engine.UiMgr.UIConfirm;
    ulong request = confirm.RequestId;
    LastSaveError=null;
    try { _engine.GameSav.SaveData(_selectIdx); }
    catch (System.Exception error)
    {
      LastSaveError=error.GetType().Name+": "+error.Message;
      GD.Print("Native save failed: ",LastSaveError);
      // Authored native-format diagnostic; existing and pending files remain.
      _engine.UiMgr.UIConfirm.ShowFailure("保存に失敗しました。");
      return;
    }
    await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
    if (!confirm.OwnsRequest(request)) return;
    confirm.Close();
    if (IsTopPage(this)) Close();
  }
  public void OnDataSlotDown(int idx)
  {
    if (_numberedPagePhase != NumberedPagePhase.None || !OwnsPicker())
    {
      return;
    }
    _selectIdx = _pageNum * 10 + idx;
    if (_mode == DataMode.Save)
    {

      _engine.UiMgr.OpenConfirm(OriginalUiText.Get(OriginalUiMessage.OverwriteConfirm), OriginalUiText.Get(OriginalUiMessage.SaveDone), FileAccess.FileExists(GetSavePath(_selectIdx)) && _engine.Prefs.GetConfig("yes_no") == 1, SaveData);

    }
    else if (_mode == DataMode.Load && IsValidSaveData(_selectIdx))
    {
      _engine.UiMgr.OpenConfirm(OriginalUiText.Get(OriginalUiMessage.LoadConfirm), OriginalUiText.Get(OriginalUiMessage.LoadDone), _engine.Prefs.GetConfig("yes_no") == 1, LoadData);
    }

  }
  public async void LoadData()
  {
    EnhancedFlowTrace.Mark("loadmenu.load.begin");
    var confirm = _engine.UiMgr.UIConfirm;
    ulong request = confirm.RequestId;
    Wa2GameSav.PreparedLoad prepared;
    LastLoadError=null;
    try
    {
      if (_selectIdx < -1 || _selectIdx >= 100 || (_selectIdx == -1 && _mode != DataMode.Load))
        throw new ArgumentOutOfRangeException(nameof(_selectIdx));
      EnhancedFlowTrace.Mark("loadmenu.load.prepare.begin");
      prepared = _selectIdx == -1 ? _engine.GameSav.PrepareQuickLoad() :
        _engine.GameSav.PrepareLoad(_selectIdx);
      EnhancedFlowTrace.Mark("loadmenu.load.prepare.end");
    }
    catch (System.Exception error)
    {
      ShowLoadFailure(error);
      return;
    }
    if (_engine.State == Wa2EngineMain.GameState.TITLE)
    {
      var title = _engine.UiMgr.TitleMenu;
      if (!confirm.OwnsRequest(request)) return;
      if (!title.TryBeginLoadTransition())
      {
        LastLoadError = "Title transition no longer available";
        confirm.ShowFailure("読み込みに失敗しました。");
        return;
      }
      try
      {
        EnhancedFlowTrace.Mark("loadmenu.load.title_branch");
        _engine.SoundMgr.StopBgm();
        EnhancedFlowTrace.Mark("loadmenu.load.intentional_wait.begin");
        await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
        EnhancedFlowTrace.Mark("loadmenu.load.intentional_wait.end");
        if (_engine.State != Wa2EngineMain.GameState.TITLE || !confirm.OwnsRequest(request)) return;
        EnhancedFlowTrace.Mark("loadmenu.load.picker_close.begin");
        confirm.Close();
        if (!IsTopPage(this)) return;
        Close();
        var pickerFinished = await ToSignal(AnimationPlayer, AnimationMixer.SignalName.AnimationFinished);
        if (pickerFinished.Length != 1 || pickerFinished[0].AsStringName() != "close" ||
            !IsTopPage(title) || _engine.State != Wa2EngineMain.GameState.TITLE) return;
        EnhancedFlowTrace.Mark("loadmenu.load.picker_close.end");
        EnhancedFlowTrace.Mark("loadmenu.load.title_close.begin");
        title.AnimationPlayer.Play("close");
        var titleFinished = await ToSignal(title.AnimationPlayer, AnimationMixer.SignalName.AnimationFinished);
        if (titleFinished.Length != 1 || titleFinished[0].AsStringName() != "close" ||
            !IsTopPage(title) || _engine.State != Wa2EngineMain.GameState.TITLE) return;
        EnhancedFlowTrace.Mark("loadmenu.load.title_close.end");
      }
      finally { title.EndLoadTransition(); }
      if (_engine.GameSav.TryApplyPlayerLoad(prepared, fromTitle: true) is Exception error)
      {
        ShowLoadFailure(error);
        return;
      }
    }
    else if (_engine.State == Wa2EngineMain.GameState.GAME)
    {
      EnhancedFlowTrace.Mark("loadmenu.load.game_branch");
      if (_engine.GameSav.TryApplyPlayerLoad(prepared) is Exception error)
      {
        ShowLoadFailure(error);
        return;
      }
      EnhancedFlowTrace.Mark("loadmenu.load.intentional_wait.begin");
      await ToSignal(GetTree().CreateTimer(1), SceneTreeTimer.SignalName.Timeout);
      EnhancedFlowTrace.Mark("loadmenu.load.intentional_wait.end");
      if (_engine.State != Wa2EngineMain.GameState.GAME || !confirm.OwnsRequest(request)) return;
      confirm.Close();
      if (IsTopPage(this)) Close();

    }
    EnhancedFlowTrace.Mark("loadmenu.load.end");
  }

  private void ShowLoadFailure(Exception error)
  {
    LastLoadError = error.GetType().Name + ": " + error.Message;
    GD.Print("Native save rejected: ", LastLoadError);
    _engine.UiMgr.UIConfirm.ShowFailure("読み込みに失敗しました。");
  }

  public void Open(DataMode mode)
  {
    EnhancedFlowTrace.Mark("loadmenu.open.begin");
    ClearPickerSound();
    EndNumberedPageTransition(false);
    EnhancedFlowTrace.Mark("loadmenu.picker_controls.begin");
    CreateOriginalPickerControls();
    EnhancedFlowTrace.Mark("loadmenu.picker_controls.end");
    base.Open();
    _mode = mode;
    if (_numberedHover != null)
      _numberedHover.Texture = Slice(OriginalTexture(mode == DataMode.Save ? "sys_01011" : "sys_02011"),
        new Rect2(0, 0, 632, 96));
    PageBottom.Texture = Slice(_footerAtlas, new Rect2(144, mode == DataMode.Load ? 40 : 0, 288, 40));
    EnhancedFlowTrace.Mark("loadmenu.quick_preview.begin");
    RefreshQuickPreview();
    EnhancedFlowTrace.Mark("loadmenu.quick_preview.end");
    Tabs.GetChild<Wa2Button>(_pageNum).ButtonPressed = true;
    if (_mode == DataMode.Save)
    {
      PageTop.Texture = ResourceLoader.Load<Texture2D>("res://assets/grp/sys_01000.wa2tex");
    }
    else
    {
      PageTop.Texture = ResourceLoader.Load<Texture2D>("res://assets/grp/sys_02000.wa2tex");
    }
    _newDataIdx = GetNewDataIdx();
    UpdatePage();
    EnhancedFlowTrace.Mark("loadmenu.open.end");
  }

  public void UpdatePage()
  {
    EnhancedFlowTrace.Mark("loadmenu.page_list.begin");
    _numberedHover?.Hide();
    for (int i = 0; i < 10; i++)
    {
      DataSlots.GetChild<DataSlot>(i).Update(_pageNum * 10 + LogicalSlot(i));
    }
    if (_newDataIdx >= 0 && _newDataIdx / 10 == _pageNum)
    {
      NewDataTexture.Show();
      int posIdx = _newDataIdx % 10;
      NewDataTexture.Position = new Vector2(190 + 632 * (posIdx / 5), 174 + 96 * (posIdx % 5));
    }
    else
    {
      NewDataTexture.Hide();
    }
    EnhancedFlowTrace.Mark("loadmenu.page_list.end");
  }
  public int GetNewDataIdx()
  {
    EnhancedFlowTrace.Mark("loadmenu.scan_slots.begin");
    int idx = FindNewestNumberedSlot(_engine.SavPath);
    EnhancedFlowTrace.Mark("loadmenu.scan_slots.end");
    return idx;
  }

  internal static int FindNewestNumberedSlot(string savePath)
  {
    // Use one directory listing to skip absent slots. Timestamp and extent
    // still come from a fresh open of each canonical slot path.
    bool[] listed = ListNumberedSlots(savePath);
    DateTime newest = default;
    int idx = -1;
    for (int i = 0; i < 100; i++)
    {
      if (listed != null && !listed[i]) continue;
      string path = GetSavePath(savePath, i);
      if (listed == null && !FileAccess.FileExists(path)) continue;
      using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
      if (!SceneSaveReader.HasSlotExtent(file)) continue;
      if (SceneSaveReader.TryPreviewDate(file.GetBuffer(SceneSaveReader.TimestampBytes), out DateTime saved) &&
          (idx < 0 || saved > newest))
      {
        idx = i;
        newest = saved;
      }
    }
    return idx;
  }

  private static bool[] ListNumberedSlots(string savePath)
  {
    // The profile has at most 100 numbered slots. Keep the fallback bounded
    // for unusually large directories or platform-specific Unicode aliases.
    if (!savePath.EndsWith('/') && !savePath.EndsWith(System.IO.Path.DirectorySeparatorChar)) return null;
    var listed = new bool[100];
    try
    {
      int entries = 0;
      string directory = ProjectSettings.GlobalizePath(savePath);
      foreach (string path in System.IO.Directory.EnumerateFiles(directory))
      {
        if (++entries > 1024) return null;
        ReadOnlySpan<char> name = System.IO.Path.GetFileName(path);
        foreach (char c in name) if (c > 127) return null;
        if (name.Length != 9 || !name[..3].Equals("sav", StringComparison.OrdinalIgnoreCase) ||
            !name[5..].Equals(".sav", StringComparison.OrdinalIgnoreCase)) continue;
        int tens = name[3] - '0', ones = name[4] - '0';
        if ((uint)tens < 10 && (uint)ones < 10) listed[tens * 10 + ones] = true;
      }
      return listed;
    }
    catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
      return null;
    }
  }

  private static string GetSavePath(string savePath, int idx) => savePath + string.Format("sav{0:D2}.sav", idx);
  private string GetSavePath(int idx) => GetSavePath(_engine.SavPath, idx);

  public bool IsValidSaveData(int idx)
  {
    if (idx < 0 || idx >= 100)
    {
      return false;
    }

    string path = GetSavePath(idx);
    if (!FileAccess.FileExists(path))
    {
      return false;
    }

    using var file = FileAccess.Open(path, FileAccess.ModeFlags.Read);
    return SceneSaveReader.HasSlotExtent(file);
  }
}
