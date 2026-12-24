// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Extends inherited dorakyuraduang/wa2-godot VoiceMessageMenu; see UPSTREAM.json.
// PRIVATE SOURCE CANDIDATE. Native shader/audio/clock parity remains unverified.
using Godot;
using System;
using System.Collections.Generic;

public partial class VoiceMessageMenu : BasePage
{
    [Export] public HBoxContainer VoiceButtonContainer;
    [Export] public TextureRect VoiceTexture;
    [Export] public Wa2Button BackButton;

    // Integration frontiers: the existing native frontend is deliberately not
    // relabelled an original461400 resource/volume implementation. Caller must
    // provide the original voice-setting mapping before strict muted-mode tests.
    public Func<int> OriginalVoiceSetting;
    public Action ReturningToBonusMusicPolicy;
    public Action<Control> QualifiedVoiceMeterDraw;
    private NativeCompletionVoiceMeterTap _voiceMeter;
    public Func<int> IntroDurationUpdates;
    public bool NativeAdapterEnabled = true;
    private bool NativeBase => NativeAdapterEnabled && NativePlayerMode.Enabled &&
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" &&
        _engine.Lang == Wa2EngineMain.Language.JP;

    private enum Phase { Closed, Opening, Selector, Portrait, Closing, CleanupPending }
    private Phase _phase;
    private bool _configured, _pointerKnown, _naturalFinish;
    private Control _surface;
    private Window _window;
    private Vector2 _pointer;
    private int _hover = -1, _pressed = -1, _selected = -1, _counter;
    private float _r, _alpha = 1, _scale = 1;
    private double _seconds, _musicSeconds;
    private long _voiceGeneration;
    private long _activeVoiceGeneration = -1;
    private int _activeVoiceSelection = -1;
    private Wa2Audio _activeVoicePlayer;
    private AudioStream _activeVoiceStream;
    private Action _finishHandler;
    private Wa2Audio _fallbackFinishPlayer;
    private bool _fallbackFinishSubscribed;
    private readonly Dictionary<string, Texture2D> _textures = new();
    private AudioStream _selectCue, _cancelCue;
    private const double UpdateRate = 60.0; // Native scheduler policy only.

    public bool OwnsNativeAdapter => _configured && IsVisibleInTree() &&
        _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this;
    public bool CanClose => !_configured || _phase is Phase.Selector or Phase.Portrait;
    private bool OwnsInput => OwnsNativeAdapter && GodotObject.IsInstanceValid(_window) && _window.HasFocus();

    public override void _Ready()
    {
        base._Ready();
        // Existing non-Base research fallback, unchanged selection order.
        int[] indices = { 3, 1, 0, 2, 4 };
        for (int i = 0; i < indices.Length; i++)
        { int n = indices[i]; VoiceButtonContainer.GetChild<Wa2Button>(i).ButtonDown += () => { if (!_configured) PlayVoiceMessage(n); }; }
        BackButton.ButtonDown += () => { if (!_configured) OnBackButtonDown(); };
    }

    private void ConfigureNative()
    {
        if (_configured) return;
        AnimationPlayer.Stop();
        foreach (Node child in GetChildren())
            if (child is Control control) control.Hide();
        _surface = new Control { Name = "OriginalCompletionSurface", Size = new Vector2(1280,720), MouseFilter = MouseFilterEnum.Ignore };
        AddChild(_surface); _surface.Draw += DrawMode;
        _window = GetWindow();
        _window.MouseExited += ClearPointer; _window.FocusExited += ClearPointer; _window.SizeChanged += ClearPointer;
        OriginalVoiceSetting ??= () => _engine.Prefs.GetConfig("voice");
        ReturningToBonusMusicPolicy ??= () => _engine.SoundMgr.PlayScriptBgm(31, 0, true, 255);
        _voiceMeter = new NativeCompletionVoiceMeterTap { Name = "NativeCompletionVoiceMeter" };
        AddChild(_voiceMeter); _voiceMeter.Initialize(_engine, this);
        QualifiedVoiceMeterDraw ??= DrawNativeVoiceMeter;
        _configured = true;
    }

    public override void Open()
    {
        if (!NativeBase)
        { base.Open(); _engine.SoundMgr.StopBgm(); AttachFallbackFinish(); return; }
        if (_engine.State != Wa2EngineMain.GameState.TITLE ||
            _engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != _engine.UiMgr.TitleMenu ||
            !NativeTitlePolicy.Read(_engine.ReadSysFlag).VoiceMessages)
            throw new InvalidOperationException("Completion messages require ordinary eligible Base Title");
        ConfigureNative(); AnimationPlayer.Stop(); Scale = Vector2.One; Modulate = Colors.White;
        RetireVoice(); ClearPointer(); _selected = -1; _counter = 0; _seconds = _musicSeconds = 0;
        _phase = Phase.Opening; _r = 1; ApplyPose(); _surface.Show(); Show();
        _engine.SoundMgr.StopScriptBgm(NativeCompletionMessagePolicy.RawBgmRetirement);
    }

    // The inherited fallback owns a Finished connection only after its Open.
    // An unused Base menu must not disconnect another player's subscribers.
    private void AttachFallbackFinish()
    {
        var player = _engine.SoundMgr.GetVoicePlayer(0);
        if (_fallbackFinishSubscribed && _fallbackFinishPlayer == player) return;
        DetachFallbackFinish();
        player.Finished += OnBackButtonDown;
        _fallbackFinishPlayer = player;
        _fallbackFinishSubscribed = true;
    }

    private void DetachFallbackFinish()
    {
        if (!_fallbackFinishSubscribed) return;
        var player = _fallbackFinishPlayer;
        _fallbackFinishSubscribed = false;
        _fallbackFinishPlayer = null;
        if (GodotObject.IsInstanceValid(player)) player.Finished -= OnBackButtonDown;
    }

    public override void Close()
    {
        if (!_configured)
        {
            if (VoiceTexture.Visible) OnBackButtonDown();
            else { base.Close(); DetachFallbackFinish(); }
            return;
        }
        if (!CanClose) return;
        // Exit32 closes the entire mode, including a visible portrait.
        RetireVoice(); _counter = 0; _phase = Phase.Closing; _r = 0; ApplyPose();
    }

    // Wa2EngineMain.Back must call this BEFORE its unconditional9213 cue and
    // return immediately. Native Escape binding itself is not original-key proof.
    public void HandleNativeCancel()
    {
        if (!OwnsInput || !CanClose) return;
        if (_phase == Phase.Portrait) ReturnFromPortrait(false);
        else { CancelCue(); Close(); }
    }

    private void BeginSelection(int selection)
    {
        int index = NativeCompletionMessagePolicy.NativeVoiceMessageIndex(selection);
        _ = Texture(NativeCompletionMessagePolicy.PortraitResource(selection));
        RetireVoice(); _selected = selection; _counter = 0; _naturalFinish = false;
        _phase = Phase.Portrait;
        // Retain the existing native9500 stream frontend, isolated to channel0.
        // Sourcebasename identity is qualified; backend extension/volume parity
        // must be measured separately rather than changing the shared service.
        _engine.SoundMgr.PlayVoiceMessage(index);
        var player = _engine.SoundMgr.GetVoicePlayer(0);
        AudioStream stream = player.Stream;
        if (stream == null) throw new InvalidOperationException("Native completion frontend did not publish a stream");
        long generation = ++_voiceGeneration;
        _activeVoiceGeneration = generation; _activeVoiceSelection = selection;
        _activeVoicePlayer = player; _activeVoiceStream = stream;
        _finishHandler = () =>
        {
            // SoundMgr's earlier Finished subscriber legitimately clears the
            // player's Stream. Match OUR exact live invocation, not that field
            // after shared cleanup. No blanket null-stream/stale acceptance.
            if (generation != _voiceGeneration || _activeVoiceGeneration != generation ||
                _phase != Phase.Portrait || _selected != selection ||
                _activeVoiceSelection != selection || _activeVoicePlayer != player ||
                _activeVoiceStream != stream) return;
            _naturalFinish = true;
        };
        player.Finished += _finishHandler;
        _selectCue ??= ResourceLoader.Load<AudioStream>("res://assets/se/SE_9212.wa2wav");
        _engine.SoundMgr.PlaySysSe(_selectCue);
        _engine.SoundMgr.StopScriptBgm(NativeCompletionMessagePolicy.RawBgmRetirement);
        _surface.QueueRedraw();
    }

    private void RetireVoice()
    {
        // Invalidate before detaching/stopping so a queued prior Finished
        // cannot complete this or a later play, including the same selection.
        _voiceGeneration++; _naturalFinish = false;
        _voiceMeter?.Release();
        _activeVoiceGeneration = -1; _activeVoiceSelection = -1;
        _activeVoicePlayer = null; _activeVoiceStream = null;
        if (_engine == null || !GodotObject.IsInstanceValid(_engine.SoundMgr))
        { _finishHandler = null; return; }
        var player = _engine.SoundMgr.GetVoicePlayer(0);
        if (!GodotObject.IsInstanceValid(player)) { _finishHandler = null; return; }
        if (_finishHandler != null) { player.Finished -= _finishHandler; _finishHandler = null; }
        _engine.SoundMgr.StopVoice(0);
    }

    private void ReturnFromPortrait(bool natural)
    {
        // A missing raw-setting adapter leaves only the prior native normal
        // voice-enabled domain. Disabled-voice fidelity remains an OPEN gate.
        int rawSetting = OriginalVoiceSetting?.Invoke() ?? 1;
        var player = _engine.SoundMgr.GetVoicePlayer(0);
        // The caller's 'natural' hint is not completion authority. A manual
        // input after legitimate shared retirement sees the actual absent
        // stream/recorded finish and must not emit an active-voice cancel cue.
        _ = natural;
        bool absent = _naturalFinish || !GodotObject.IsInstanceValid(player) || player.Stream == null;
        var decision = NativeCompletionMessagePolicy.DecidePortrait(false, !absent,
            false, absent, rawSetting);
        if (decision.RequestCancelCue) CancelCue();
        RetireVoice(); _selected = -1; _counter = 0; _phase = Phase.Selector;
        _pressed = -1; RefreshHover(); _surface.QueueRedraw();
    }

    private void CancelCue()
    { _cancelCue ??= ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav"); _engine.SoundMgr.PlaySysSe(_cancelCue); }

    public override void _Process(double delta)
    {
        if (!_configured || !double.IsFinite(delta) || delta < 0) return;
        if (OwnsNativeAdapter && _engine.State != Wa2EngineMain.GameState.GAME)
        {
            _musicSeconds = Math.Min(1, _musicSeconds + delta);
            for (int i = 0; _musicSeconds >= 1 / UpdateRate && i < 60; i++)
            { _musicSeconds -= 1 / UpdateRate; _engine.SoundMgr.StepMusic(); }
        }
        else _musicSeconds = 0;
        if (!OwnsInput) { _seconds = 0; ClearPointer(); return; }
        _seconds = Math.Min(1, _seconds + delta);
        for (int i = 0; _seconds >= 1 / UpdateRate && i < 60; i++)
        {
            _seconds -= 1 / UpdateRate;
            if (_phase == Phase.CleanupPending)
            {
                // Own state1 cleanup is a separate callback AFTER state3's
                // terminal r1 output. Retire this phase before external calls.
                _phase = Phase.Closed; _selected = -1; _counter = 0; _seconds = 0;
                _engine.UiMgr.ReturnScene();
                if (ReturningToBonusMusicPolicy != null) ReturningToBonusMusicPolicy();
                else _engine.SoundMgr.PlayBgm(31);
                break;
            }
            if (_phase is Phase.Opening or Phase.Closing)
            {
                int duration = IntroDurationUpdates?.Invoke() ?? 15;
                bool terminal = ++_counter >= duration;
                _r = terminal ? (_phase == Phase.Closing ? 1 : 0)
                    : _phase == Phase.Closing ? (float)_counter / duration : (float)(duration - _counter) / duration;
                ApplyPose();
                if (terminal)
                {
                    bool close = _phase == Phase.Closing; _counter = 0;
                    _phase = close ? Phase.CleanupPending : Phase.Selector;
                    if (close)
                    {
                        // Keep r1 and ordinary menu ownership through this
                        // endpoint update; no catch-up cleanup in this call.
                        _seconds = 0;
                        break;
                    }
                }
            }
            else if (_phase == Phase.Portrait)
            { _counter++; if (_naturalFinish) ReturnFromPortrait(true); _surface.QueueRedraw(); }
        }
        RefreshHover();
    }

    private void ApplyPose()
    { _alpha = Math.Clamp((int)(256 * (1.0 - _r)),0,255) / 255f; _scale = (float)(1 + 0.10000000149011612 * _r); _surface?.QueueRedraw(); }
    private void ClearPointer() { _pointerKnown = false; _hover = _pressed = -1; _surface?.QueueRedraw(); }
    private bool LocalPointer(out Vector2 point)
    {
        point = Vector2.Zero; var transform = GetGlobalTransformWithCanvas();
        if (!_pointerKnown || !float.IsFinite(transform.Determinant()) || transform.Determinant() == 0) return false;
        point = transform.AffineInverse() * _pointer; return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
    private int Hit(Vector2 point)
    {
        if (new Rect2(1164,688,56,24).HasPoint(point)) return 32;
        if (_phase == Phase.Portrait) return new Rect2(1056,624,160,40).HasPoint(point) ? 33 : -1;
        for (int i = 0; i < 5; i++) { var r = NativeCompletionMessagePolicy.CardRect(i); if (new Rect2(r.X,r.Y,r.Width,r.Height).HasPoint(point)) return i; }
        return -1;
    }
    private void RefreshHover()
    {
        int next = OwnsInput && CanClose && LocalPointer(out Vector2 p) ? Hit(p) : -1;
        if (_hover != next) { _hover = next; _surface.QueueRedraw(); }
        // No Gallery hover sound copied by analogy; shared44b950 cue owner OPEN.
    }
    public override void _Input(InputEvent input)
    {
        if (!_configured || input is not InputEventMouse mouse || !GodotObject.IsInstanceValid(_window) ||
            mouse.WindowId != _window.GetWindowId() || !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        if (!OwnsInput) { ClearPointer(); return; }
        _pointerKnown = true; _pointer = mouse.Position; RefreshHover();
        if (!CanClose || input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        { HandleNativeCancel(); GetViewport().SetInputAsHandled(); return; }
        if (button.ButtonIndex != MouseButton.Left) return;
        if (!button.Pressed) { _pressed = -1; _surface.QueueRedraw(); return; }
        _pressed = _hover;
        if (_hover < 0) return;
        GetViewport().SetInputAsHandled();
        if (_hover == 32) { if (_phase == Phase.Selector) CancelCue(); Close(); }
        else if (_hover == 33) ReturnFromPortrait(false);
        else if (_phase == Phase.Selector) BeginSelection(_hover);
    }

    private Texture2D Texture(string path)
    {
        if (_textures.TryGetValue(path,out var texture)) return texture;
        byte[] bytes = Wa2Resource.LoadFileBuffer(path);
        using var image = new Godot.Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok)
            throw new System.IO.InvalidDataException("Completion UI resource unavailable: " + path);
        texture = EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), path);
        _textures.Add(path,texture); return texture;
    }
    private void DrawScaled(string name, Rect2 destination, Rect2 source, Color tint)
    {
        var center = new Vector2(640,360);
        destination.Position = center + (destination.Position - center) * _scale;
        destination.Size *= _scale;
        EnhancedUiArtwork.DrawRegion(_surface, Texture(name),destination,source,tint);
    }
    private void DrawMode()
    {
        var white = new Color(1,1,1,_alpha);
        _surface.DrawRect(new Rect2(0,0,1280,720),new Color(0,0,0,Math.Clamp((int)(128*(1.0-_r)),0,255)/255f));
        for (int i = 0; i < 5; i++)
        {
            // Same normal128/255 RGB as the inherited composite, with source
            // selected raw128 restored to255. Final shader parity remains OPEN.
            float rgb = _phase == Phase.Selector && _hover == i ? 1 : 128f/255f;
            DrawScaled("sys_07100.tga",new Rect2(i*256,0,256,720),new Rect2(i*256,0,256,720),new Color(rgb,rgb,rgb,_alpha));
        }
        DrawScaled("sys_07021.tga",new Rect2(496,608,288,40),new Rect2(0,0,288,40),white);
        if (_selected >= 0)
        {
            float alpha = _phase == Phase.Portrait ? NativeCompletionMessagePolicy.PortraitAlphaAfterCallback(_counter)/255f : _alpha;
            DrawScaled(NativeCompletionMessagePolicy.PortraitResource(_selected),new Rect2(0,0,1280,720),new Rect2(0,0,1280,720),new Color(1,1,1,alpha));
            int backRow = _pressed == 33 ? 80 : _hover == 33 ? 40 : 0;
            DrawScaled("sys_07020.tga",new Rect2(1056,624,160,40),new Rect2(0,backRow,160,40),white);
        }
        EnhancedUiArtwork.DrawRegion(_surface, Texture("sys_07000.tga"),new Rect2(0,-32*_r,1280,40),new Rect2(0,0,1280,40),white);
        EnhancedUiArtwork.DrawRegion(_surface, Texture("sys_09000.tga"),new Rect2(0,664+32*_r,1280,56),new Rect2(0,0,1280,56),white);
        int exitRow = _pressed == 32 ? 48 : _hover == 32 ? 24 : 0;
        EnhancedUiArtwork.DrawRegion(_surface, Texture("sys_09100.tga"),new Rect2(1164,688+32*_r,56,24),new Rect2(0,exitRow,56,24),white);
        // Own layerBase+28 is above footer/chrome. No inherited FFT proxy.
        if (_selected >= 0) QualifiedVoiceMeterDraw?.Invoke(_surface);
    }

    // Read-only identity for the owned native tap. No direct-entry, voice
    // selection, flag, clock or audio mutation is exposed through this method.
    internal bool TryGetNativeMeterInvocation(out long generation,
        out Wa2Audio player, out AudioStream stream)
    {
        generation = _activeVoiceGeneration; player = _activeVoicePlayer;
        stream = _activeVoiceStream;
        return _configured && NativeBase && OwnsNativeAdapter &&
            _engine.State == Wa2EngineMain.GameState.TITLE && _phase == Phase.Portrait &&
            !_naturalFinish && _selected >= 0 && _activeVoiceSelection == _selected &&
            generation >= 0 && generation == _voiceGeneration &&
            GodotObject.IsInstanceValid(player) && GodotObject.IsInstanceValid(stream) &&
            player == _engine.SoundMgr.GetVoicePlayer(0) && player.Stream == stream &&
            player.Playing && !player.StreamPaused;
    }

    private void DrawNativeVoiceMeter(Control canvas)
    {
        if (_voiceMeter == null || !_voiceMeter.Display) return;
        // Own Base42b2cb: source0,0 / destination24,688 / dynamicwidth x8.
        // No width clamp, texture resize or Special resource identity is used.
        Texture2D texture = Texture("sys_00301.tga");
        if (!_voiceMeter.TryGetDrawWidth(texture.GetWidth(),texture.GetHeight(),out int width)) return;
        EnhancedUiArtwork.DrawRegion(canvas, texture,
            new Rect2(24,688,width,8),new Rect2(0,0,width,8),Colors.White);
    }

    public void PlayVoiceMessage(int index)
    {
        // This inherited public fallback must not replace channel0 behind an
        // active native invocation without invalidating its generation.
        if (_configured)
        {
            if (!OwnsInput || _phase != Phase.Selector) return;
            for (int selection = 0; selection < 5; selection++)
                if (NativeCompletionMessagePolicy.NativeVoiceMessageIndex(selection) == index)
                { BeginSelection(selection); return; }
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        VoiceTexture.Texture = ResourceLoader.Load<Texture2D>("res://assets/grp/sys_0720"+index+".wa2tex");
        _engine.SoundMgr.PlayVoiceMessage(index); AnimationPlayer.Play("select_char");
    }
    public void OnBackButtonDown() { _engine.SoundMgr.StopVoice(0); VoiceTexture.Hide(); }
    public override void OnCloseAnimationFinished()
    { if (!_configured) { base.OnCloseAnimationFinished(); _engine.SoundMgr.StopVoice(0); _engine.SoundMgr.PlayBgm(31); } }
    public override void _ExitTree()
    {
        if (_configured) RetireVoice();
        DetachFallbackFinish();
        if (GodotObject.IsInstanceValid(_window)) { _window.MouseExited -= ClearPointer; _window.FocusExited -= ClearPointer; _window.SizeChanged -= ClearPointer; }
    }
}
