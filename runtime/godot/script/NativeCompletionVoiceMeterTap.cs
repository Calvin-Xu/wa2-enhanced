// SPDX-License-Identifier: MIT
// Independent native Vorbis decoder meter for Base completion messages.
// The historical class name is retained; this is NOT an AudioServer effect tap.
// Own Base mean/width semantics; reported-cursor adaptation, NOT DS/output parity.
// No shared player, bus, effect or setting mutation; runtime parity is separate.
using Godot;
using System;
using System.Collections.Generic;

public partial class NativeCompletionVoiceMeterTap : Node
{
    private const int WindowFrames = 256, MaximumBuses = 64, MaximumTreeNodes = 4096;
    private const double UpdatePeriod = 1.0 / 60.0; // Native prototype, no catch-up loop.
    private readonly byte[] _pcm = new byte[WindowFrames * 4];
    private Wa2EngineMain _engine;
    private VoiceMessageMenu _menu;
    private Wa2Audio _player;
    private AudioStreamOggVorbis _stream;
    private AudioStreamPlayback _decoder;
    private long _generation = -1, _refusedGeneration = -1;
    private ulong _spectrumId;
    private AudioEffectSpectrumAnalyzer.FftSizeEnum _spectrumSize;
    private double _spectrumBufferLength;
    private double _length, _seconds, _windowGain = double.NaN;
    private bool _hasWindow;
    // Index only topology. Bus routing, current channel membership and player
    // state remain live checks before AND after each private decode window.
    private readonly HashSet<ulong> _knownVoicePlayers = new();
    private readonly List<Node> _voiceAudioNodes = new();
    private readonly Stack<Node> _voiceTraversal = new();
    private SceneTree _voiceTree;
    private Node _voiceRoot;
    private bool _voiceTopologyDirty = true, _voiceTopologyValid;
    public int Width { get; private set; }
    public string UnavailableReason { get; private set; }
    public bool Display => _hasWindow && GodotObject.IsInstanceValid(_decoder) &&
        _refusedGeneration != _generation && InvocationStillOwned();

    public override void _EnterTree()
    {
        _voiceTree = GetTree();
        _voiceTree.TreeChanged += VoiceTopologyChanged;
        VoiceTopologyChanged();
    }

    private void VoiceTopologyChanged() => _voiceTopologyDirty = true;

    // Godot 4.5.1 emits TreeChanged on enter/exit (also internal children),
    // reparent, move and rename. Cache topology only; all mutable routing,
    // activity and eligibility remain live checks. The index owns no nodes.
    private bool IndexVoiceTopology()
    {
        if (!GodotObject.IsInstanceValid(_voiceTree) || _voiceTree != GetTree()) return false;
        Node root = _voiceTree.Root;
        if (!GodotObject.IsInstanceValid(root)) return false;
        if (!_voiceTopologyDirty && _voiceRoot == root) return _voiceTopologyValid;
        _voiceTopologyDirty = false; _voiceTopologyValid = false; _voiceRoot = root;
        _voiceAudioNodes.Clear(); _voiceTraversal.Clear(); _voiceTraversal.Push(root);
        int visited = 0;
        try
        {
            while (_voiceTraversal.Count != 0)
            {
                Node node = _voiceTraversal.Pop();
                if (!GodotObject.IsInstanceValid(node) || ++visited > MaximumTreeNodes) return false;
                if (node is AudioStreamPlayer or AudioStreamPlayer2D or AudioStreamPlayer3D)
                    _voiceAudioNodes.Add(node);
                int count = node.GetChildCount(true);
                if (count > MaximumTreeNodes - visited - _voiceTraversal.Count) return false;
                for (int index = 0; index < count; index++) _voiceTraversal.Push(node.GetChild(index, true));
            }
            // Refuse a reentrant topology change; never accept a partial index.
            _voiceTopologyValid = !_voiceTopologyDirty;
            return _voiceTopologyValid;
        }
        finally { _voiceTraversal.Clear(); }
    }

    public void Initialize(Wa2EngineMain engine, VoiceMessageMenu menu)
    {
        if (_engine != null) throw new InvalidOperationException("Completion meter already initialized");
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _menu = menu ?? throw new ArgumentNullException(nameof(menu));
    }

    public override void _Process(double delta)
    {
        if (_engine == null || !GodotObject.IsInstanceValid(_menu)) return;
        if (!double.IsFinite(delta) || delta < 0 ||
            !_menu.TryGetNativeMeterInvocation(out long generation, out Wa2Audio player, out AudioStream stream))
        { Release(); return; }
        if (_refusedGeneration == generation) { ClearWindow(); return; }
        if (_generation != generation || _player != player || _stream != stream)
        {
            DisposeDecoder(); ClearWindow(); _seconds = 0; _spectrumId = 0;
            _generation = generation; _player = player; _stream = stream as AudioStreamOggVorbis;
            UnavailableReason = null;
            if (_stream == null || stream.GetType() != typeof(AudioStreamOggVorbis) ||
                stream.GetClass() != "AudioStreamOggVorbis")
            { Refuse("Completion meter requires the concrete native Vorbis stream"); return; }
            _length = _stream.GetLength();
        }
        if (!NativeDomain() || !ExclusiveVoiceSource())
        { Refuse("Completion decoder requires its exact normal-speed channel0 invocation"); return; }
        if (!ReadLayout(out int voice, out int master, out AudioEffectSpectrumAnalyzer spectrum))
        { Refuse("Completion decoder requires the unchanged known VOICE spectrum-to-Master layout"); return; }
        if (_spectrumId == 0)
        {
            _spectrumId = spectrum.GetInstanceId(); _spectrumSize = spectrum.FftSize;
            _spectrumBufferLength = spectrum.BufferLength;
        }
        if (!TryGain(voice, master, out double gain))
        { Refuse("Completion decoder native gain is not finite"); return; }
        if (gain != _windowGain || gain == 0) ClearWindow();
        if (gain == 0) return;
        _seconds = Math.Min(UpdatePeriod, _seconds + delta);
        if (_seconds < UpdatePeriod) return;
        _seconds = 0; // At most one requested256-frame window per update; no catch-up.

        double cursor = _player.GetPlaybackPosition();
        if (!ValidCursor(cursor))
        { Refuse("Completion reported cursor is outside its finite nonloop stream"); return; }
        if (_decoder == null && !CreateDecoder()) return;
        Vector2[] frames;
        try
        {
            // Start invokes seek AND begin_resample in the qualified concrete
            //4.5.1 Vorbis path. Seek alone retains old interpolation/prefetch.
            // This private decoder is never registered with output routing.
            _decoder.Start(cursor);
            frames = _decoder.MixAudio(1.0f, WindowFrames);
        }
        catch (Exception error)
        {
            Refuse("Completion private decode failed: " + error.GetType().Name);
            return;
        }
        finally
        {
            // Stop only the NEW private playback, never actual player/playback.
            if (GodotObject.IsInstanceValid(_decoder)) _decoder.Stop();
        }
        if (frames == null || frames.Length > WindowFrames)
        { Refuse("Completion private decode returned an invalid frame extent"); return; }
        if (frames.Length == 0) { ClearWindow(); return; } // No zero padding.
        if (!InvocationStillOwned() || !NativeDomain() || !ExclusiveVoiceSource() ||
            !ReadLayout(out voice, out master, out _) || !TryGain(voice, master, out double gainAfter))
        { Refuse("Completion invocation/layout changed during private decode"); return; }
        double cursorAfter = _player.GetPlaybackPosition();
        if (!ValidCursor(cursorAfter))
        { Refuse("Completion reported cursor ended during private decode"); return; }
        if (gainAfter != gain || cursorAfter < cursor)
        { ClearWindow(); return; } // Legitimate current-gain/seek change is not old PCM.
        for (int index = 0; index < frames.Length; index++)
        {
            Vector2 sample = frames[index];
            if (!float.IsFinite(sample.X) || !float.IsFinite(sample.Y) ||
                !double.IsFinite(sample.X * gain) || !double.IsFinite(sample.Y * gain))
            { Refuse("Completion private decoder contained nonfinite PCM"); return; }
            WriteSample(index * 4, sample.X * gain); WriteSample(index * 4 + 2, sample.Y * gain);
        }
        MeanAbsoluteStereo(_pcm.AsSpan(0, frames.Length * 4), out int left, out int right);
        Width = unchecked((unchecked(left + right) / 200) * 4); // Own Base42b287..29c.
        _windowGain = gain; _hasWindow = true;
    }

    private bool CreateDecoder()
    {
        // This native concrete InstantiatePlayback creates its own DSP/block,
        // packet cursor and resampler state, sharing only immutable stream data.
        _decoder = _stream.InstantiatePlayback();
        if (!GodotObject.IsInstanceValid(_decoder) || _decoder is not AudioStreamPlaybackOggVorbis ||
            _decoder.GetClass() != "AudioStreamPlaybackOggVorbis")
        { Refuse("Completion private Vorbis playback was unavailable"); return false; }
        return true;
    }

    private bool InvocationStillOwned() => GodotObject.IsInstanceValid(_menu) &&
        _menu.TryGetNativeMeterInvocation(out long generation, out Wa2Audio player, out AudioStream stream) &&
        generation == _generation && player == _player && stream == _stream;

    private bool NativeDomain() => InvocationStillOwned() &&
        GodotObject.IsInstanceValid(_stream) && !_stream.Loop && !_player.Loop &&
        double.IsFinite(_length) && _length > 0 && _stream.GetLength() == _length &&
        _player.PitchScale == 1.0f && AudioServer.PlaybackSpeedScale == 1.0f;

    private bool ValidCursor(double cursor) => double.IsFinite(cursor) && cursor >= 0 && cursor < _length;

    private bool ExclusiveVoiceSource()
    {
        if (!InvocationStillOwned() || !GodotObject.IsInstanceValid(_engine.SoundMgr) ||
            _engine.SoundMgr.GetVoicePlayer(0) != _player || _player.Bus != "VOICE" ||
            !_player.Playing || _player.StreamPaused || _player.MaxPolyphony != 1) return false;
        var known = _knownVoicePlayers; known.Clear();
        for (int channel = 0; channel < 10; channel++)
        {
            Wa2Audio player = _engine.SoundMgr.GetVoicePlayer(channel);
            if (!GodotObject.IsInstanceValid(player) || player.Bus != "VOICE" ||
                !known.Add(player.GetInstanceId())) return false;
            if (channel != 0 && (player.Playing || player.Stream != null)) return false;
        }
        if (AudioServer.BusCount < 1 || AudioServer.BusCount > MaximumBuses) return false;
        int voice = AudioServer.GetBusIndex("VOICE");
        for (int bus = 0; bus < AudioServer.BusCount; bus++)
            if (bus != voice && AudioServer.GetBusSend(bus) == "VOICE") return false;
        return IndexedVoiceSourcesAreKnown(known);
    }

    private bool IndexedVoiceSourcesAreKnown(HashSet<ulong> known)
    {
        if (!IndexVoiceTopology()) return false;
        foreach (Node node in _voiceAudioNodes)
        {
            if (!GodotObject.IsInstanceValid(node) || !node.IsInsideTree())
            { VoiceTopologyChanged(); return false; }
            if (node is AudioStreamPlayer one && one.Bus == "VOICE" && !known.Contains(one.GetInstanceId())) return false;
            if (node is AudioStreamPlayer2D two && two.Bus == "VOICE") return false;
            if (node is AudioStreamPlayer3D three && three.Bus == "VOICE") return false;
        }
        return true;
    }

    private bool TryGain(int voice, int master, out double gain)
    {
        // Independent decoded PCM has NO actual-player or bus gain in it.
        // Apply observed player*VOICE*Master once as an explicit native policy.
        gain = (double)_player.VolumeLinear * AudioServer.GetBusVolumeLinear(voice) *
            AudioServer.GetBusVolumeLinear(master);
        if (AudioServer.IsBusMute(voice) || AudioServer.IsBusMute(master)) gain = 0;
        return double.IsFinite(gain) && gain >= 0;
    }

    private bool ReadLayout(out int voice, out int master, out AudioEffectSpectrumAnalyzer spectrum)
    {
        voice = AudioServer.GetBusIndex("VOICE"); master = AudioServer.GetBusIndex("Master");
        spectrum = null;
        if (voice < 0 || master != 0 || voice == master || AudioServer.BusCount > MaximumBuses ||
            AudioServer.GetBusSend(voice) != "Master" || AudioServer.GetBusChannels(voice) != 1 ||
            AudioServer.GetBusChannels(master) != 1 || AudioServer.GetBusEffectCount(master) != 0 ||
            AudioServer.IsBusBypassingEffects(voice) || AudioServer.GetBusEffectCount(voice) != 1 ||
            !AudioServer.IsBusEffectEnabled(voice, 0)) return false;
        for (int bus = 0; bus < AudioServer.BusCount; bus++)
            if (AudioServer.IsBusSolo(bus) || (bus != voice && AudioServer.GetBusSend(bus) == "VOICE")) return false;
        AudioEffect effect = AudioServer.GetBusEffect(voice, 0);
        if (!GodotObject.IsInstanceValid(effect) || effect.GetType() != typeof(AudioEffectSpectrumAnalyzer) ||
            effect.GetClass() != "AudioEffectSpectrumAnalyzer") return false;
        spectrum = (AudioEffectSpectrumAnalyzer)effect;
        if (!double.IsFinite(spectrum.BufferLength) || spectrum.BufferLength <= 0) return false;
        return _spectrumId == 0 || (spectrum.GetInstanceId() == _spectrumId &&
            spectrum.FftSize == _spectrumSize && spectrum.BufferLength == _spectrumBufferLength);
    }

    // Independent own Base4607f0 signed16 stereo mean; no Special policy call.
    private static void MeanAbsoluteStereo(ReadOnlySpan<byte> window, out int left, out int right)
    {
        if (window.Length > WindowFrames * 4 || window.Length % 4 != 0)
            throw new ArgumentOutOfRangeException(nameof(window));
        int frames = window.Length / 4; left = right = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            int offset = frame * 4;
            int l = (short)(window[offset] | (window[offset + 1] << 8));
            int r = (short)(window[offset + 2] | (window[offset + 3] << 8));
            left += l < 0 ? -l : l; right += r < 0 ? -r : r;
        }
        if (frames != 0) { left /= frames; right /= frames; }
    }

    private void WriteSample(int offset, double sample)
    {
        int value = (int)Math.Clamp(sample * 32768, -32768, 32767);
        ushort bits = unchecked((ushort)(short)value);
        _pcm[offset] = (byte)bits; _pcm[offset + 1] = (byte)(bits >> 8);
    }

    private void ClearWindow() { Width = 0; _hasWindow = false; _windowGain = double.NaN; }
    internal bool TryGetDrawWidth(int resourceWidth, int resourceHeight, out int width)
    {
        width = 0;
        if (!Display) return false;
        if (resourceWidth < 4 || resourceHeight < 8 || Width < 0 || Width > resourceWidth)
        {
            Refuse("Completion meter span exceeds its actual Base texture; no width clamp");
            return false;
        }
        width = Width; return width != 0;
    }
    public void Release()
    {
        DisposeDecoder(); ClearWindow(); _generation = -1;
        _player = null; _stream = null; _spectrumId = 0; _length = _seconds = 0;
    }
    private void Refuse(string reason)
    {
        _refusedGeneration = _generation; UnavailableReason = reason;
        DisposeDecoder(); ClearWindow(); GD.PushWarning(reason); // Actual audio stays intact.
    }
    private void DisposeDecoder()
    {
        if (GodotObject.IsInstanceValid(_decoder)) { _decoder.Stop(); _decoder.Dispose(); }
        _decoder = null;
    }
    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(_voiceTree))
        {
            _voiceTree.TreeChanged -= VoiceTopologyChanged;
        }
        _voiceTree = null; _voiceRoot = null;
        _voiceAudioNodes.Clear(); _voiceTraversal.Clear(); _knownVoicePlayers.Clear();
        _voiceTopologyDirty = true; _voiceTopologyValid = false;
        Release();
    }
}
