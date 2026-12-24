// SPDX-License-Identifier: MIT
// Concrete current-install factory; no raw original globals are synthesized.
using Godot;
using System;

public partial class NativeSpecialVoiceHost : Node
{
    private NativeSpecialVoiceAudioOwner _audio;
    private NativeSpecialVoiceMeterTap _meter;
    public NativeVoiceDramaResourceOwner ResourceOwner { get; private set; }
    public void Initialize(Wa2EngineMain engine)
    {
        if (ResourceOwner != null || _audio != null) throw new InvalidOperationException("Special Voice host already initialized");
        if (!NativePlayerMode.Enabled || OS.GetEnvironment("WA2_TRIAL_COMPONENT") != "special" ||
            engine == null || engine.Lang != Wa2EngineMain.Language.JP)
            throw new InvalidOperationException("Special Voice host needs ordinary Japanese Special data");
        // Namespace admission checks exact140-row index/all24 winning members
        // before Main2 becomes available. Selected Ogg payloads decode on demand.
        var bank = new NativeSpecialVoicePrimaryBank();
        _audio = new NativeSpecialVoiceAudioOwner { Name = "SpecialVoiceAudioOwner" };
        AddChild(_audio); _audio.Initialize(engine, bank);
        ResourceOwner = new NativeVoiceDramaResourceOwner(bank, _audio);
        _meter = new NativeSpecialVoiceMeterTap { Name = "SpecialVoiceNativePcmMeter" };
        AddChild(_meter); _meter.Initialize(engine,ResourceOwner,_audio); ResourceOwner.Meter = _meter;
    }
    public void RetireForStoryTransition()
    {
        ResourceOwner?.Close(); _meter?.Release(); _audio?.RetireForStoryTransition();
    }
    public override void _ExitTree() { ResourceOwner?.Close(); _meter?.Release(); ResourceOwner = null; }
}
