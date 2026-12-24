// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified to isolate history voice replay from live dialogue accumulation.
using System.Collections.Generic;
using Godot;
public partial class BackLogItem : Control
{
  [Export]
  public Wa2Button VoiceBtn;
  [Export]
  public Wa2Label NmaeLabel;
  [Export]
  public Wa2Label TextLabel;
  public List<VoiceInfo> VoiceInfos;
  public Wa2EngineMain _engine;
  private Color _normalNameColor, _normalTextColor;
  private bool _voiceTextHovered;
  public override void _Ready()
  {
    EnhancedLookup.Register(TextLabel);
    _engine = Wa2EngineMain.Engine;
    _normalNameColor = NmaeLabel.Color;
    _normalTextColor = TextLabel.Color;
    // Source-backed candidate: sys_00031's y56 green play tile is also the
    // hovered replay image. Keep its existing normal/disabled states; settled
    // Wine hover and playback presentation still require live comparison.
    VoiceBtn.TextureHover = VoiceBtn.TexturePressed;
    VoiceBtn.ButtonDown += OnViceoBtnDown;
  }
  public override void _Process(double delta) => RefreshVoiceTextHover();
  private void RefreshVoiceTextHover()
  {
    bool hovered = _engine != null && IsVisibleInTree() && VoiceBtn.IsVisibleInTree() &&
      !VoiceBtn.Disabled && VoiceInfos != null && VoiceInfos.Count > 0 &&
      _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == _engine.UiMgr.BackLogMenu &&
      VoiceBtn.IsHovered();
    SetVoiceTextHover(hovered);
  }
  private void SetVoiceTextHover(bool hovered)
  {
    if (_voiceTextHovered == hovered) return;
    _voiceTextHovered = hovered;
    // The original default foreground highlights both speaker and body while
    // hovering an eligible replay button. These initial PE color bytes are a
    // source-backed default candidate, not current original-config parity.
    NmaeLabel.Color = hovered ? new Color(1f, 247 / 255f, 153 / 255f, _normalNameColor.A) : _normalNameColor;
    TextLabel.Color = hovered ? new Color(1f, 247 / 255f, 153 / 255f, _normalTextColor.A) : _normalTextColor;
    NmaeLabel.QueueRedraw();
    TextLabel.QueueRedraw();
  }
  public void SetInfo(BacklogEntry e)
  {
    TextLabel.EnhancedLookupEntry = e;
    SetVoiceTextHover(false);
    // GD.Print(e.Name);
    // GD.Print(e.Text);
    TextLabel.Segment = e.Segment;
    NmaeLabel.AssignTextValue(e.Name,e.NameSource);NmaeLabel.Update(-1);
    TextLabel.AssignTextValue(e.Text,e.TextSource);TextLabel.Update(-1);

    VoiceInfos = e.VoiceInfos;
    if (VoiceInfos != null && VoiceInfos.Count > 0)
    {
      VoiceBtn.Show();
      if (!_engine.Prefs.CanPlayCharVoice(VoiceInfos[0].Chr))
      {
        VoiceBtn.Disabled = true;
      }
      else
      {
        VoiceBtn.Disabled = false;
      }
    }
    else
    {
      VoiceBtn.Hide();
    }
    RefreshVoiceTextHover();
  }
  public void OnViceoBtnDown()
  {
    if (VoiceInfos != null && VoiceInfos.Count > 0)
    {
      _engine.SoundMgr.PlayVoice(VoiceInfos[0].Label, VoiceInfos[0].Id, VoiceInfos[0].Chr, VoiceInfos[0].Volume, recordForDialogue: false);
    }
  }

}
