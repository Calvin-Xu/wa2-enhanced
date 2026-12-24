// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Extends the inherited Wa2Engine CGModeMenu; see runtime/godot/UPSTREAM.json.
// Original Base CG policy and presentation; runtime parity is verified separately.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;

public partial class CGModeMenu : BasePage
{
    // Keep the existing scene's exported names and types unchanged.
    [Export] public HBoxContainer Tabs;
    [Export] public GridContainer CGSlots;
    [Export] public CGViewer CGViewer;
    public List<int> CurCgList = new();
    public int _pageNum;

    // The maintained Base native content guard supplies bundled IC. A host
    // without it must supply its separately qualified installation predicate.
    public Func<bool> LowerPagesAvailable;
    // Source 40ae90(7) is rate/input-dependent. These two callbacks preserve
    // that integration point; a plain native scheduler uses the source literal7.
    public Func<int> PageDurationUpdates;
    public Func<int> IntroDurationUpdates;

    private bool NativeBase => NativePlayerMode.Enabled &&
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" &&
        _engine.Lang == Wa2EngineMain.Language.JP;
    private enum PagePhase { None, Outgoing, Incoming }
    private PagePhase _pagePhase;
    private int _pageCounter, _pageDirection, _requestedPage;
    private int _hoverId = -1, _soundPrevious = -1;
    private int _chromeHoverId = -1, _activationId = -1;
    private bool _activationFromPage, _pageFinishedThisFrame;
    private float _cardAlpha = 1, _cardShift, _cardScale = 1;
    private bool _incomingLockedX;
    private bool _hasPagePose;
    private NativeCgGalleryPolicy.PageWindow _pages;
    private readonly NativeCgGalleryPolicy.CardState[] _cards =
        new NativeCgGalleryPolicy.CardState[12];
    private readonly Texture2D[] _cardTextures = new Texture2D[12];
    private readonly Dictionary<string, Texture2D> _uiTextures = new();
    private Control _surface;
    private Window _window;
    private Vector2 _pointer;
    private bool _pointerKnown, _configured;
    private bool _opening, _closing;
    private int _introCounter;
    private float _introR, _introAlpha = 1, _introScale = 1;
    private ulong _motionRevision, _soundRevision;
    private double _seconds, _musicSeconds;
    private AudioStream _hoverSound, _pageSound, _imageSound, _cancelSound;
    private const double NativeUpdateRate = 60.0;
    private const int MaxCatchupUpdates = 60;

    public bool OwnsGallery => IsVisibleInTree() &&
        !AnimationPlayer.IsPlaying() && _engine.UiMgr.UiQueue.Count > 0 &&
        _engine.UiMgr.UiQueue.Peek() == this;
    // Wa2EngineMain.Back must consult this BEFORE it emits its cancel cue.
    public bool CanClose => !_configured || (!_opening && !_closing &&
        _pagePhase == PagePhase.None && (!CGViewer.Visible || CGViewer.CanClose));
    private bool OwnsInput => OwnsGallery &&
        GodotObject.IsInstanceValid(_window) && _window.HasFocus();
    private bool BrowserInput => OwnsInput && !_opening && !_closing && _pagePhase == PagePhase.None &&
        !CGViewer.Visible;
    internal bool OwnsViewerInput => OwnsInput && !_opening && !_closing && CGViewer.Visible;

    public override void _Ready()
    {
        base._Ready();
        // These handlers are retained only for the research/non-Base fallback.
        for (int i = 0; i < CGSlots.GetChildCount(); i++)
        {
            int slot = i;
            CGSlots.GetChild<Wa2Button>(i).ButtonDown += () =>
            {
                if (_configured) return;
                int[] row = Wa2Def.CgSlot[_pageNum * 12 + slot];
                if (!row.Any(id => _engine.GetCgFlag(id) == 1)) return;
                CurCgList = row.ToList(); CGViewer.Open(CurCgList);
            };
        }
        for (int i = 0; i < Tabs.GetChildCount(); i++)
        {
            int page = i;
            Tabs.GetChild<Wa2Button>(i).ButtonDown += () =>
            {
                if (_configured) return;
                _pageNum = page; UpdatePage();
            };
        }
        CGViewer.Gallery = this;
    }

    public override void Open()
    {
        CGViewer.Close();
        if (NativeBase) ConfigureNative();
        _pagePhase = PagePhase.None; _seconds = _musicSeconds = 0;
        ClearPointer();
        if (_configured) _engine.SoundMgr.PlayScriptBgm(41, 30, true, 255);
        else _engine.SoundMgr.PlayBgm(41);
        if (_configured)
        {
            bool lower = LowerPagesAvailable?.Invoke() ?? _engine.ReadSysFlag(0) != 0;
            _pages = NativeCgGalleryPolicy.EligiblePages(lower, _engine.ReadSysFlag(5));
            _pageNum = _pages.Clamp(_pageNum);
            BindPage(); ResetCardPose();
        }
        else UpdatePage();
        if (_configured)
        {
            // Own exactly one animation path. Inherited root scale/opacity
            // tweens would otherwise transform every source layer twice.
            AnimationPlayer.Stop(); Scale = Vector2.One; Modulate = Colors.White;
            _opening = true; _closing = false; _introCounter = 0;
            _introR = 1; _introAlpha = 0; _introScale = 1.1f;
            BgmPlayer.Hide(); Show(); _surface.QueueRedraw();
        }
        else { base.Open(); Tabs.GetChild<Wa2Button>(_pageNum).GrabFocus(); }
    }

    public override void Close()
    {
        // Wa2EngineMain.Back already owns Escape's9213. Do not play it twice.
        if (!CanClose) return;
        if (CGViewer.Visible)
        {
            CGViewer.Close(); _soundPrevious = -1; _soundRevision = _motionRevision;
            return;
        }
        if (_configured)
        {
            _closing = true; _opening = false; _introCounter = 0;
            ClearPointer(); _seconds = 0;
        }
        else { ClearPointer(); _seconds = 0; base.Close(); }
    }

    public override void FaseClose()
    {
        CGViewer.Close(); _pagePhase = PagePhase.None; _opening = _closing = false; ClearPointer();
        base.FaseClose();
    }

    public override void OnCloseAnimationFinished()
    {
        CGViewer.Close(); _pagePhase = PagePhase.None; _opening = _closing = false; _seconds = 0;
        base.OnCloseAnimationFinished();
        // Existing caller-level return behavior, not a new gallery-body claim.
        _engine.SoundMgr.PlayBgm(31);
    }

    private void ConfigureNative()
    {
        if (_configured) return;
        // Open(), after ordinary archive initialization, owns resource loading.
        // Do not hide individual GridContainer children: that compacts the grid.
        Tabs.Hide(); CGSlots.Hide(); ExitBtn.Hide();
        GetNodeOrNull<TextureRect>("TextureRect")?.Hide();
        foreach (string name in new[] { "ColorRect", "Logo", "PageTop", "PageBottom" })
            GetNodeOrNull<CanvasItem>(name)?.Hide();
        _surface = new Control {
            Name = "OriginalGallerySurface", Position = Vector2.Zero,
            Size = new Vector2(1280, 720), MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear
        };
        AddChild(_surface);
        MoveChild(_surface, CGViewer.GetIndex()); // Viewer is above cards/chrome.
        // Move existing children to the end in draw order. Moving BgmPlayer
        // directly to the viewer index can shift the viewer before it, leaking
        // the footer over a full CG. Source/Wine full CG covers that footer.
        MoveChild(BgmPlayer, GetChildCount() - 1);
        MoveChild(CGViewer, GetChildCount() - 1);
        // Gallery's own42b881..42b92c operands: meter24,688 and text24,696.
        // Keep the shared BgmPlayer unchanged for unrelated pages.
        BgmPlayer.SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        BgmPlayer.Position = new Vector2(24, 688);
        BgmPlayer.Size = new Vector2(264, 24);
        BgmPlayer.BgmName.Position = new Vector2(0, 8);
        _surface.Draw += DrawGallery;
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
            var card = NativeCgGalleryPolicy.ReadCard(
                Wa2Def.CgSlot[_pageNum * 12 + i], _engine.GetCgFlag);
            _cards[i] = card;
            _cardTextures[i] = card.Kind switch {
                NativeCgGalleryPolicy.CardKind.Unlocked => RawTexture($"tv{card.ThumbnailId:D6}.tga"),
                NativeCgGalleryPolicy.CardKind.Locked => UiTexture(
                    NativeCgGalleryPolicy.PlaceholderForPage(_pageNum) switch {
                        NativeCgGalleryPolicy.LockedChapter.Ic => "sys_05900",
                        NativeCgGalleryPolicy.LockedChapter.Cc => "sys_05901",
                        _ => "sys_05902"
                    }),
                _ => null
            };
        }
        _surface.QueueRedraw();
    }

    private void ResetCardPose()
    {
        _cardAlpha = 1; _cardShift = 0; _cardScale = 1;
        _incomingLockedX = false; _hasPagePose = false;
    }

    private void RequestPage(NativeCgGalleryPolicy.PageRequest request)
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
            // Exact state5 local second increment: (c+1)/D, not c/D.
            bool terminal = _pageCounter >= duration;
            float u = terminal ? (duration == 0 ? 0 : 1) :
                (float)(_pageCounter + 1) / duration;
            if (terminal)
            {
                _pageNum = _requestedPage; BindPage();
                _pagePhase = PagePhase.Incoming; _pageCounter = 0;
            }
            _cardShift = 32 * _pageDirection * u;
            _cardAlpha = ClampAlpha(256.0 * (1.0 - u)) / 255f;
            if (_pageDirection == 0) _cardScale = (float)(1 + 0.10000000149011612 * u);
            _incomingLockedX = false;
        }
        else
        {
            bool terminal = _pageCounter >= duration;
            float r = terminal ? 0 : (float)(duration - _pageCounter) / duration;
            _cardShift = -32 * _pageDirection * r;
            _cardAlpha = ClampAlpha(256.0 * (1.0 - r)) / 255f;
            if (_pageDirection == 0) _cardScale = (float)(1 - 0.05000000074505806 * r);
            _incomingLockedX = _engine.ReadSysFlag(5) != 0;
            if (terminal)
            { _pagePhase = PagePhase.None; _pageCounter = 0; _pageFinishedThisFrame = true; }
        }
        _surface.QueueRedraw();
    }

    private void IntroUpdate()
    {
        // Root retained40ae90(-1) default data is15 updates at default rate1.
        // A caller can supply the actual duration policy; zero is legal.
        int duration = Math.Max(0, IntroDurationUpdates?.Invoke() ?? 15);
        _introCounter++;
        bool terminal = _introCounter >= duration;
        _introR = terminal ? (_closing ? 1 : 0) :
            _closing ? (float)_introCounter / duration : (float)(duration - _introCounter) / duration;
        _introAlpha = ClampAlpha(256.0 * (1.0 - _introR)) / 255f;
        _introScale = (float)(1 + 0.10000000149011612 * _introR);
        _surface.QueueRedraw();
        if (!terminal) return;
        if (_closing)
        {
            BgmPlayer.Hide(); _closing = false;
            OnCloseAnimationFinished();
        }
        else { _opening = false; _introCounter = 0; BgmPlayer.Show(); }
    }

    public override void _Process(double delta)
    {
        if (!_configured) return;
        // Menus do not visit the gameplay common-update music clock. Own this
        // native60 Hz envelope clock only while this gallery is visible/topmost;
        // never step alongside AdvanceScheduledGame. Focus affects controls,
        // not the already playing music. Returning to Title uses immediate BGM31.
        if (OwnsGallery && _engine.State != Wa2EngineMain.GameState.GAME)
        {
            _musicSeconds = Math.Min(1, _musicSeconds + Math.Max(0, delta));
            int musicUpdates = 0;
            while (_musicSeconds >= 1 / NativeUpdateRate && musicUpdates++ < MaxCatchupUpdates)
            {
                _musicSeconds -= 1 / NativeUpdateRate;
                _engine.SoundMgr.StepMusic();
            }
        }
        else _musicSeconds = 0;
        if (!OwnsInput) { _seconds = 0; ClearPointer(); return; }
        // Native scheduling policy, not an observed original wall-clock rate.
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
        // Source state6 terminal retains the chrome source snapshot. Browser
        // state4 clears/reselects it on its following invocation.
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
            // Global pointer state still advances while the source updater
            // ignores page/viewer activations. Preserve stationary hover on
            // return; consume audio without firing controls during the phase.
            if (OwnsInput)
            {
                _pointerKnown = true; _pointer = mouse.Position;
                _soundPrevious = -1; _soundRevision = _motionRevision;
            }
            else ClearPointer();
            return;
        }
        if (input is InputEventMouseMotion motion && float.IsFinite(motion.Relative.X) &&
            float.IsFinite(motion.Relative.Y) && motion.Relative != Vector2.Zero &&
            (!_pointerKnown || mouse.Position != _pointer)) _motionRevision++;
        else if (input is InputEventMouseButton) _soundRevision = _motionRevision;
        _pointerKnown = true; _pointer = mouse.Position;
        RefreshHover();
        if (input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Right && button.Pressed && CanClose)
        {
            PlayCancelCue(); Close(); GetViewport().SetInputAsHandled(); return;
        }
        if (button.ButtonIndex != MouseButton.Left) return;
        if (!button.Pressed) { _activationId = -1; _surface.QueueRedraw(); return; }
        int selected = _hoverId;
        if (selected < 0) return;
        _activationId = selected; _chromeHoverId = selected;
        GetViewport().SetInputAsHandled();
        if (selected < 12)
        {
            var card = _cards[selected];
            CurCgList = card.EligibleVariants.ToList();
            PlayImageCue();
            Vector2? pointer = TryLocalPointer(out Vector2 local) ? local : null;
            CGViewer.OpenEarned(CurCgList, selected, pointer);
            _soundPrevious = -1; _soundRevision = _motionRevision;
        }
        else if (selected is >= 20 and < 34)
            RequestPage(NativeCgGalleryPolicy.SelectPage(_pageNum, selected - 20, _pages));
        else if (selected == 41)
            RequestPage(NativeCgGalleryPolicy.PreviousPage(_pageNum, _pages));
        else if (selected == 42)
            RequestPage(NativeCgGalleryPolicy.NextPage(_pageNum, _pages));
        else if (selected == 40) { PlayCancelCue(); Close(); }
    }

    private void RefreshHover()
    {
        if (!BrowserInput)
        { _soundPrevious = -1; _soundRevision = _motionRevision; return; }
        if (BrowserInput && _activationFromPage)
        { _activationId = -1; _activationFromPage = false; }
        int selected = BrowserInput && _pointerKnown && TryLocalPointer(out Vector2 p) ? Hit(p) : -1;
        bool moved = _motionRevision != _soundRevision;
        _soundRevision = _motionRevision;
        if (moved && selected >= 0 && selected != _soundPrevious)
        {
            _hoverSound ??= LoadCue(9211); _engine.SoundMgr.PlaySysSe(_hoverSound);
        }
        _soundPrevious = selected;
        if (BrowserInput) _chromeHoverId = selected;
        if (_hoverId != selected) { _hoverId = selected; _surface.QueueRedraw(); }
    }

    private int Hit(Vector2 p)
    {
        for (int i = 0; i < 12; i++)
            if (_cards[i]?.CanOpen == true &&
                new Rect2(104 + 272 * (i % 4), 116 + 160 * (i / 4), 256, 144).HasPoint(p)) return i;
        for (int page = _pages.First; page <= _pages.Last; page++)
            if (TabRect(page).HasPoint(p)) return 20 + page;
        if (new Rect2(1164, 688, 56, 24).HasPoint(p)) return 40;
        if (new Rect2(440, 600, 48, 64).HasPoint(p)) return 41;
        if (new Rect2(792, 600, 48, 64).HasPoint(p)) return 42;
        return -1;
    }

    private Rect2 TabRect(int page) =>
        new(428 + (_pages.Last == 8 ? 300 : 0) + 60 * page, 72, 60, 32);

    private bool TryLocalPointer(out Vector2 point)
    {
        var transform = GetGlobalTransformWithCanvas();
        float determinant = transform.Determinant();
        point = Vector2.Zero;
        if (!float.IsFinite(determinant) || determinant == 0) return false;
        point = transform.AffineInverse() * _pointer;
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }

    private void DrawGallery()
    {
        var chromeTint = new Color(1, 1, 1, _introAlpha);
        // Source state2/3 is per-layer, not a whole-root scale/opacity tween.
        _surface.DrawRect(new Rect2(0, 0, 1280, 720),
            new Color(0, 0, 0, ClampAlpha(128.0 * (1.0 - _introR)) / 255f));
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05000"),
            new Rect2(0, -32 * _introR, 1280, 40), new Rect2(0, 0, 1280, 40), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_09000"),
            new Rect2(0, 664 + 32 * _introR, 1280, 56), new Rect2(0, 0, 1280, 56), chromeTint);
        var tint = new Color(1, 1, 1, _cardAlpha * _introAlpha);
        for (int i = 0; i < 12; i++)
        {
            var card = _cards[i];
            if (card == null || !card.Visible) continue;
            int col = i % 4, row = i / 4;
            bool phasePose = _hasPagePose;
            bool locked = !card.CanOpen;
            float x = locked && !phasePose ? 96 :
                locked && _incomingLockedX ? 96 : 104;
            float y = locked && !phasePose ? 112 : 116;
            var cardRect = new Rect2(x + 272 * col + _cardShift, y + 160 * row,
                locked ? 272 : 256, locked ? 160 : 144);
            EnhancedUiArtwork.DrawRect(_surface, _cardTextures[i], Scaled(cardRect), false, tint);
            if (card.CanOpen)
            {
                // Root's bounded449c80 join writes a whole-resource styleID;
                // sys05110/05100 are each272x160, not two atlas cells.
                var border = UiTexture(_hoverId == i ? "sys_05100" : "sys_05110");
                EnhancedUiArtwork.DrawRect(_surface, border,
                    Scaled(new Rect2(96 + 272 * col + _cardShift, 112 + 160 * row, 272, 160)), false, tint);
            }
        }
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05200"),
            IntroScaled(new Rect2(280, 86, 1000, 24)), new Rect2(0, 0, 1000, 24), chromeTint);
        var atlas = UiTexture("sys_05201");
        int selectedPage = _pagePhase == PagePhase.None ? _pageNum : _requestedPage;
        for (int page = _pages.First; page <= _pages.Last; page++)
        {
            int sourceY = page == selectedPage ? 0 : _chromeHoverId == 20 + page ? 32 : 64;
            EnhancedUiArtwork.DrawRegion(_surface, atlas, IntroScaled(TabRect(page)),
                new Rect2(60 * (page - _pages.First), sourceY, 60, 32), chromeTint);
        }
        var arrows = UiTexture("sys_05020");
        EnhancedUiArtwork.DrawRegion(_surface, arrows, IntroScaled(new Rect2(440, 600, 48, 64)),
            new Rect2(_activationId == 41 ? 96 : _chromeHoverId == 41 ? 48 : 0, 0, 48, 64), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, arrows, IntroScaled(new Rect2(792, 600, 48, 64)),
            new Rect2(_activationId == 42 ? 96 : _chromeHoverId == 42 ? 48 : 0, 64, 48, 64), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_05021"),
            IntroScaled(new Rect2(496, 608, 288, 40)), new Rect2(0, 0, 288, 40), chromeTint);
        string chapter = _pageNum < 3 ? "sys_05010" : _pageNum < 9 ? "sys_05011" : "sys_05012";
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture(chapter), IntroScaled(new Rect2(40, 0, 304, 168)),
            new Rect2(0, 16, 304, 168), chromeTint);
        EnhancedUiArtwork.DrawRegion(_surface, UiTexture("sys_09100"),
            new Rect2(1164, 688 + 32 * _introR, 56, 24),
            new Rect2(0, _activationId == 40 ? 48 : _chromeHoverId == 40 ? 24 : 0, 56, 24), chromeTint);
    }

    private Rect2 Scaled(Rect2 rect)
    {
        Vector2 pivot = new(640, 360);
        float scale = _cardScale * _introScale;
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

    internal static Texture2D RawTexture(string path)
    {
        // Gallery/UI pixels do not inherit a story EffectMode colour LUT.
        // Consumer/options equivalence still needs the bounded original join.
        byte[] bytes = Wa2Resource.LoadFileBuffer(path);
        using var image = new Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok)
            throw new InvalidDataException("Gallery texture unavailable: " + path);
        var texture = ImageTexture.CreateFromImage(image);
        texture.ResourceName = path;
        // Gallery panning uses the same trusted story CG bytes, without the
        // story EffectMode LUT. Register before the logical-size UI adapter.
        string member = path.ToLowerInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(member, "\\Av[0-9]{6}\\.tga\\z"))
            EnhancedArtwork.Register(image, texture, member);
        return EnhancedArtwork.PrepareUi(texture, path);
    }

    internal void PlayImageCue()
    { _imageSound ??= LoadCue(9212); _engine.SoundMgr.PlaySysSe(_imageSound); }
    internal void PlayCancelCue()
    { _cancelSound ??= LoadCue(9213); _engine.SoundMgr.PlaySysSe(_cancelSound); }
    private static AudioStream LoadCue(int id) =>
        ResourceLoader.Load<AudioStream>($"res://assets/se/SE_{id:D4}.wa2wav");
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
            _window.MouseExited -= ClearPointer;
            _window.FocusExited -= ClearPointer;
            _window.SizeChanged -= ClearPointer;
        }
        _pagePhase = PagePhase.None;
    }

    // Research fallback retained; it is not a new Special gallery mode.
    public void UpdatePage()
    {
        if (_configured) { BindPage(); ResetCardPose(); return; }
        for (int i = 0; i < 12; i++)
        {
            var button = CGSlots.GetChild<Wa2Button>(i);
            int[] row = Wa2Def.CgSlot[_pageNum * 12 + i];
            button.GetChild<TextureRect>(0).Texture = null;
            button.Disabled = row.Length == 0 || !row.Any(id => _engine.GetCgFlag(id) == 1);
            string resource = row.Length == 0 || !button.Disabled ? "sys_05903" :
                _pageNum < 3 ? "sys_05900" : _pageNum < 10 ? "sys_05901" : "sys_05902";
            button.TextureNormal = ResourceLoader.Load<Texture2D>("res://assets/grp/" + resource + ".wa2tex");
            if (!button.Disabled) button.GetChild<TextureRect>(0).Texture = Wa2Resource.GetTvImage(row[0]);
        }
    }
}
