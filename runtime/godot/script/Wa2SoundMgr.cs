// SPDX-License-Identifier: Apache-2.0
// Copyright 2026 WA2 Godot port contributors.
// Modified for history voice isolation and normal-gameplay music envelopes.
using Godot;
using System;
using System.Collections.Generic;
[GlobalClass]
public partial class Wa2SoundMgr : Node
{
	const int MAX_SE_CHANNELS = 10;
	const int MAX_VOICE_CHANNELS = 10;
	private readonly Wa2BgmAudio[] _bgmAudios = { new(), new() };
    private readonly PlayerMusicEnvelope[] _bgmEnvelopes = { new(), new() };
    private int _selectedBgm;
	private AudioStreamPlayer _sysSeAudio = new();
	private Wa2VoiceAudio[] _voiceAudios;
	public Wa2SeAudio[] SeAudios { private set; get; }
	private Wa2EngineMain _engine;
	public int BgmId { private set; get; }
    public Wa2BgmAudio CurrentBgmPlayer => _bgmAudios[_selectedBgm];
    public int CurrentBgmVolume => _bgmEnvelopes[_selectedBgm].Current;
	public Wa2Audio GetVoicePlayer(int idx)
	{
		return _voiceAudios[idx];
	}
	public void Init(Wa2EngineMain e)
	{
		_engine = e;
	}
	public void SetVoiceVolume(int idx, int volume, int frame)
	{
		_voiceAudios[idx].SetVolume(volume, frame * _engine.FrameTime);

	}
	public void StopVoice(int idx, float time = 0.0f)
	{
		bool isCharVoice = Array.IndexOf(Wa2Def.EroChar, _voiceAudios[idx].Chr) >= 0;
		if (isCharVoice)
		{
			for (int i = 0; i < MAX_VOICE_CHANNELS; i++)
			{
				if (i != idx && _voiceAudios[i].Chr == _voiceAudios[idx].Chr && _voiceAudios[i].Stream != null)
				{
					_voiceAudios[i].Playing = true;
				}
			}
		}
		_voiceAudios[idx].StopStream(time);
		_voiceAudios[idx].Chr = -1;

	}
	public void StopAll()
	{
		for (int i = 0; i < MAX_VOICE_CHANNELS; i++)
		{
			StopVoice(i, 0);

		}
		StopBgm();
		for (int i = 0; i < MAX_SE_CHANNELS; i++)
		{
			SeAudios[i].StopSound(0);
		}
	}
	public float GetVoiceRemainingTime(int idx)
	{
		Wa2Audio audio = _voiceAudios[idx];
		if (audio.Stream == null)
		{
			return 0;
		}
		return (float)audio.Stream.GetLength() - audio.GetPlaybackPosition();
	}
	public void SetSeVolume(int channel, int volume, float time)
	{
		if (channel >= MAX_SE_CHANNELS)
		{
			return;
		}
		SeAudios[channel].SetVolume(volume, time);
	}
	public void PlayVoiceMessage(int idx)
	{
		Wa2VoiceAudio audio = _voiceAudios[0];
		_engine.SubtitleMgr.ListenVoice(9500, idx, audio);
		audio.PlaySound(Wa2Resource.GetOggStream(string.Format("9500_000{0:D1}_{1:D2}.ogg", idx, idx + 1)), false, 255);

	}
	public void PlayVoice(int label, int id, int chr, int volume = 256, bool loop = false, int channel = 0, bool recordForDialogue = true)
	{
		bool isCharVoice = Array.IndexOf(Wa2Def.EroChar, chr) >= 0;
		Wa2VoiceAudio audio = _voiceAudios[channel];
		audio.Chr = chr;
		if (isCharVoice)
		{
			for (int i = 0; i < MAX_VOICE_CHANNELS; i++)
			{
				if (i != channel && _voiceAudios[i].Chr == chr && _voiceAudios[i].Stream != null)
				{
					_voiceAudios[i].Playing = false;
				}
				if (i != channel && _voiceAudios[i].Chr != chr && _voiceAudios[i].Stream != null && _voiceAudios[i].Playing == false)
				{
					_voiceAudios[i].Playing = true;
				}

			}
		}

		if (label == -1)
		{
			label = _engine.Label;
		}
		GD.Print("chr:", channel);
		// Replaying an existing history row must not become new scenario voice
		// metadata. Otherwise the next inline append duplicates that segment.
		if (channel == 0 && recordForDialogue)
		{
			_engine.VoiceInfos.Add(new()
			{
				Id = id,
				Chr = chr,
				Label = label,
				Volume = volume
			});
		}
		if (_engine.Prefs.CanPlayCharVoice(chr) || channel != 0)
		{
			if (!_engine.CanSkip() || _engine.DemoMode || channel != 0)
			{
				if (_engine.EroMode && Array.IndexOf(Wa2Def.EroChar, chr) < 0 && _engine.Prefs.GetConfig("ero_voice") == 1)
				{
					return;
				}
				audio.PlaySound(Wa2Resource.GetVoiceStream(label, id, chr), false, volume);
				(audio.Stream as AudioStreamOggVorbis).Loop = loop;
				if (channel != 0)
				{
					_engine.SubtitleMgr.ListenVoice(label, id, audio);
					// audio.Playing = false;
				}
			}
		}
	}
	public void PlayBgm(int id, bool loopFlag = true, int volume = 255, bool recordListen = true)
	{
		// Title/load starts a fresh owner at the saved target. The existing
        // three-word save prefix has no transient envelope or playback cursor.
        if (id < 0) return;
        StopBgm();
        StartBgmOwner(id, loopFlag, volume, 0, 0, recordListen);
	}

    public void PlayScriptBgm(int id, int rawDuration, bool loop, int volume)
    {
        if (id < 0 || id > 199)
        {
            StopScriptBgm(rawDuration);
            return;
        }
        if (id == BgmId && _bgmEnvelopes[_selectedBgm].Active &&
            _bgmAudios[_selectedBgm].Stream != null)
        {
            // Repeated M retargets the current music; do not replay the intro.
            SetBgmVolume(volume, rawDuration);
            return;
        }
        int previous = _selectedBgm;
        int next = 1 - previous;
        RetireBgmOwner(next);
        StartBgmOwner(id, loop, volume, PlayerMusicEnvelope.PreparationDuration(rawDuration), next);
        _bgmEnvelopes[previous].Stop(PlayerMusicEnvelope.RetirementDuration(rawDuration));
    }

    private void StartBgmOwner(int id, bool loop, int volume, int preparedDuration, int slot, bool recordListen = true)
    {
        var envelope = _bgmEnvelopes[slot];
        envelope.Start(volume, preparedDuration);
        try
        {
            TrialBgmSequence.Play(_bgmAudios[slot], id, loop, envelope.Current);
        }
        catch
        {
            RetireBgmOwner(slot);
            throw;
        }
        _selectedBgm = slot;
        BgmId = id;
        _engine.BgmInfo.Id = id;
        _engine.BgmInfo.Loop = loop ? 1 : 0;
        _engine.BgmInfo.Volume = envelope.Target;
        if (recordListen) RecordBgmListen();
    }

    internal void RecordBgmListen()
    {
        if (BgmId >= 0) _engine.WirtSysFlag(100 + BgmId, 1);
    }

    public void SetBgmVolume(int volume, int rawDuration)
    {
        var envelope = _bgmEnvelopes[_selectedBgm];
        if (!envelope.Active) return;
        envelope.Retarget(volume, rawDuration);
        // Save a stable target. Active-fade cold Load restarts at that target;
        // it does not claim original transient phase/counter persistence.
        _engine.BgmInfo.Volume = envelope.Target;
    }

    public void StopScriptBgm(int rawDuration)
    {
        _bgmEnvelopes[_selectedBgm].Stop(rawDuration);
        _engine.BgmInfo.Id = -1;
        BgmId = -1;
    }

    private void RetireBgmOwner(int slot)
    {
        _bgmAudios[slot].StopStream(0);
        _bgmEnvelopes[slot].Reset();
    }

    public void StepMusic()
    {
        for (int slot = 0; slot < _bgmAudios.Length; slot++)
        {
            var envelope = _bgmEnvelopes[slot];
            if (!envelope.Active) continue;
            var player = _bgmAudios[slot];
            if (player.Stream == null || envelope.Step())
            {
                RetireBgmOwner(slot);
                if (slot == _selectedBgm)
                {
                    BgmId = -1;
                    _engine.BgmInfo.Id = -1;
                }
                continue;
            }
            player.SetVolume(envelope.Current, 0);
        }
    }

	public void StopBgm(float time = 0.0f)
	{
        for (int slot = 0; slot < _bgmAudios.Length; slot++)
        {
            if (time <= 0) RetireBgmOwner(slot);
            else _bgmEnvelopes[slot].Stop((int)Math.Round(time / _engine.FrameTime));
        }
		_engine.BgmInfo.Id = -1;
		BgmId = -1;
	}
	public float GetVoiceTime()
	{
		Wa2Audio audio = _voiceAudios[0];
		if (audio.Stream == null)
		{
			return 0;
		}
		return (float)audio.Stream.GetLength() - audio.GetPlaybackPosition();
	}
	public float GetSeTime(int channel)
	{
		if (SeAudios[channel].Stream == null)
		{
			return 0;
		}
		return (float)SeAudios[channel].Stream.GetLength() - SeAudios[channel].GetPlaybackPosition();
	}
	public static Wa2SoundMgr Instance
	{
		private set; get;

	}
	public void OnVoiceFinished(int idx)
	{
		StopVoice(idx, 0);
	}
	public override void _Ready()
	{
		Instance = this;
		_sysSeAudio.Bus = "SE";
		_sysSeAudio.Stream = new AudioStreamPolyphonic();
		_sysSeAudio.Name = "SysSeAudio";
        for (int slot = 0; slot < _bgmAudios.Length; slot++)
        {
            _bgmAudios[slot].Bus = "BGM";
            _bgmAudios[slot].Name = slot == 0 ? "BgmAudio" : "BgmAudioAlternate";
            AddChild(_bgmAudios[slot]);
        }
		AddChild(_sysSeAudio);
		SeAudios = new Wa2SeAudio[MAX_SE_CHANNELS];
		_voiceAudios = new Wa2VoiceAudio[MAX_VOICE_CHANNELS];
		for (int i = 0; i < MAX_SE_CHANNELS; i++)
		{
			Wa2SeAudio audio = new();
			audio.Bus = "SE";
			audio.Name = "SeAudio" + i;
			SeAudios[i] = audio;
			AddChild(audio);
		}
		for (int i = 0; i < MAX_VOICE_CHANNELS; i++)
		{
			Wa2VoiceAudio audio = new();
			audio.Bus = "VOICE";
			audio.Name = "VoiceAudio" + i;
			_voiceAudios[i] = audio;
			int idx = i;
			_voiceAudios[i].Finished += () => OnVoiceFinished(idx);
			AddChild(audio);
		}
		_sysSeAudio.Play();
	}
	public void PlaySysSe(AudioStream stream)
	{
		using AudioStreamPlaybackPolyphonic playBack = (AudioStreamPlaybackPolyphonic)_sysSeAudio.GetStreamPlayback(); // WA2: release the temporary managed playback reference
		if (stream != null)
		{
			playBack.PlayStream(stream);
		}
	}
	public void PlaySe(int channel, int id, bool loopFlag = false, float time = 0.0f, int volume = 255)
	{
		// GD.Print("播放音效2");
		SeAudios[channel].PlaySound(id, loopFlag, time, volume);
		_engine.SubtitleMgr.ListenSe(id, SeAudios[channel]);
	}
	// public void PlaySe(SeInfo seInfo)
	// {
	// 	PlaySe(seInfo.Channel, seInfo.Id, seInfo.Loop, seInfo.Time, seInfo.Volume);
	// }
	public void StopSe(int channel, float time = 0.0f)
	{
		if (channel >= MAX_SE_CHANNELS)
		{
			return;
		}
		SeAudios[channel].StopSound(time);
	}
	public int GetLoopSeAudioCount()
	{
		int r = 0;
		foreach (Wa2SeAudio audio in SeAudios)
		{
			if (audio.Loop && audio.Id >= 0)
			{
				r++;
			}
		}
		return r;
	}

}
