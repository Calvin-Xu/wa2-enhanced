// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified to isolate history voice replay from live dialogue accumulation.
using System;
using System.Collections.Generic;
using System.Security.Cryptography.X509Certificates;
using Godot;
public partial class BackLogMenu : BasePage
{
  [Export]
  public VBoxContainer BackLogItems;
  [Export]
  public VScrollBar ScrollBar;
  public List<VoiceInfo> VoiceInfos;
  public int VoiceIdx = 0;
  private const double RowPixels = 160;
  private const double VisiblePixels = RowPixels * 4;
  private Control _pixelClip;
  private BackLogItem _fifthRow;
  private bool _pixelScroll;
  private bool _configuringScroll;
  private int _firstBoundRow = -1;
  private double _originalStep, _originalPage;
  private float _originalCustomStep;
  private bool _originalRounded;
  public override void _Ready()
  {
    base._Ready();
    Modulate = new Color(1, 1, 1, 1);
    Scale = new Vector2(1, 1);
    ConfigureOriginalBaseLayout();
    ConfigureScrollArrowStates("increment");
    ConfigureScrollArrowStates("decrement");
    ConfigureScrollGrabberStyles(ScrollBar);
    _originalStep = ScrollBar.Step;
    _originalPage = ScrollBar.Page;
    _originalCustomStep = ScrollBar.CustomStep;
    _originalRounded = ScrollBar.Rounded;
    ScrollBar.ValueChanged += OnScrollBarValChanged;
    EnhancedRuntime.Changed += OnEnhancedChanged;
    _engine.SoundMgr.GetVoicePlayer(0).Finished += OnVoiceFinished;
    for (int i = 0; i < 4; i++)
    {
      BackLogItem item = BackLogItems.GetChild<BackLogItem>(i);
      ConnectVoiceRow(item);
    }

  }
  public override void _ExitTree() => EnhancedRuntime.Changed -= OnEnhancedChanged;
  private void ConnectVoiceRow(BackLogItem item)
  {
    item.VoiceBtn.ButtonDown += () => { VoiceIdx = 0; VoiceInfos = item.VoiceInfos; };
  }
  private void EnsurePixelRows()
  {
    if (_pixelClip != null) return;
    Vector2 origin = BackLogItems.Position;
    _pixelClip = new Control { Name = "EnhancedHistoryClip", Position = origin,
      Size = new Vector2(BackLogItems.Size.X, (float)VisiblePixels),
      MouseFilter = MouseFilterEnum.Ignore, ClipContents = true };
    AddChild(_pixelClip);
    BackLogItems.Reparent(_pixelClip, false);
    BackLogItems.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
    BackLogItems.Position = Vector2.Zero;
    // The fifth row fills the exposed bottom edge between whole-entry offsets.
    // It remains a normal child so clipping also applies to the voice hitbox.
    var originalRow = BackLogItems.GetChild<BackLogItem>(0);
    _fifthRow = (BackLogItem)originalRow.Duplicate((int)(Node.DuplicateFlags.Scripts | Node.DuplicateFlags.UseInstantiation));
    // Runtime duplication does not remap the C# exported child references.
    // Resolve them within the new subtree before its _Ready callback runs.
    _fifthRow.VoiceBtn = _fifthRow.GetNode<Wa2Button>(originalRow.GetPathTo(originalRow.VoiceBtn));
    _fifthRow.NmaeLabel = _fifthRow.GetNode<Wa2Label>(originalRow.GetPathTo(originalRow.NmaeLabel));
    _fifthRow.TextLabel = _fifthRow.GetNode<Wa2Label>(originalRow.GetPathTo(originalRow.TextLabel));
    _fifthRow.Name = "EnhancedHistoryFifthRow";
    BackLogItems.AddChild(_fifthRow);
    ConnectVoiceRow(_fifthRow);
  }
  private void ConfigureScrollMode(bool newest)
  {
    _configuringScroll = true;
    double oldRow = _pixelScroll ? ScrollBar.Value / RowPixels : ScrollBar.Value;
    _pixelScroll = EnhancedRuntime.Enabled;
    if (_pixelScroll) EnsurePixelRows();
    _firstBoundRow = -1;
    if (_pixelClip != null) _pixelClip.ClipContents = _pixelScroll;
    if (_fifthRow != null) _fifthRow.Visible = _pixelScroll;
    ScrollBar.Step = _pixelScroll ? 0 : _originalStep;
    ScrollBar.Rounded = _pixelScroll ? false : _originalRounded;
    ScrollBar.CustomStep = _pixelScroll ? 42 : _originalCustomStep;
    ScrollBar.MaxValue = _pixelScroll ? Math.Max(VisiblePixels, _engine.Backlogs.Count * RowPixels)
      : Math.Max(0, _engine.Backlogs.Count - 4);
    ScrollBar.Page = _pixelScroll ? VisiblePixels : _originalPage;
    double maximum = _pixelScroll ? MaximumPixelOffset() : ScrollBar.MaxValue;
    ScrollBar.SetValueNoSignal(newest ? maximum : Math.Clamp(oldRow * (_pixelScroll ? RowPixels : 1), 0, maximum));
    _configuringScroll = false;
    OnScrollBarValChanged(ScrollBar.Value);
  }
  private double MaximumPixelOffset() => Math.Max(0, _engine.Backlogs.Count * RowPixels - VisiblePixels);
  private void OnEnhancedChanged()
  {
    if (_pixelScroll != EnhancedRuntime.Enabled && _engine != null && IsVisibleInTree() && _engine.UiMgr.UiQueue.Count > 0 &&
        _engine.UiMgr.UiQueue.Peek() == this) ConfigureScrollMode(false);
  }
  private void ConfigureOriginalBaseLayout()
  {
    // Base and Special JP share the observed panel/scroll/grid geometry.
    // Special keeps its existing text positions and descriptor settings.
    string component = OS.GetEnvironment("WA2_TRIAL_COMPONENT");
    if (component is not ("base" or "special") ||
        _engine.Lang != Wa2EngineMain.Language.JP) return;
    var panel = GetNode<TextureRect>("NinePatchRect");
    panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
    panel.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
    panel.Position = new Vector2(216, 0);
    panel.Size = new Vector2(848, 672);
    ScrollBar.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
    ScrollBar.Position = new Vector2(1032, 32);
    ScrollBar.Size = new Vector2(32, 640);
    // This native container reconstructs the original four object rows.
    // Explicit zero separation and 160px minima avoid theme-driven drift.
    BackLogItems.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
    BackLogItems.CustomMinimumSize = new Vector2(848, 640);
    BackLogItems.Position = new Vector2(216, 28);
    BackLogItems.Size = new Vector2(848, 640);
    BackLogItems.AddThemeConstantOverride("separation", 0);
    for (int i = 0; i < 4; i++)
    {
      var item = BackLogItems.GetChild<BackLogItem>(i);
      item.CustomMinimumSize = new Vector2(848, 160);
      item.SizeFlagsVertical = Control.SizeFlags.Fill;
      if (component != "base") continue; // Geometry only; Special text is unchanged.
      // Original type11 renderer passes parser origin (0, paragraph spacing).
      // Keep this local caller inset separate from the scene object origin
      // and the native 4px glyph conversion; rounding uses ParserOrigin first.
      item.NmaeLabel.Position = new Vector2(62, 4);
      item.NmaeLabel.ParserOrigin = Vector2I.Zero;
      item.NmaeLabel.FontSize = 28;
      item.NmaeLabel.DescriptorFontSize = 28;
      item.NmaeLabel.BodySourceSize = 32;
      item.NmaeLabel.Rect1Size = 40;
      item.NmaeLabel.MaxChars = 36;
      item.NmaeLabel.MaxLines = 1;
      item.NmaeLabel.LineSpacing = 2;
      item.NmaeLabel.ParagraphSpacing = 0;
      item.TextLabel.Position = new Vector2(62, 46);
      item.TextLabel.ParserOrigin = new Vector2I(0, 14);
      item.TextLabel.FontSize = 28;
      item.TextLabel.DescriptorFontSize = 28;
      item.TextLabel.BodySourceSize = 32;
      item.TextLabel.Rect1Size = 40;
      item.TextLabel.MaxChars = 28;
      item.TextLabel.MaxLines = 4;
      item.TextLabel.LineSpacing = 0;
      item.TextLabel.ParagraphSpacing = 14;
    }
  }
  public override void _Input(InputEvent @event)
  {
        if (EnhancedLookup.InputBlocked(GetWindow())) return;
    if (_engine == null || !IsVisibleInTree() ||
        _engine.State != Wa2EngineMain.GameState.GAME ||
        _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this ||
        !BacklogScrollInput.OwnsWindow(@event, GetWindow())) return;
    if (_pixelScroll)
    {
      if (@event is InputEventKey navigation && navigation.Pressed && !navigation.Echo)
      {
        if (navigation.Keycode is Key.Backspace or Key.Escape)
        { GetViewport().SetInputAsHandled(); Close(); return; }
        if (navigation.Keycode is Key.Home or Key.End)
        {
          GetViewport().SetInputAsHandled();
          ScrollBar.Value = navigation.Keycode == Key.Home ? 0 : MaximumPixelOffset();
          return;
        }
      }
      if (!BacklogScrollInput.TryMovement(@event, VisiblePixels, out double movement)) return;
      GetViewport().SetInputAsHandled();
      // Momentum at the newest boundary clamps; it must not close the reader
      // and deliver the remaining gesture to ordinary dialogue underneath.
      ScrollBar.Value = Math.Clamp(ScrollBar.Value + movement, 0, MaximumPixelOffset());
      return;
    }
    int direction = 0;
    bool cancel = false;
    if (@event is InputEventMouseButton mouse && mouse.Pressed)
      direction = mouse.ButtonIndex switch {
        MouseButton.WheelUp => -1,
        MouseButton.WheelDown => 1,
        _ => 0
      };
    else if (@event is InputEventKey key && key.Pressed && !key.Echo)
    {
      cancel = key.Keycode == Key.Backspace;
      direction = key.Keycode switch {
        Key.Pageup => -1,
        Key.Pagedown => 1,
        _ => 0
      };
    }
    if (!cancel && direction == 0) return;
    // Original Base handler 0x410430 changes its newest-first offset by one,
    // and closes on a newer step past offset zero. Our scrollbar reverses that
    // ordering, so newest is MaxValue. Platform wheel cadence is still unmeasured.
    // Consume before either mutation or Close, avoiding duplicate GUI delivery
    // or activation of the dialogue revealed by closing this page.
    GetViewport().SetInputAsHandled();
    if (cancel || (direction > 0 && ScrollBar.Value >= ScrollBar.MaxValue))
      Close();
    else
      ScrollBar.Value = Math.Clamp(ScrollBar.Value + direction, ScrollBar.MinValue, ScrollBar.MaxValue);
  }
  private void ConfigureScrollArrowStates(string name)
  {
    if (ScrollBar.GetThemeIcon(name) is not AtlasTexture normal) return;
    // Source-backed candidate: sys_00030 supplies normal/highlight/pressed
    // arrow columns at x0/x32/x64. Preserve each existing y0/y592 arrow row;
    // exact ordinary Wine hover/press behavior remains a live comparison.
    Rect2 region = normal.Region;
    ScrollBar.AddThemeIconOverride(name + "_highlight", new AtlasTexture {
      Atlas = normal.Atlas, Region = new Rect2(32, region.Position.Y, region.Size.X, region.Size.Y),
      FilterClip = true
    });
    ScrollBar.AddThemeIconOverride(name + "_pressed", new AtlasTexture {
      Atlas = normal.Atlas, Region = new Rect2(64, region.Position.Y, region.Size.X, region.Size.Y),
      FilterClip = true
    });
  }
  internal static void ConfigureScrollGrabberStyles(VScrollBar scroll)
  {
    if (scroll.GetThemeStylebox("grabber") is not StyleBoxTexture inherited) return;
    Texture2D atlas = inherited.Texture;
    while (atlas is AtlasTexture region) atlas = region.Atlas;
    if (atlas == null || atlas.GetWidth() != 96 || atlas.GetHeight() != 640) return;
    // Both original sys_00030 atlases have one 16x88 thumb at (64,48).
    // The scene's nested negative crop and 32/96px slice margins exceed that
    // region and can sample the bright pressed arrow above it. Sample the full
    // atlas directly, keeping the rounded 8px caps inside the source bounds.
    foreach (string state in new[] { "grabber", "grabber_highlight", "grabber_pressed" })
      scroll.AddThemeStyleboxOverride(state, new StyleBoxTexture {
        Texture = atlas, RegionRect = new Rect2(64, 48, 16, 88),
        TextureMarginLeft = 0, TextureMarginRight = 0,
        TextureMarginTop = 8, TextureMarginBottom = 8,
        ContentMarginLeft = 8, ContentMarginRight = 8,
        ContentMarginTop = 44, ContentMarginBottom = 44,
        // VScrollBar draws across its full 32px width. Inset only the visual;
        // preserve the wide hit area and the original 16px centered artwork.
        ExpandMarginLeft = -8, ExpandMarginRight = -8,
        AxisStretchHorizontal = StyleBoxTexture.AxisStretchMode.Stretch,
        AxisStretchVertical = StyleBoxTexture.AxisStretchMode.Stretch,
        DrawCenter = true
      });
  }
  public void OnVoiceFinished()
  {
    if (VoiceInfos!=null && VoiceIdx < (VoiceInfos.Count-1) && _engine.UiMgr.UiQueue.Peek()==this)
    {
      VoiceIdx++;
      _engine.SoundMgr.PlayVoice(VoiceInfos[VoiceIdx].Label, VoiceInfos[VoiceIdx].Id, VoiceInfos[VoiceIdx].Chr, VoiceInfos[VoiceIdx].Volume, recordForDialogue: false);
    }
  }
  public override void Open()
  {
    Show();
    BgmPlayer.Show();
    _engine.AdvMain.Hide();
    ConfigureScrollMode(true);
  }
  public override void Close()
  {
    Hide();
    BgmPlayer.Hide();
    _engine.UiMgr.ReturnScene();
    _engine.AdvMain.Show();
    VoiceInfos=null;
  }


  public void OnScrollBarValChanged(double val)
  {
    if (_configuringScroll) return;
    int pos = _pixelScroll ? (int)Math.Floor(val / RowPixels) : (int)val;
    int rows = _pixelScroll ? 5 : 4;
    if (_pixelClip != null)
      BackLogItems.Position = new Vector2(0, _pixelScroll ? -(float)(val - pos * RowPixels) : 0);
    // Subpixel moves translate the current rows without reparsing their text
    // or clearing the voice hover highlight on every trackpad event.
    if (_pixelScroll && pos == _firstBoundRow) return;
    _firstBoundRow = pos;
    for (int i = 0; i < rows; i++)
    {
      BackLogItem item = BackLogItems.GetChild<BackLogItem>(i);
      if (pos + i >= _engine.Backlogs.Count)
      {
        item.Hide();
      }
      else
      {
        item.Show();
        item.SetInfo(_engine.Backlogs[pos + i]);
      }

    }
  }
}
