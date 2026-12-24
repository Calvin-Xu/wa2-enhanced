// SPDX-License-Identifier: MIT
// Independently authored concrete current-install Special Voice owner.
// PRIVATE SOURCE CANDIDATE: native primary/mode0 domain, not raw memory emulation.
using System;

public sealed class NativeVoiceDramaResourceOwner
{
    public readonly record struct PresentationContext(int ModeSnapshot, string BankIdentity);
    private readonly NativeSpecialVoicePrimaryBank _bank;
    private readonly NativeSpecialVoiceAudioOwner _audio;
    private NativeVoiceDramaDispatchPolicy.Selection _selection = NativeVoiceDramaDispatchPolicy.Selection.None;
    private long _invocation;
    public readonly record struct TransportSnapshot(long Invocation, int Group, bool HasSelection,
        NativeSpecialVoiceAudioOwner.TransportState Audio);
    public int Group { get; private set; } = -1;
    public bool IsOpen => Group >= 0;
    public bool Playing => IsOpen && _audio.Playing;
    public NativeSpecialVoiceMeterTap Meter { get; internal set; }
    // Native chooses this explicit supported presentation domain. Original file
    //4bf380 initializes1, BSSA6fe70 initializes0, but runtime original writes
    // and actual owner+C8 construction are not claimed by those initializers.
    public PresentationContext CurrentContext
    {
        get { if (!IsOpen) throw new InvalidOperationException("Voice group is closed"); return new(0, _bank.Identity); }
    }
    public NativeVoiceDramaDispatchPolicy.Selection Selection
    {
        get
        {
            if (IsOpen && _selection.Chapter >= 0 && _audio.CurrentChapter >= 0)
                _selection = new(_audio.CurrentChapter, 0);
            return _selection;
        }
    }
    public NativeVoiceDramaResourceOwner(NativeSpecialVoicePrimaryBank bank, NativeSpecialVoiceAudioOwner audio)
    {
        _bank = bank ?? throw new ArgumentNullException(nameof(bank));
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
    }
    public void Open(int group)
    {
        _ = NativeVoiceDramaPolicy.ChapterCount(group);
        if (IsOpen) throw new InvalidOperationException("Voice group invocation already open");
        _bank.ValidateNamespace(); _bank.RequireFiniteGroupTail(group); _audio.BeginGroup();
        Group = group; _invocation++; _selection = NativeVoiceDramaDispatchPolicy.Selection.None;
    }
    public void Activate(int chapter)
    {
        if (!IsOpen) throw new InvalidOperationException("Voice group is closed");
        _ = NativeVoiceDramaPolicy.ChapterAtlasRow(Group, chapter);
        _bank.ValidateNamespace(); var previous = Selection;
        if (previous.Chapter == chapter && previous.ModeSnapshot == 0)
        {
            _audio.RetireSelection(60); _selection = NativeVoiceDramaDispatchPolicy.Selection.None; return;
        }
        // Direct native group dispatch derives80..85 from the authenticated
        // table. It does NOT fabricate reads of original A6fffc/4bf380/A6fe70,
        // enter the unqualified all-zero legacy branch or add an unlock write.
        _audio.Start(Group, chapter, previous.Chapter < 0 ? 0 : 60);
        _selection = new(chapter, 0); // Publish only after production start returns.
    }
    public void Close()
    {
        if (!IsOpen) return;
        _audio.EndGroup(); Group = -1; _invocation++; _selection = NativeVoiceDramaDispatchPolicy.Selection.None;
    }

    public bool TryGetTransport(out TransportSnapshot snapshot)
    {
        snapshot = default;
        if (!EnhancedRuntime.Enabled || !IsOpen || !_audio.EnhancedTransportAvailable) return false;
        bool selected = _audio.TryGetTransport(out var audio);
        snapshot = new(_invocation, Group, selected, audio); return true;
    }
    private bool CurrentTransport(TransportSnapshot expected, out TransportSnapshot current)
    {
        if (!TryGetTransport(out current) || current.Invocation != expected.Invocation || current.Group != expected.Group ||
            current.HasSelection != expected.HasSelection) return false;
        return !current.HasSelection || (current.Audio.Generation == expected.Audio.Generation &&
            current.Audio.Chapter == expected.Audio.Chapter);
    }
    public bool SeekTransport(TransportSnapshot expected, double position)
    {
        if (!CurrentTransport(expected, out var current) || !current.HasSelection) return false;
        if (!_audio.SeekChapterTransport(current.Audio.Generation, current.Audio.Chapter, position)) return false;
        _selection = new(_audio.CurrentChapter, 0); return true;
    }
    public bool PlayPauseTransport(TransportSnapshot expected)
    {
        if (!CurrentTransport(expected, out var current)) return false;
        if (!current.HasSelection)
        { _audio.Start(Group, 0, 0); _selection = new(0, 0); return true; }
        bool accepted = current.Audio.Stopped
            ? _audio.ResumeTransport(current.Audio.Generation)
            : _audio.PauseTransport(current.Audio.Generation, !current.Audio.Paused);
        if (accepted) _selection = new(_audio.CurrentChapter, 0);
        return accepted;
    }
    public bool StopTransport(TransportSnapshot expected)
    {
        if (!CurrentTransport(expected, out var current) || !current.HasSelection ||
            !_audio.StopTransport(current.Audio.Generation)) return false;
        _selection = new(_audio.CurrentChapter, 0); return true;
    }
    public bool SkipTransport(TransportSnapshot expected, int direction)
    {
        if (direction is not (-1 or 1) || !CurrentTransport(expected, out var current)) return false;
        int chapter = current.HasSelection ? current.Audio.Chapter + direction : 0;
        if (chapter < 0 || chapter >= NativeVoiceDramaPolicy.ChapterCount(Group)) return false;
        _audio.Start(Group, chapter, 0); _selection = new(chapter, 0); return true;
    }
    public void ReleaseEnhancedPause() => _audio.ReleaseEnhancedPause();
}
