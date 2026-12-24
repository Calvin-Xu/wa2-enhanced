// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Maintained Base replay browser; inherited API provenance in UPSTREAM.json.
// Retained Base42dac0 source controls this menu. Host replay handoff is explicit.
using System;
using System.Collections.Generic;
using Godot;

public partial class SceneReplayMenu : BasePage
{
    [Export] public HBoxContainer Tabs;
    [Export] public GridContainer SceneSlots;
    public int _pageNum;

    // Required before native Open. Installation presence is not a new SYS flag.
    public Func<bool> OriginalIcAvailable;
    // REQUIRED for activation. The host must qualify the next source-step
    // menu cleanup, Title state8 and StartScript/OpenGame before wiring this. This candidate does not reuse an unproved extra
    // TitleMenu close animation or invent a direct scene/script jump.
    public Action<NativeSceneReplayPolicy.EntryRequest> QualifiedReplayHandoff;
    public Func<int> IntroDurationUpdates;
    public Func<int> PageDurationUpdates;

    private bool NativeBase => NativePlayerMode.Enabled &&
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" &&
        _engine.Lang == Wa2EngineMain.Language.JP;
    private enum PagePhase { None, Outgoing, Incoming }
    private PagePhase _pagePhase;
    private Control _surface;
    private Window _window;
    private bool _configured, _opening, _closing, _starting, _icAvailable;
    private bool _hasPagePose, _incomingPagePose, _pageFinishedThisFrame;
    private bool _activationFromPage, _pointerKnown;
    private int _pageCounter, _pageDirection, _requestedPage, _introCounter;
    private int _hoverId = -1, _chromeHoverId = -1, _activationId = -1, _soundPrevious = -1;
    private Vector2 _pointer;
    private ulong _motionRevision, _soundRevision;
    private float _cardAlpha = 1, _cardShift, _cardScale = 1;
    private float _introR, _introAlpha = 1, _introScale = 1;
    private double _seconds, _musicSeconds;
    private readonly NativeSceneReplayPolicy.CardState[] _cards =
        new NativeSceneReplayPolicy.CardState[12];
    private readonly Texture2D[] _cardTextures = new Texture2D[12];
    private readonly Dictionary<string, Texture2D> _uiTextures = new();
    private AudioStream _hoverSound, _pageSound, _selectSound, _cancelSound;
    private const double NativeUpdateRate = 60.0;
    private const int MaxCatchupUpdates = 60;

    public bool OwnsReplayMenu => IsVisibleInTree() &&
        !AnimationPlayer.IsPlaying() && _engine.UiMgr.UiQueue.Count > 0 &&
        _engine.UiMgr.UiQueue.Peek() == this;
    // The host Back() must gate this BEFORE requesting its own cancel cue.
    public bool CanClose => !_configured || (!_opening && !_closing && !_starting &&
        _pagePhase == PagePhase.None);
    public bool ReplayActivationQualified => QualifiedReplayHandoff != null;
    private bool OwnsInput => OwnsReplayMenu &&
        GodotObject.IsInstanceValid(_window) && _window.HasFocus();
    private bool BrowserInput => OwnsInput && CanClose;

    public override void _Ready()
    {
        base._Ready();
        for (int i = 0; i < 2; i++)
        {
            int page = i;
            Tabs.GetChild<Wa2Button>(i).ButtonDown += () =>
            { if (!_configured) { _pageNum = page; UpdatePage(); } };
        }
        for (int i = 0; i < 12; i++)
        {
            int slot = i;
            SceneSlots.GetChild<Wa2Button>(i).ButtonDown += () =>
            { if (!_configured) OnSelectScene(_pageNum * 12 + slot + 1); };
        }
    }

    public override void Open()
    {
        if (NativeBase)
        {
            if (!NativeSceneReplayPolicy.CatalogMatchesOriginalNumericProjection(Wa2Def.SceneSlots))
                throw new InvalidOperationException("Scene replay catalog differs from authenticated original24 rows");
            if (OriginalIcAvailable == null)
                throw new InvalidOperationException("Scene replay IC installation admission is not qualified");
            _icAvailable = OriginalIcAvailable();
            ConfigureNative();
        }
        _starting = false; _pagePhase = PagePhase.None;
        _seconds = _musicSeconds = 0; ClearPointer();
        _engine.ReplayMode = 0; // Original42db4f initialization; no SYS write.
        if (!_configured)
        {
            _engine.SoundMgr.PlayBgm(15); UpdatePage(); base.Open();
            Tabs.GetChild<Wa2Button>(_pageNum).GrabFocus(); return;
        }
        _pageNum = Math.Clamp(_pageNum, 0, 1);
        _engine.SoundMgr.PlayScriptBgm(15, 0, true, 255);
        BindPage(); ResetCardPose();
        AnimationPlayer.Stop(); Scale = Vector2.One; Modulate = Colors.White;
        _opening = true; _closing = false; _introCounter = 0;
        _introR = 1; _introAlpha = 0; _introScale = 1.1f;
        BgmPlayer.Hide(); Show(); _surface.QueueRedraw();
    }

    public override void Close()
    {
        if (!CanClose) return;
        _engine.ReplayMode = 0;
        if (!_configured) { ClearPointer(); base.Close(); return; }
        _closing = true; _opening = false; _introCounter = 0;
        ClearPointer(); _seconds = 0; BgmPlayer.Hide();
    }

    public override void FaseClose()
    {
        _pagePhase = PagePhase.None; _opening = _closing = false;
        ClearPointer(); BgmPlayer.Hide(); base.FaseClose();
    }

    public override void OnCloseAnimationFinished()
    {
        _pagePhase = PagePhase.None; _opening = _closing = false; _seconds = 0;
        base.OnCloseAnimationFinished();
        // Inherited caller-level return; original whole title ownership needs
        // its own retained state8/return source and actual Wine confirmation.
        _engine.SoundMgr.PlayBgm(31);
    }

    private void ConfigureNative()
    {
        if (_configured) return;
        Tabs.Hide(); SceneSlots.Hide(); ExitBtn.Hide();
        GetNodeOrNull<TextureRect>("TextureRect")?.Hide();
        foreach (string name in new[] { "ColorRect", "Logo", "PageTop", "PageBottom" })
            GetNodeOrNull<CanvasItem>(name)?.Hide();
        _surface = new Control {
            Name = "OriginalSceneReplaySurface", Position = Vector2.Zero,
            Size = new Vector2(1280, 720), MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear
        };
        AddChild(_surface);
        MoveChild(BgmPlayer, GetChildCount() - 1);
        // Source18/19 use meter24,688 and track text24,696. Shared meter
        // dynamics remain the existing native adapter, not new original proof.
        BgmPlayer.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        BgmPlayer.Position = new Vector2(24, 688); BgmPlayer.Size = new Vector2(264, 24);
        BgmPlayer.BgmName.Position = new Vector2(0, 8);
        _surface.Draw += DrawReplay;
        _window = GetWindow();
        _window.MouseExited += ClearPointer;
        _window.FocusExited += ClearPointer;
        _window.SizeChanged += ClearPointer;
        _configured = true;
    }

    private void BindPage()
    {
        for (int i = 0; i < 12; i++)
        {
            _cards[i] = NativeSceneReplayPolicy.ReadCard(Wa2Def.SceneSlots,
                _pageNum, i, _icAvailable, _engine.ReadSysFlag);
            _cardTextures[i] = _cards[i].Visible ? RawTexture(_cards[i].TexturePath) : null;
        }
        _surface.QueueRedraw();
    }

    private void ResetCardPose()
    {
        _cardAlpha = 1; _cardShift = 0; _cardScale = 1;
        _hasPagePose = _incomingPagePose = false;
    }

    private void RequestPage(NativeSceneReplayPolicy.PageRequest request)
    {
        if (!BrowserInput || !request.Changed) return;
        _requestedPage = request.Page; _pageDirection = request.Direction;
        _pageCounter = 0; _pagePhase = PagePhase.Outgoing; _seconds = 0;
        _activationFromPage = true;
        _hoverId = -1; _soundPrevious = -1; _soundRevision = _motionRevision;
        _pageSound ??= LoadCue(9015); _engine.SoundMgr.PlaySysSe(_pageSound);
    }

    private void PageUpdate()
    {
        _hasPagePose = true;
        int duration = Math.Max(0, PageDurationUpdates?.Invoke() ?? 7);
        _pageCounter++;
        if (_pagePhase == PagePhase.Outgoing)
        {
            bool terminal = _pageCounter >= duration;
            // Original42f235 terminal is1 even when D0; no divide by zero.
            float p = terminal ? 1 : Math.Min((float)(_pageCounter + 1) / duration, 1);
            if (terminal)
            {
                _pageNum = _requestedPage; BindPage();
                _pagePhase = PagePhase.Incoming; _pageCounter = 0;
            }
            _cardShift = 32 * _pageDirection * p;
            _cardAlpha = ClampAlpha(256.0 * (1.0 - p)) / 255f;
            _cardScale = _pageDirection == 0 ? (float)(1 + 0.10000000149011612 * p) : 1;
            _incomingPagePose = false;
        }
        else
        {
            bool terminal = _pageCounter >= duration;
            float p = terminal ? 0 : (float)(duration - _pageCounter) / duration;
            _cardShift = -32 * _pageDirection * p;
            _cardAlpha = ClampAlpha(256.0 * (1.0 - p)) / 255f;
            _cardScale = _pageDirection == 0 ? (float)(1 - 0.05000000074505806 * p) : 1;
            _incomingPagePose = true;
            if (terminal)
            { _pagePhase = PagePhase.None; _pageCounter = 0; _pageFinishedThisFrame = true; }
        }
        _surface.QueueRedraw();
    }

    private void IntroUpdate()
    {
        int duration = Math.Max(0, IntroDurationUpdates?.Invoke() ?? 15);
        _introCounter++;
        bool terminal = _introCounter >= duration;
        _introR = terminal ? (_closing ? 1 : 0) : _closing ?
            (float)_introCounter / duration : (float)(duration - _introCounter) / duration;
        _introAlpha = ClampAlpha(256.0 * (1.0 - _introR)) / 255f;
        _introScale = (float)(1 + 0.10000000149011612 * _introR);
        _surface.QueueRedraw();
        if (!terminal) return;
        if (_closing) { _closing = false; OnCloseAnimationFinished(); }
        else { _opening = false; _introCounter = 0; BgmPlayer.Show(); }
    }

    public override void _Process(double delta)
    {
        if (!_configured) return;
        if (OwnsReplayMenu && _engine.State != Wa2EngineMain.GameState.GAME)
        {
            _musicSeconds = Math.Min(1, _musicSeconds + Math.Max(0, delta));
            int musicUpdates = 0;
            while (_musicSeconds >= 1 / NativeUpdateRate && musicUpdates++ < MaxCatchupUpdates)
            { _musicSeconds -= 1 / NativeUpdateRate; _engine.SoundMgr.StepMusic(); }
        }
        else _musicSeconds = 0;
        if (!OwnsInput) { _seconds = 0; ClearPointer(); return; }
        // Explicit native60Hz scheduling; source equations alone prove no rate.
        if (_opening || _closing || _pagePhase != PagePhase.None)
        {
            _seconds = Math.Min(1, _seconds + Math.Max(0, delta));
            int updates = 0;
            while (_seconds >= 1 / NativeUpdateRate && updates++ < MaxCatchupUpdates &&
                (_opening || _closing || _pagePhase != PagePhase.None))
            {
                _seconds -= 1 / NativeUpdateRate;
                if (_opening || _closing) IntroUpdate(); else PageUpdate();
            }
        }
        else _seconds = 0;
        if (_pageFinishedThisFrame) _pageFinishedThisFrame = false;
        else RefreshHover();
    }

    public override void _Input(InputEvent input)
    {
        if (!_configured || input is not InputEventMouse mouse ||
            input is not InputEventMouseMotion && input is not InputEventMouseButton ||
            !GodotObject.IsInstanceValid(_window) || mouse.WindowId != _window.GetWindowId() ||
            !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        if (!BrowserInput)
        {
            if (OwnsInput)
            { _pointerKnown = true; _pointer = mouse.Position; _soundPrevious = -1; _soundRevision = _motionRevision; }
            else ClearPointer();
            return;
        }
        if (input is InputEventMouseMotion motion && float.IsFinite(motion.Relative.X) &&
            float.IsFinite(motion.Relative.Y) && motion.Relative != Vector2.Zero &&
            (!_pointerKnown || mouse.Position != _pointer)) _motionRevision++;
        else if (input is InputEventMouseButton) _soundRevision = _motionRevision;
        _pointerKnown = true; _pointer = mouse.Position; RefreshHover();
        if (input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Right && button.Pressed && CanClose)
        { PlayCancelCue(); Close(); GetViewport().SetInputAsHandled(); return; }
        if (button.ButtonIndex != MouseButton.Left) return;
        if (!button.Pressed) { _activationId = -1; _surface.QueueRedraw(); return; }
        int selected = _hoverId;
        if (selected < 0) return;
        _activationId = selected; _chromeHoverId = selected;
        GetViewport().SetInputAsHandled();
        if (selected < 12) OnSelectScene(_pageNum * 12 + selected + 1);
        else if (selected is 20 or 21)
            RequestPage(NativeSceneReplayPolicy.SelectPage(_pageNum, selected - 20));
        else if (selected == 31) RequestPage(NativeSceneReplayPolicy.PreviousPage(_pageNum));
        else if (selected == 32) RequestPage(NativeSceneReplayPolicy.NextPage(_pageNum));
        else if (selected == 30) { PlayCancelCue(); Close(); }
    }

    public void OnSelectScene(int replayMode)
    {
        if (!_configured) { StartInheritedReplay(replayMode); return; }
        if (!BrowserInput || replayMode < 1 || replayMode > 24) return;
        if (QualifiedReplayHandoff == null)
        {
            GD.PushWarning("Replay activation refused: Title state8 handoff is not source-qualified");
            return;
        }
        int ordinal = replayMode - 1;
        // Re-read actual eligibility at activation; no cached/forged card admits it.
        var card = NativeSceneReplayPolicy.ReadCard(Wa2Def.SceneSlots,
            ordinal / 12, ordinal % 12, _icAvailable, _engine.ReadSysFlag);
        var request = NativeSceneReplayPolicy.Activate(card);
        if (!request.Start) return;
        _starting = true;
        _selectSound ??= LoadCue(9212); _engine.SoundMgr.PlaySysSe(_selectSound);
        _engine.SoundMgr.StopScriptBgm(request.RawStopMusicDuration);
        _engine.ReplayMode = request.ReplayMode;
        // Original active state only records cleanup state1/result5. The
        // qualified host owns the NEXT source-step FaseClose(), then the
        // separate45-callback Title transition. No same-input-callback pop.
        QualifiedReplayHandoff(request);
    }

    private async void StartInheritedReplay(int replayMode)
    {
        // Retain the existing research fallback, never a new Base fidelity claim.
        if (replayMode < 1 || replayMode > 24) return;
        _engine.ReplayMode = replayMode; FaseClose();
        _engine.UiMgr.TitleMenu.AnimationPlayer.Play("close");
        await ToSignal(_engine.UiMgr.TitleMenu.AnimationPlayer, AnimationMixer.SignalName.AnimationFinished);
        _engine.StartScript("9999"); _engine.UiMgr.OpenGame();
    }

    private void RefreshHover()
    {
        if (!BrowserInput) { _soundPrevious = -1; _soundRevision = _motionRevision; return; }
        if (_activationFromPage) { _activationId = -1; _activationFromPage = false; }
        int selected = _pointerKnown && TryLocalPointer(out Vector2 p) ? Hit(p) : -1;
        bool moved = _motionRevision != _soundRevision; _soundRevision = _motionRevision;
        if (moved && selected >= 0 && selected != _soundPrevious)
        { _hoverSound ??= LoadCue(9211); _engine.SoundMgr.PlaySysSe(_hoverSound); }
        _soundPrevious = selected; _chromeHoverId = selected;
        if (_hoverId != selected) { _hoverId = selected; _surface.QueueRedraw(); }
    }

    private int Hit(Vector2 p)
    {
        for (int i = 0; i < 12; i++)
            if (_cards[i].CanOpen && new Rect2(104 + 272 * (i % 4), 116 + 160 * (i / 4), 256, 144).HasPoint(p)) return i;
        for (int page = 0; page < 2; page++) if (TabRect(page).HasPoint(p)) return 20 + page;
        if (new Rect2(1164, 688, 56, 24).HasPoint(p)) return 30;
        if (new Rect2(440, 600, 48, 64).HasPoint(p)) return 31;
        if (new Rect2(792, 600, 48, 64).HasPoint(p)) return 32;
        return -1;
    }

    private static Rect2 TabRect(int page) => new(1148 + 60 * page, 72, 60, 32);
    private bool TryLocalPointer(out Vector2 point)
    {
        var transform = GetGlobalTransformWithCanvas(); float determinant = transform.Determinant();
        point = Vector2.Zero;
        if (!float.IsFinite(determinant) || determinant == 0) return false;
        point = transform.AffineInverse() * _pointer;
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }

    private void DrawReplay()
    {
        var chromeTint = new Color(1, 1, 1, _introAlpha);
        _surface.DrawRect(new Rect2(0, 0, 1280, 720),
            new Color(0, 0, 0, ClampAlpha(128.0 * (1.0 - _introR)) / 255f));
        // The own-source remaining x87zero is headerX; only Y moves by-32p.
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_06000"),
            new Rect2(0, -32 * _introR, 1280, 40), new Rect2(0, 0, 1280, 40), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_09000"),
            new Rect2(0, 664 + 32 * _introR, 1280, 56), new Rect2(0, 0, 1280, 56), chromeTint);
        var tint = new Color(1, 1, 1, _cardAlpha * _introAlpha);
        for (int i = 0; i < 12; i++)
        {
            var card = _cards[i]; if (!card.Visible) continue;
            int col = i % 4, row = i / 4; bool locked = !card.CanOpen;
            bool placeholderPose = locked && (!_hasPagePose || _incomingPagePose);
            float x = placeholderPose ? 96 : 104, y = placeholderPose ? 112 : 116;
            EnhancedUiArtwork.DrawRect(_surface, _cardTextures[i], Scaled(new Rect2(
                x + 272 * col + _cardShift, y + 160 * row, locked ? 272 : 256, locked ? 160 : 144)), false, tint);
            // Original locked branch42e630 deletes scene+40; no duplicate frame.
            if (card.CanOpen)
                EnhancedUiArtwork.DrawRect(_surface, UiTexture(_hoverId == i ? "sys_05100" : "sys_05110"),
                    Scaled(new Rect2(96 + 272 * col + _cardShift, 112 + 160 * row, 272, 160)), false, tint);
        }
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05200"),
            IntroScaled(new Rect2(280, 86, 1000, 24)), new Rect2(0, 0, 1000, 24), chromeTint);
        int selectedPage = _pagePhase == PagePhase.None ? _pageNum : _requestedPage;
        for (int page = 0; page < 2; page++)
        {
            int y = page == selectedPage ? 0 : _chromeHoverId == 20 + page ? 32 : 64;
            EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05201"), IntroScaled(TabRect(page)),
                new Rect2(60 * page, y, 60, 32), chromeTint);
        }
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05020"), IntroScaled(new Rect2(440, 600, 48, 64)),
            new Rect2(_activationId == 31 ? 96 : _chromeHoverId == 31 ? 48 : 0, 0, 48, 64), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05020"), IntroScaled(new Rect2(792, 600, 48, 64)),
            new Rect2(_activationId == 32 ? 96 : _chromeHoverId == 32 ? 48 : 0, 64, 48, 64), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_06021"), IntroScaled(new Rect2(496, 608, 288, 40)),
            new Rect2(0, 0, 288, 40), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_04010"), IntroScaled(new Rect2(40, 0, 304, 168)),
            new Rect2(0, 0, 304, 168), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05300"), IntroScaled(new Rect2(104, 624, 288, 24)),
            new Rect2(0, 0, 288, 24), chromeTint);
        if (_hoverId is >= 0 and < 12)
            EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05301"), IntroScaled(new Rect2(104, 608, 288, 16)),
                new Rect2(0, 16 * (12 * _pageNum + _hoverId), 288, 16), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_09100"),
            new Rect2(1164, 688 + 32 * _introR, 56, 24),
            new Rect2(0, _activationId == 30 ? 48 : _chromeHoverId == 30 ? 24 : 0, 56, 24), chromeTint);
    }

    private Rect2 Scaled(Rect2 rect)
    {
        Vector2 pivot = new(640, 360); float scale = _cardScale * _introScale;
        return new Rect2(pivot + (rect.Position - pivot) * scale, rect.Size * scale);
    }
    private Rect2 IntroScaled(Rect2 rect)
    {
        Vector2 pivot = new(640, 360);
        return new Rect2(pivot + (rect.Position - pivot) * _introScale, rect.Size * _introScale);
    }
    private Texture2D UiTexture(string name)
    {
        if (!_uiTextures.TryGetValue(name, out var texture))
            _uiTextures.Add(name, texture = RawTexture(name + ".tga"));
        return texture;
    }
    private static Texture2D RawTexture(string name) => CGModeMenu.RawTexture(name);
    private static AudioStream LoadCue(int id) => ResourceLoader.Load<AudioStream>($"res://assets/se/SE_{id:D4}.wa2wav");
    private void PlayCancelCue()
    { _cancelSound ??= LoadCue(9213); _engine.SoundMgr.PlaySysSe(_cancelSound); }
    private static int ClampAlpha(double value) => Math.Clamp((int)value, 0, 255);

    private void ClearPointer()
    {
        _pointerKnown = false; _hoverId = _soundPrevious = -1;
        if (_pagePhase == PagePhase.None && !_closing)
        { _chromeHoverId = _activationId = -1; _activationFromPage = false; }
        _soundRevision = _motionRevision; _surface?.QueueRedraw();
    }
    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(_window))
        {
            _window.MouseExited -= ClearPointer; _window.FocusExited -= ClearPointer;
            _window.SizeChanged -= ClearPointer;
        }
        _pagePhase = PagePhase.None;
    }

    public void UpdatePage()
    {
        if (_configured) { BindPage(); ResetCardPose(); return; }
        // Existing research fallback, not the qualified Base native path.
        for (int i = 0; i < 12; i++)
        {
            var button = SceneSlots.GetChild<Wa2Button>(i);
            var row = Wa2Def.SceneSlots[i + _pageNum * 12];
            button.GetChild<TextureRect>(0).Texture = null;
            button.Disabled = _engine.ReadSysFlag(row.Item5) != 1;
            string resource = !button.Disabled ? "sys_05903" : row.Item2 == 0 ? "sys_05900" :
                row.Item2 == 1 ? "sys_05901" : "sys_05902";
            button.TextureNormal = ResourceLoader.Load<Texture2D>($"res://assets/grp/{resource}.wa2tex");
            if (!button.Disabled) button.GetChild<TextureRect>(0).Texture = Wa2Resource.GetTvImage(row.Item1);
        }
    }
}
