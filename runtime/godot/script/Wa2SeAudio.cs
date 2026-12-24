// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for measured saved-loop gain restoration; see SCENE_AUDIO_POLICY.md.
using System.Runtime.Serialization.Formatters;
using Godot;
public partial class Wa2SeAudio : Wa2Audio
{
  public int Id = -1;
  private SceneLoopEnvelope restoredEnvelope;
  private void ConfigurePcmLoop()
  {
    // Original PCM16 SEP uses the script flag and entire decoded buffer.
    if(Stream is not AudioStreamWav wav || wav.Format!=AudioStreamWav.FormatEnum.Format16Bits)
      return;
    int alignment=wav.Stereo?4:2;
    int bytes=wav.Data.Length;
    if(bytes==0 || bytes%alignment!=0)
      throw new System.IO.InvalidDataException("Incomplete PCM16 SE frame span");
    wav.LoopMode=Loop?AudioStreamWav.LoopModeEnum.Forward:AudioStreamWav.LoopModeEnum.Disabled;
    wav.LoopBegin=0;
    wav.LoopEnd=bytes/alignment;
  }
  public override void SetVolume(int volume, float time)
  {
    restoredEnvelope=null;
    base.SetVolume(volume,time);
  }
  public override void StopStream(float time)
  {
    restoredEnvelope=null;
    base.StopStream(time);
  }
  public void RestoreLoop(int id, int volume, Wa2Prefs prefs)
  {
    // Prepare silent, then start at the decoded origin. Do not briefly play at
    // full gain while constructing the new fade on the audio thread.
    StopSound(0);
    Id=id;Loop=true;
    Stream=Wa2Resource.GetSeStream(id);
    ConfigurePcmLoop();
    base.SetVolume(volume,0);
    restoredEnvelope=new SceneLoopEnvelope(volume);
    ApplyRestoredGain(0,prefs);
    Play(0);
  }
  public void StepRestoredLoop(Wa2Prefs prefs)
  {
    if(restoredEnvelope==null)return;
    ApplyRestoredGain(restoredEnvelope.Step(),prefs);
  }
  private void ApplyRestoredGain(int gain, Wa2Prefs prefs)
  {
    int db100=SceneLoopEnvelope.VolumeDb100(gain,prefs.GetConfig("all_vol"),prefs.GetConfig("se_vol"));
    // Godot routes SE through SE -> Master. Their controls already carry the
    // same preferences; remove those gains here so integer rounding is applied
    // exactly once. Keep the buses' mute/effect routing intact.
    int bus=AudioServer.GetBusIndex(Bus);
    if(bus<1||AudioServer.GetBusSend(bus).ToString()!="Master")
      throw new System.InvalidOperationException("Saved-loop bus route differs");
    VolumeDb=db100/100.0f-AudioServer.GetBusVolumeDb(bus)-AudioServer.GetBusVolumeDb(0);
  }
  public void StopSound(float time)
  {
    Loop = false;
    Id = -1;
    StopStream(time);

  }
  public void PlaySound(int id, bool loop, float time, int volume)
  {


    Loop = loop;
    if (id != Id)
    {
      Id = id;
      Seek(0);
      SetVolume(0, 0);
      Stream = Wa2Resource.GetSeStream(id);
    }
    ConfigurePcmLoop();
    SetVolume(volume, time);
    Play();
  }
  public override void _Ready()
  {
    Finished += _OnFinished;

  }
  private void _OnFinished()
  {
    if (Loop)
    {
      if(restoredEnvelope!=null){Play(0);return;}
      Seek(0);
      PlaySound(Id, Loop, 0, Volume);
    }
    else
    {
      StopSound(0);
    }
  }
}
