// SPDX-License-Identifier: MIT
// Native-only BGM-bus PCM meter proposal. NOT original DirectSound cursor parity.
// PRIVATE UNCOMPILED SOURCE; Root-qualified4.5.1 pass-through/pre-bus-gain tap.
using Godot;
using System;

public partial class NativeSpecialVoiceMeterTap : Node
{
    private const int WindowFrames = 256, MaximumReadFrames = 65536;
    private const int MaximumBuses = 64, MaximumEffects = 64;
    private readonly byte[] _pcm = new byte[WindowFrames * 4];
    private Wa2EngineMain _engine;
    private NativeVoiceDramaResourceOwner _owner;
    private NativeSpecialVoiceAudioOwner _audio;
    private AudioEffectCapture _capture;
    private ulong[] _prefix;
    private ulong _effectId;
    private bool _admissionFailed;
    private double _windowGain = double.NaN;
    public int Width { get; private set; }
    public bool HasWindow { get; private set; }
    public bool Display => !_admissionFailed && HasWindow && _owner?.IsOpen == true &&
        _audio != null && NativeVoiceDramaMeterPolicy.CurrentIdBranch(_audio.CurrentPublicId);
    public long DrainedFrames { get; private set; }
    public long DiscardedFrames { get; private set; }
    public long SaturatedSamples { get; private set; }
    public string UnavailableReason { get; private set; }

    public void Initialize(Wa2EngineMain engine, NativeVoiceDramaResourceOwner owner,
        NativeSpecialVoiceAudioOwner audio)
    {
        if (_engine != null) throw new InvalidOperationException("Voice meter already initialized");
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
    }
    public override void _Process(double delta)
    {
        if (_engine == null) return;
        if (_engine.State != Wa2EngineMain.GameState.TITLE || !_owner.IsOpen)
        { Detach(); Width = 0; HasWindow = false; _admissionFailed = false; return; }
        if (_admissionFailed) return;
        if (_capture == null && !Attach()) return;
        int bgm = AudioServer.GetBusIndex("BGM"), master = AudioServer.GetBusIndex("Master");
        if (!LayoutStillOwned(bgm,master)) { Refuse("BGM effect layout changed during Voice meter ownership"); return; }
        // Explicit NATIVE output-gain projection. Root qualified official4.5.1
        // AudioServer effect-before-bus-gain order; selected-owner parity OPEN.
        // The capture already contains per-player envelopes: never apply those twice.
        double gain = (double)AudioServer.GetBusVolumeLinear(bgm) * AudioServer.GetBusVolumeLinear(master);
        if (AudioServer.IsBusMute(bgm) || AudioServer.IsBusMute(master)) gain = 0;
        if (!double.IsFinite(gain) || gain < 0) { Refuse("Native Voice bus gain is not finite"); return; }
        int available = _capture.GetFramesAvailable();
        if (available < 0 || available > MaximumReadFrames)
        { Refuse("Native Voice meter frame bound exceeded"); return; }
        DiscardedFrames = (long)_capture.GetDiscardedFrames();
        if (available == 0)
        {
            // No newly acquired PCM: a changed current gain/mute invalidates
            // the old published window. Do not rescale/fabricate stale samples.
            // This covers native Prefs0 (-80dB), not only a literalzero gain.
            if (!NativeVoiceDramaMeterPolicy.CurrentIdBranch(_audio.CurrentPublicId) ||
                gain == 0 || gain != _windowGain)
            { Width = 0; HasWindow = false; }
            return;
        }
        // Drain the actual available ring once; analyze the newest <=256
        // stereo frames. No gap filling, timestamp shift, FFT or ClearBuffer.
        Vector2[] frames = _capture.GetBuffer(available);
        if (frames.Length != available) { Refuse("Native Voice capture returned incomplete frames"); return; }
        DrainedFrames += available;
        int count = Math.Min(WindowFrames,available), start = available-count;
        for (int index = 0; index < count; index++)
        {
            var sample = frames[start+index];
            if (!float.IsFinite(sample.X) || !float.IsFinite(sample.Y))
            { Refuse("Native Voice capture contained nonfinite PCM"); return; }
            WriteSample(index*4, sample.X*gain); WriteSample(index*4+2, sample.Y*gain);
        }
        NativeVoiceDramaMeterPolicy.MeanAbsoluteStereo(_pcm.AsSpan(0,count*4),out uint left,out uint right);
        // Post-player + proposed post-bus native signal: raw original mixer
        // arithmetic is NOT applied a second time to these acquired samples.
        Width = NativeVoiceDramaMeterPolicy.CurrentIdWidth((int)left,(int)right);
        _windowGain = gain; HasWindow = true;
    }
    private void WriteSample(int offset, double sample)
    {
        // Explicit native conversion: saturation to signed16 then truncation
        // toward zero at32768 units. No claim of original decoder rounding.
        if (sample < -1 || sample >= 1) SaturatedSamples++;
        int value = (int)Math.Clamp(sample*32768,-32768,32767);
        ushort bits = unchecked((ushort)(short)value);
        _pcm[offset] = (byte)bits; _pcm[offset+1] = (byte)(bits>>8);
    }
    private bool Attach()
    {
        int bgm = AudioServer.GetBusIndex("BGM"), master = AudioServer.GetBusIndex("Master");
        if (!NoSoloBuses() || bgm < 0 || master < 0 ||
            AudioServer.GetBusSend(bgm) != "Master" || AudioServer.GetBusChannels(bgm) != 1 ||
            AudioServer.GetBusChannels(master) != 1 || AudioServer.GetBusEffectCount(master) != 0 ||
            AudioServer.IsBusBypassingEffects(bgm))
        { Refuse("Native Voice meter requires the existing stereo BGM-to-Master layout"); return false; }
        int count = AudioServer.GetBusEffectCount(bgm);
        if (count < 0 || count > MaximumEffects-1)
        { Refuse("Native Voice meter BGM effect bound exceeded"); return false; }
        _prefix = new ulong[count];
        for (int index = 0; index < count; index++) _prefix[index] = AudioServer.GetBusEffect(bgm,index).GetInstanceId();
        _capture = new AudioEffectCapture { BufferLength = 0.1f, ResourceName = "SpecialVoiceNativePcmMeter" };
        _effectId = _capture.GetInstanceId();
        // Append only. Existing spectrum remains effect0, and no bus, channel,
        // send, existing effect, mute, bypass or volume setting is modified.
        AudioServer.AddBusEffect(bgm,_capture,count);
        if (!LayoutStillOwned(bgm,master)) { Refuse("Native Voice meter attachment identity mismatch"); return false; }
        if (_capture.GetBufferLengthFrames() > MaximumReadFrames)
        { Refuse("Native Voice capture ring exceeds bounded PCM allocation"); return false; }
        Width = 0; HasWindow = false; return true;
    }
    private bool LayoutStillOwned(int bgm,int master)
    {
        if (_capture == null || _prefix == null || bgm < 0 || master < 0 ||
            !NoSoloBuses() || AudioServer.GetBusSend(bgm) != "Master" ||
            AudioServer.GetBusChannels(bgm) != 1 || AudioServer.GetBusChannels(master) != 1 ||
            AudioServer.GetBusEffectCount(master) != 0 || AudioServer.IsBusBypassingEffects(bgm) ||
            AudioServer.GetBusEffectCount(bgm) != _prefix.Length+1) return false;
        for (int index = 0; index < _prefix.Length; index++)
            if (AudioServer.GetBusEffect(bgm,index).GetInstanceId() != _prefix[index]) return false;
        return AudioServer.GetBusEffect(bgm,_prefix.Length).GetInstanceId() == _effectId &&
            AudioServer.IsBusEffectEnabled(bgm,_prefix.Length);
    }
    private static bool NoSoloBuses()
    {
        if (AudioServer.BusCount > MaximumBuses) return false;
        for (int bus = 0; bus < AudioServer.BusCount; bus++)
            if (AudioServer.IsBusSolo(bus)) return false;
        return true;
    }
    public void Release() { Detach(); Width = 0; HasWindow = false; }
    private void Refuse(string reason)
    {
        UnavailableReason = reason; _admissionFailed = true; Width = 0; HasWindow = false;
        Detach(); GD.PushWarning(reason); // Meter unavailable; do not stop or reroute audio.
    }
    private void Detach()
    {
        if (_capture == null) return;
        // Find by resource instanceidentity, not a stale effect index. A bus
        // rename/reorder cannot make this delete somebody else's effect.
        for (int bus = 0; bus < AudioServer.BusCount; bus++)
            for (int index = AudioServer.GetBusEffectCount(bus)-1; index >= 0; index--)
                if (AudioServer.GetBusEffect(bus,index).GetInstanceId() == _effectId)
                    AudioServer.RemoveBusEffect(bus,index);
        _capture.Dispose(); _capture = null; _prefix = null; _effectId = 0; _windowGain = double.NaN;
    }
    public override void _ExitTree() { Detach(); Width = 0; HasWindow = false; }
}
