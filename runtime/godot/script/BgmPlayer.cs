// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for effective visibility and change-only BGM label updates.
// Upstream attribution and modification history: ../UPSTREAM.json and ../NOTICE.
using System;
// using FFmpeg.AutoGen;
using Godot;

public partial class BgmPlayer : Control
{
  [Export]
  public TextureRect BgmName;
  [Export]
  public TextureProgressBar BgmVolume;
  public AudioEffectSpectrumAnalyzerInstance _spectrum;
  [Export]
  public int ListenType=0;
  public override void _Ready()
  {
    _spectrum = AudioServer.GetBusEffectInstance(ListenType+1, 0) as AudioEffectSpectrumAnalyzerInstance;
    if (ListenType != 0)
    {
      BgmName.Hide();
    }
  }
  public override void _Process(double delta)
  {
    if (!IsVisibleInTree())
    {
      return;
    }
    float m = _spectrum.GetMagnitudeForFrequencyRange(0, 3200, AudioEffectSpectrumAnalyzerInstance.MagnitudeMode.Average).Length();
    BgmVolume.Value = Math.Clamp((60 + Mathf.LinearToDb(m)) / 60, 0.0f, 1.0f);
    if (ListenType != 0)
    {
      return;
    }
    RefreshBgmName(Wa2EngineMain.Engine.SoundMgr.BgmId);
  }

  private void RefreshBgmName(int bgmId)
  {
    int pos = Array.IndexOf(Wa2Def.BgmSlot, bgmId);
    if (pos >= 0)
    {
      if (!BgmName.Visible) BgmName.Show();
      var atlas = BgmName.Texture as AtlasTexture;
      var region = new Rect2(0, 16 * pos, 264, 16);
      if (atlas.Region != region) atlas.Region = region;
    }
    else if (BgmName.Visible)
    {
      BgmName.Hide();
    }

  }
}