// SPDX-License-Identifier: MIT
// Independently authored finite native Special Voice chapter-chain owner.
// PRIVATE SOURCE CANDIDATE: native playlist boundaries/prebuffer UI timing OPEN.
using Godot;
using System;
using System.IO;

public partial class NativeSpecialVoiceAudioOwner : Node
{
    private readonly Wa2BgmAudio[] _players = { new(), new() };
    private readonly PlayerMusicEnvelope[] _envelopes = { new(), new() };
    private readonly Action[] _finished = new Action[2];
    private readonly long[] _generations = new long[2];
    private readonly AudioStreamPlaylist[] _chains = new AudioStreamPlaylist[2];
    private readonly double[][] _chapterEnds = new double[2][];
    private readonly int[] _firstChapters = new int[2];
    private Wa2EngineMain _engine;
    private NativeSpecialVoicePrimaryBank _bank;
    private int _selected, _lastChapter = -1;
    private bool _initialized, _groupOpen, _chainSelected, _sharedRetirementPending;
    private double _seconds;
    private Wa2BgmAudio _sharedRetirementPlayer;
    private long _sharedRetirementGeneration;
    // Enhanced transport observes this existing owner's decoder; it never owns
    // another player, gain envelope, shared BGM record or wall-clock position.
    public readonly record struct TransportState(long Generation, bool Playing, bool Paused,
        bool Stopped, int FirstChapter, int Chapter, double PositionSeconds, double DurationSeconds)
    {
        // Absolute playlist time stays internal to the audio owner. Enhanced UI
        // uses this current chapter interval, including after natural advance.
        public double ChapterStartSeconds { get; init; }
        public double ChapterDurationSeconds { get; init; }
        public double ChapterPositionSeconds => Math.Clamp(
            PositionSeconds - ChapterStartSeconds, 0, ChapterDurationSeconds);
    }
    private long _transportGeneration;
    private int _transportGroup = -1, _transportFirstChapter;
    private double[] _transportEnds;
    private double _transportStoppedPosition;
    private bool _transportStopped;
    private readonly bool[] _seekAnchored = new bool[2];
    private readonly double[] _seekPosition = new double[2];
    public int CurrentPublicId { get; private set; } = -1;
    public bool Playing => _initialized && _chainSelected && _envelopes[_selected].Active &&
        _players[_selected].Stream != null && _players[_selected].Playing;
    public int CurrentChapter { get { RefreshChapter(); return _lastChapter; } }

    public void Initialize(Wa2EngineMain engine, NativeSpecialVoicePrimaryBank bank)
    {
        if (_initialized) throw new InvalidOperationException("Special Voice audio already initialized");
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _bank = bank ?? throw new ArgumentNullException(nameof(bank)); _bank.ValidateNamespace();
        for (int slot = 0; slot < _players.Length; slot++)
        {
            _players[slot].Name = "SpecialVoiceMusic" + slot;
            _players[slot].Bus = "BGM"; AddChild(_players[slot]);
        }
        _initialized = true;
    }
    public void BeginGroup()
    {
        NeedTitle();
        if (_groupOpen) throw new InvalidOperationException("Special Voice audio invocation already open");
        _bank.ValidateNamespace(); _groupOpen = true; _lastChapter = -1;
        _sharedRetirementPlayer = _engine.SoundMgr.CurrentBgmPlayer;
        _sharedRetirementGeneration = _sharedRetirementPlayer.Generation;
        _engine.SoundMgr.StopScriptBgm(NativeVoiceDramaDispatchPolicy.RawSetupRetirementArgument);
        _sharedRetirementPending = true;
        RetireAll(NativeVoiceDramaDispatchPolicy.RawSetupRetirementArgument);
    }
    private void NeedTitle()
    {
        if (!_initialized || !NativePlayerMode.Enabled || OS.GetEnvironment("WA2_TRIAL_COMPONENT") != "special" ||
            _engine.State != Wa2EngineMain.GameState.TITLE)
            throw new InvalidOperationException("Special Voice audio needs an ordinary Special menu owner");
    }
    public void Start(int group, int chapter, int rawDuration)
    {
        NeedTitle();
        if (!_groupOpen || rawDuration is not (0 or 60))
            throw new InvalidDataException("Special Voice start is outside the admitted caller domain");
        _ = NativeVoiceDramaPolicy.ChapterAtlasRow(group, chapter);
        _bank.ValidateNamespace(); _bank.RequireFiniteGroupTail(group);
        int count = NativeVoiceDramaPolicy.ChapterCount(group) - chapter;
        var playlist = new AudioStreamPlaylist { StreamCount = count, Loop = false, FadeTime = 0, Shuffle = false };
        var ends = new double[count]; double total = 0;
        var transportEnds = new double[count]; double transportTotal = 0;
        for (int ordinal = 0; ordinal < count; ordinal++)
        {
            var source = _bank.Load(group, chapter + ordinal);
            var stream = (AudioStreamOggVorbis)source.Duplicate(); stream.Loop = false;
            double length = stream.GetLength();
            if (!double.IsFinite(length) || length <= 0 || length > 3600)
                throw new InvalidDataException("Special Voice chapter length is outside the native decoder domain");
            total += length; ends[ordinal] = total; playlist.SetListStream(ordinal, stream);
            // Match AudioStreamPlaybackPlaylist's effective chapter lengths,
            // including an authored BPM/beat-count duration if one is present.
            double transportLength = stream.Bpm > 0 && stream.BeatCount > 0
                ? stream.BeatCount * 60.0 / stream.Bpm : length;
            transportTotal += transportLength; transportEnds[ordinal] = transportTotal;
        }
        int previous = _selected, next = 1 - previous;
        RetireNow(next); _envelopes[next].Start(255, rawDuration);
        try { _players[next].SetLoopStream(null); _players[next].PlaySound(playlist, false, 0, _envelopes[next].Current); }
        catch { RetireNow(next); throw; }
        _chains[next] = playlist; _chapterEnds[next] = ends; _firstChapters[next] = chapter;
        long generation = ++_generations[next];
        _finished[next] = () =>
        {
            // Wa2BgmAudio's earlier Finished subscriber may legitimately clear
            // Stream before this callback. Use this private invocation token.
            if (generation != _generations[next] || next != _selected || !_chainSelected ||
                !ReferenceEquals(_chains[next], playlist)) return;
            _lastChapter = chapter + count - 1; CurrentPublicId = -1;
            _transportStoppedPosition = transportEnds[^1]; _transportStopped = true;
            _transportGeneration++;
        };
        _players[next].Finished += _finished[next];
        _selected = next; _chainSelected = true; _lastChapter = chapter;
        _transportGeneration++; _transportGroup = group; _transportFirstChapter = chapter;
        _transportEnds = transportEnds; _transportStopped = false; _transportStoppedPosition = 0;
        _seekAnchored[next] = false;
        CurrentPublicId = NativeVoiceDramaDispatchPolicy.PublicIdForGroup(group);
        _envelopes[previous].Stop(rawDuration);
        // Native playlist owns finite within-mixer chapter progression. No
        // SoundMgr.StartBgmOwner, story intro/loop composer, read-time seek,
        // BgmInfo serialization or guessed SYS100+id write is used here.
    }
    private void RefreshChapter()
    {
        if (!Playing || _chapterEnds[_selected] == null) return;
        bool enhancedPosition = (_seekAnchored[_selected] || EnhancedRuntime.Enabled) && _transportEnds != null;
        double position = enhancedPosition ? TransportPosition() : _players[_selected].GetPlaybackPosition();
        if (!double.IsFinite(position) || position < 0) return;
        int ordinal = 0; var ends = enhancedPosition ? _transportEnds : _chapterEnds[_selected];
        while (ordinal + 1 < ends.Length && position >= ends[ordinal]) ordinal++;
        _lastChapter = _firstChapters[_selected] + ordinal;
        // Explicit native audible-position publication. Original updates its
        // row while prebuffering; equality of that timing is NOT established.
    }

    private double TransportPosition()
    {
        if (_transportEnds == null) return 0;
        if (_transportStopped) return _transportStoppedPosition;
        double decoder = _players[_selected].GetPlaybackPosition();
        if (!double.IsFinite(decoder)) return 0;
        // Godot4.5.1 playlist.start chooses the correct sub-stream but leaves
        // its mixer offset at zero. Stop+Play creates a fresh playback, so its
        // actual mixer offset is elapsed audio AFTER the requested position.
        // Never integrate render delta or wall-clock elapsed time here.
        double position = _seekAnchored[_selected]
            ? _seekPosition[_selected] + decoder : decoder;
        return Math.Clamp(position, 0, _transportEnds[^1]);
    }
    private int TransportChapter(double position)
    {
        int ordinal = 0;
        while (ordinal + 1 < _transportEnds.Length && position >= _transportEnds[ordinal]) ordinal++;
        return _transportFirstChapter + ordinal;
    }
    private (double Start, double Duration) ChapterInterval(int chapter)
    {
        int ordinal = chapter - _transportFirstChapter;
        if (_transportEnds == null || ordinal < 0 || ordinal >= _transportEnds.Length)
            throw new InvalidOperationException("Voice chapter is outside the current playlist");
        double start = ordinal == 0 ? 0 : _transportEnds[ordinal - 1];
        return (start, _transportEnds[ordinal] - start);
    }
    public bool EnhancedTransportAvailable => EnhancedRuntime.Enabled && _initialized && _groupOpen &&
        _engine.State == Wa2EngineMain.GameState.TITLE;
    private bool HasTransportPlayback => _chainSelected && _envelopes[_selected].Active &&
        _players[_selected].Stream != null && _players[_selected].HasStreamPlayback();
    public bool TryGetTransport(out TransportState state)
    {
        state = default;
        if (!EnhancedTransportAvailable || _transportEnds == null) return false;
        double position = TransportPosition();
        int chapter = _transportStopped ? _lastChapter : TransportChapter(position);
        var interval = ChapterInterval(chapter);
        state = new(_transportGeneration, !_transportStopped && Playing,
            !_transportStopped && _players[_selected].StreamPaused, _transportStopped,
            _transportFirstChapter, chapter, position, _transportEnds[^1])
        { ChapterStartSeconds = interval.Start, ChapterDurationSeconds = interval.Duration };
        return true;
    }
    private bool OwnsTransport(long generation) => EnhancedTransportAvailable &&
        _transportEnds != null && generation == _transportGeneration;
    internal static bool TryChapterSeekPosition(double start, double duration, double local, out double position)
    {
        position = 0;
        if (!double.IsFinite(start) || !double.IsFinite(duration) || !double.IsFinite(local) ||
            start < 0 || duration <= 0 || !double.IsFinite(start + duration)) return false;
        // AudioStreamPlayer.Play accepts float seconds. Select a representable
        // value inside this track; a double-only epsilon can round into the
        // following track (or just before this track) at that API boundary.
        double end = start + duration;
        float first = (float)start, last = (float)end;
        if (first < start) first = MathF.BitIncrement(first);
        if (last >= end) last = MathF.BitDecrement(last);
        if (!float.IsFinite(first) || !float.IsFinite(last) || first > last) return false;
        position = Math.Clamp((float)(start + Math.Clamp(local, 0, duration)), first, last);
        return true;
    }
    public bool SeekChapterTransport(long generation, int chapter, double seconds)
    {
        if (!OwnsTransport(generation) || !double.IsFinite(seconds) ||
            !TryGetTransport(out var current) || current.Chapter != chapter) return false;
        var interval = ChapterInterval(chapter);
        double local = Math.Clamp(seconds, 0, interval.Duration);
        double position = interval.Start + local;
        // End of this track is a real stopped endpoint. Sending an exact
        // playlist boundary to SeekTransport would select the next chapter.
        if (local >= interval.Duration) return StopAtChapterPosition(chapter, position);
        if (_transportStopped)
        {
            _transportStoppedPosition = position; _lastChapter = chapter;
            _transportGeneration++; return true;
        }
        if (!TryChapterSeekPosition(interval.Start, interval.Duration, local, out position)) return false;
        return SeekTransport(generation, position);
    }
    public bool SeekTransport(long generation, double position)
    {
        if (!OwnsTransport(generation) || !double.IsFinite(position)) return false;
        position = Math.Clamp(position, 0, _transportEnds[^1]);
        if (_transportStopped)
        { _transportStoppedPosition = position; _lastChapter = TransportChapter(position); _transportGeneration++; return true; }
        if (!HasTransportPlayback) return false;
        if (position >= _transportEnds[^1]) return StopTransport(generation, true);
        bool paused = _players[_selected].StreamPaused;
        // AudioStreamPlayer.Seek itself does nothing while paused. Its native
        // implementation otherwise does exactly Stop+Play(from_position).
        // Perform that pair on the SAME owner slot and restore the pause state.
        _players[_selected].Stop(); _players[_selected].Play((float)position);
        if (paused) _players[_selected].StreamPaused = true;
        _seekPosition[_selected] = position; _seekAnchored[_selected] = true;
        _lastChapter = TransportChapter(position); _transportGeneration++;
        return true;
    }
    public bool PauseTransport(long generation, bool pause)
    {
        if (!OwnsTransport(generation) || _transportStopped || !HasTransportPlayback) return false;
        // Include an outgoing native fade slot so Pause never leaves the
        // previous chapter audibly running. Its owner envelope still retires
        // normally; no shared SoundMgr player or bus preference is paused.
        for (int slot = 0; slot < _players.Length; slot++)
            if (_players[slot].Stream != null && _players[slot].HasStreamPlayback())
                _players[slot].StreamPaused = pause;
        _transportGeneration++; return true;
    }
    public bool StopTransport(long generation, bool atEnd = false)
    {
        if (!OwnsTransport(generation)) return false;
        int chapter = atEnd ? _transportFirstChapter + _transportEnds.Length - 1
            : _transportStopped ? _lastChapter : TransportChapter(TransportPosition());
        double position = atEnd ? _transportEnds[^1] : ChapterInterval(chapter).Start;
        return StopAtChapterPosition(chapter, position);
    }
    private bool StopAtChapterPosition(int chapter, double position)
    {
        for (int slot = 0; slot < _players.Length; slot++) RetireNow(slot);
        _chainSelected = false; CurrentPublicId = -1; _transportStopped = true;
        _transportStoppedPosition = position; _lastChapter = chapter;
        _transportGeneration++; return true;
    }
    public bool ResumeTransport(long generation)
    {
        if (!OwnsTransport(generation)) return false;
        if (!_transportStopped) return PauseTransport(generation, false);
        int group = _transportGroup, chapter = _lastChapter;
        var interval = ChapterInterval(chapter);
        double position = _transportStoppedPosition - interval.Start;
        if (position >= interval.Duration) position = 0;
        // Start through the same owner so both native callback generations and
        // the UI generation are fresh. The new playlist starts at this chapter,
        // so its seek offset is the local time rather than the old tail offset.
        Start(group, chapter, 0);
        return position == 0 || SeekChapterTransport(_transportGeneration, chapter, position);
    }
    public void ReleaseEnhancedPause()
    {
        if (!_initialized) return;
        for (int slot = 0; slot < _players.Length; slot++)
            if (_players[slot].StreamPaused) _players[slot].StreamPaused = false;
    }
    private void ClearTransport()
    {
        _transportGeneration++; _transportGroup = -1; _transportEnds = null;
        _transportStopped = false; _transportStoppedPosition = 0;
    }
    public void RetireSelection(int rawDuration)
    {
        NeedTitle();
        if (rawDuration is not (60 or 120)) throw new InvalidDataException("Unadmitted Special Voice retirement");
        RetireAll(rawDuration);
    }
    public void EndGroup()
    {
        if (!_initialized || !_groupOpen) return;
        RetireAll(NativeVoiceDramaDispatchPolicy.RawCleanupRetirementArgument); _groupOpen = false;
    }
    private void RetireAll(int duration)
    {
        // A paused private decoder must be able to finish the existing fade.
        ReleaseEnhancedPause(); ClearTransport();
        foreach (var envelope in _envelopes) envelope.Stop(duration);
        CurrentPublicId = _lastChapter = -1; _chainSelected = false;
    }
    private void RetireNow(int slot)
    {
        _generations[slot]++;
        if (_finished[slot] != null) { _players[slot].Finished -= _finished[slot]; _finished[slot] = null; }
        if (_players[slot].StreamPaused) _players[slot].StreamPaused = false;
        _players[slot].StopStream(0); _envelopes[slot].Reset(); _seekAnchored[slot] = false;
        _chains[slot] = null; _chapterEnds[slot] = null;
    }
    private bool HasWork => _groupOpen || _sharedRetirementPending || _envelopes[0].Active || _envelopes[1].Active;
    public override void _Process(double delta)
    {
        if (!_initialized) return;
        if (_engine.State != Wa2EngineMain.GameState.TITLE)
        {
            // A quick return->story/load must not strand private players with
            // paused fades. Relinquish them; GAME keeps its own music clock.
            RetireForStoryTransition(); return;
        }
        if (!HasWork) { _seconds = 0; return; }
        RefreshChapter(); _seconds += Math.Clamp(delta, 0, 1); int steps = 0;
        // Explicit native60Hz menu policy; no original wall-clock/catch-up
        // equality and no double stepping of the GAME-owned scheduler.
        while (_seconds >= 1.0 / 60 && steps++ < 60)
        {
            _seconds -= 1.0 / 60;
            if (_sharedRetirementPending)
            {
                if (!ReferenceEquals(_engine.SoundMgr.CurrentBgmPlayer, _sharedRetirementPlayer) ||
                    _sharedRetirementPlayer.Generation != _sharedRetirementGeneration) _sharedRetirementPending = false;
                else
                {
                    _engine.SoundMgr.StepMusic();
                    if (_sharedRetirementPlayer.Stream == null ||
                        _sharedRetirementPlayer.Generation != _sharedRetirementGeneration) _sharedRetirementPending = false;
                }
            }
            for (int slot = 0; slot < _players.Length; slot++)
            {
                var envelope = _envelopes[slot]; if (!envelope.Active) continue;
                if (_players[slot].Stream == null || envelope.Step())
                { RetireNow(slot); if (slot == _selected) CurrentPublicId = -1; }
                else _players[slot].SetVolume(envelope.Current, 0);
            }
        }
    }
    public void RetireForStoryTransition()
    {
        if (!_initialized) return;
        _bank.ClearCachedStreams();
        if (HasWork || _chainSelected)
            for (int slot = 0; slot < _players.Length; slot++) RetireNow(slot);
        _groupOpen = _chainSelected = _sharedRetirementPending = false;
        ClearTransport();
        CurrentPublicId = _lastChapter = -1; _seconds = 0;
    }
    public override void _ExitTree()
    {
        if (!_initialized) return;
        _bank.ClearCachedStreams();
        for (int slot = 0; slot < _players.Length; slot++)
            if (GodotObject.IsInstanceValid(_players[slot])) RetireNow(slot);
        _groupOpen = _chainSelected = _sharedRetirementPending = _initialized = false;
        ClearTransport();
    }
}
