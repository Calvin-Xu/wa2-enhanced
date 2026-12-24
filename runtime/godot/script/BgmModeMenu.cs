// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Extends inherited Wa2Engine BgmModeMenu; see runtime/godot/UPSTREAM.json.
// SOURCE CANDIDATE ONLY. Actual Wine/native picture and audio checks are separate.
using System;
using System.Collections.Generic;
using System.IO;
using Godot;

public partial class BgmModeMenu : BasePage
{
    // Keep the existing scene's exported names/types unchanged.
    [Export] public HBoxContainer BgmBtnContainer;
    [Export] public TextureRect BgmName;
    [Export] public TextureRect BgmAuthor;
    [Export] public Wa2Button PreBtn;
    [Export] public Wa2Button NextBtn;
    private int _pageNum;

    // Current maintained Base content guard supplies bundled IC. A future host
    // must separately qualify the original installation predicate, not SYS0.
    public Func<bool> BundledIcAvailable;
    public Func<int> IntroDurationUpdates;
    public Func<int> PageDurationUpdates;
    private bool NativeBase => NativePlayerMode.Enabled &&
        OS.GetEnvironment("WA2_TRIAL_COMPONENT") == "base" &&
        _engine.Lang == Wa2EngineMain.Language.JP;
    private bool _configured, _bundledIc;
    private enum PagePhase { None, Outgoing, Incoming }
    private PagePhase _pagePhase;
    private int _pageCounter, _pageDirection, _requestedPage;
    private bool _pageFinishedThisFrame, _activationFromPage;
    private bool _opening, _closing;
    private int _introCounter;
    private float _introR, _introAlpha = 1, _introScale = 1;
    private float _rowShift, _rowAlpha = 1, _rowScale = 1;
    private NativeBgmModePolicy.Selection _selected = NativeBgmModePolicy.Selection.None;
    private readonly NativeBgmModePolicy.RowState[] _rows = new NativeBgmModePolicy.RowState[32];
    // Browser writes selected row art separately from a page rebind. Incoming
    // rows begin ordinary; the following browser visit restores selection art.
    private int _selectedBackground = -1, _previewOrdinal = -1;
    private int _hoverId = -1, _chromeHoverId = -1, _activationId = -1;
    private Control _surface;
    private Window _window;
    private Vector2 _pointer;
    private bool _pointerKnown;
    private double _seconds, _musicSeconds;
    private readonly Dictionary<string, Texture2D> _textures = new();
    private AudioStream _pageSound, _cancelSound;
    private const double NativeUpdateRate = 60;
    private const int MaximumCatchupUpdates = 60;

    public bool OwnsMusic => IsVisibleInTree() && !AnimationPlayer.IsPlaying() &&
        _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this;
    // Engine Back must consult this BEFORE emitting Escape's cancel cue.
    public bool CanClose => !_configured || (!_opening && !_closing && _pagePhase == PagePhase.None);
    private bool OwnsInput => OwnsMusic && GodotObject.IsInstanceValid(_window) && _window.HasFocus();
    private bool BrowserInput => OwnsInput && CanClose;

    public override void _Ready()
    {
        base._Ready();
        PreBtn.ButtonDown += () => { if (!_configured) ChangePage(-1); };
        NextBtn.ButtonDown += () => { if (!_configured) ChangePage(1); };
        for (int i = 0; i < 32; i++)
        {
            int slot = i;
            var button = BgmBtnContainer.GetChild<VBoxContainer>(i / 13).GetChild<Wa2Button>(i % 13);
            button.ButtonDown += () =>
            {
                if (_configured) return;
                int start = _pageNum == 0 ? 0 : 31;
                _engine.SoundMgr.PlayBgm(Wa2Def.BgmSlot[start + slot]);
                int ordinal = Array.IndexOf(Wa2Def.BgmSlot, Wa2Def.BgmSlot[start + slot]);
                BgmName.Show(); BgmAuthor.Show();
                (BgmName.Texture as AtlasTexture).Region = new Rect2(0, 24 * ordinal, 344, 24);
                (BgmAuthor.Texture as AtlasTexture).Region = new Rect2(0, 24 * ordinal, 512, 24);
            };
        }
    }

    public override void Open()
    {
        if (NativeBase) ConfigureNative();
        if (!_configured)
        {
            if (_engine.ReadSysFlag(104) == 1 && _engine.ReadSysFlag(163) == 1)
                _engine.SetBgmFlag(34);
            base.Open(); _engine.SoundMgr.StopBgm(); UpdatePage();
            BgmName.Hide(); BgmAuthor.Hide(); return;
        }
        _bundledIc = BundledIcAvailable?.Invoke() ?? true;
        if (NativeBgmModePolicy.SetupRequestsSys134(_engine.ReadSysFlag))
            _engine.SetBgmFlag(34);
        //406d00 clears the current ID before forwarding the fade request.
        _engine.SoundMgr.StopScriptBgm(120);
        _selected = NativeBgmModePolicy.Selection.None;
        _previewOrdinal = _selectedBackground = -1;
        _pageNum = Math.Clamp(_pageNum, 0, 1);
        _pagePhase = PagePhase.None; _pageCounter = 0;
        _seconds = _musicSeconds = 0;
        ClearPointer(); BindPage(); ResetRowPose();
        AnimationPlayer.Stop(); Scale = Vector2.One; Modulate = Colors.White;
        _opening = true; _closing = false; _introCounter = 0;
        _introR = 1; _introAlpha = 0; _introScale = 1.1f;
        BgmPlayer.Hide(); Show(); _surface.QueueRedraw();
    }

    public override void Close()
    {
        // The engine owns Escape9213; pointer paths call PlayCancelCue once.
        if (!CanClose) return;
        if (!_configured) { base.Close(); return; }
        _engine.SoundMgr.StopScriptBgm(120);
        _closing = true; _opening = false; _introCounter = 0;
        _previewOrdinal = -1; _seconds = 0;
        ClearPointer(); BgmPlayer.Hide(); _surface.QueueRedraw();
    }

    public override void FaseClose()
    {
        _opening = _closing = false; _pagePhase = PagePhase.None;
        _seconds = _musicSeconds = 0; ClearPointer();
        base.FaseClose();
    }

    public override void OnCloseAnimationFinished()
    {
        _opening = _closing = false; _pagePhase = PagePhase.None;
        _seconds = _musicSeconds = 0; ClearPointer(); BgmPlayer.Hide();
        base.OnCloseAnimationFinished();
        _engine.SoundMgr.PlayBgm(31);
    }

    private void ConfigureNative()
    {
        if (_configured) return;
        BgmBtnContainer.Hide(); BgmName.Hide(); BgmAuthor.Hide();
        PreBtn.Hide(); NextBtn.Hide(); ExitBtn.Hide();
        foreach (string name in new[] { "ColorRect", "Logo", "PageTop", "PageBottom", "TextureRect", "TextureRect2" })
            GetNodeOrNull<CanvasItem>(name)?.Hide();
        _surface = new Control {
            Name = "OriginalMusicSurface", Position = Vector2.Zero,
            Size = new Vector2(1280, 720), MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Linear
        };
        AddChild(_surface); MoveChild(_surface, BgmPlayer.GetIndex());
        _surface.Draw += DrawMusic;
        // Retain the existing native FFT meter as an explicitly unqualified
        // proxy. Its original406d70 producer semantics are NOT reconstructed by
        // this menu. Correct only this instance's source position; draw footer
        // text ourselves so actual35 can use catalogue21 without shared edits.
        BgmPlayer.SetAnchorsPreset(LayoutPreset.TopLeft);
        BgmPlayer.Position = new Vector2(24, 688);
        BgmPlayer.BgmName.Modulate = new Color(1, 1, 1, 0);
        _window = GetWindow();
        _window.MouseExited += ClearPointer;
        _window.FocusExited += ClearPointer;
        _window.SizeChanged += ClearPointer;
        _configured = true;
    }

    private void BindPage()
    {
        for (int i = 0; i < 32; i++)
            _rows[i] = NativeBgmModePolicy.ReadRow(
                Wa2Def.BgmSlot, _pageNum, i, _bundledIc, _engine.ReadSysFlag);
        _selectedBackground = -1;
        _surface.QueueRedraw();
    }

    private void ResetRowPose() { _rowAlpha = _rowScale = 1; _rowShift = 0; }

    private void RequestPage(NativeBgmModePolicy.PageRequest request)
    {
        if (!BrowserInput) return;
        _requestedPage = request.Page; _pageDirection = request.Direction;
        _pageCounter = 0; _pagePhase = PagePhase.Outgoing; _seconds = 0;
        _activationFromPage = true; _hoverId = -1;
        _pageSound ??= LoadCue(9015); _engine.SoundMgr.PlaySysSe(_pageSound);
        _surface.QueueRedraw();
    }

    private void PageUpdate()
    {
        int duration = Math.Max(0, PageDurationUpdates?.Invoke() ?? 7);
        _pageCounter++;
        if (_pagePhase == PagePhase.Outgoing)
        {
            bool terminal = _pageCounter >= duration;
            // Music state5 terminal explicitly stores fld1, including D0.
            // This is not Gallery's separately qualified D0 endpoint.
            float u = terminal ? 1 : (float)(_pageCounter + 1) / duration;
            if (terminal)
            {
                _pageNum = _requestedPage; BindPage();
                _pagePhase = PagePhase.Incoming; _pageCounter = 0;
            }
            _rowShift = 32 * _pageDirection * u;
            _rowAlpha = ClampAlpha(256.0 * (1.0 - u)) / 255f;
            if (_pageDirection == 0) _rowScale = (float)(1 + 0.10000000149011612 * u);
        }
        else
        {
            bool terminal = _pageCounter >= duration;
            float r = terminal ? 0 : (float)(duration - _pageCounter) / duration;
            _rowShift = -32 * _pageDirection * r;
            _rowAlpha = ClampAlpha(256.0 * (1.0 - r)) / 255f;
            if (_pageDirection == 0) _rowScale = (float)(1 - 0.05000000074505806 * r);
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
        _introR = terminal ? (_closing ? 1 : 0) :
            _closing ? (float)_introCounter / duration : (float)(duration - _introCounter) / duration;
        _introAlpha = ClampAlpha(256.0 * (1.0 - _introR)) / 255f;
        _introScale = (float)(1 + 0.10000000149011612 * _introR);
        if (terminal)
        {
            if (_closing) { _closing = false; OnCloseAnimationFinished(); }
            else { _opening = false; _introCounter = 0; }
        }
        _surface.QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!_configured) return;
        // Exactly one topmost native menu owns these audio visits. Gallery's
        // local clock cannot also own the top of the same queue; GAME has its
        // existing scheduler. Focus gates input only, not an admitted fade.
        if (OwnsMusic && _engine.State != Wa2EngineMain.GameState.GAME)
        {
            _musicSeconds = Math.Min(1, _musicSeconds + Math.Max(0, delta));
            int musicUpdates = 0;
            while (_musicSeconds >= 1 / NativeUpdateRate && musicUpdates++ < MaximumCatchupUpdates)
            {
                _musicSeconds -= 1 / NativeUpdateRate;
                _engine.SoundMgr.StepMusic();
            }
        }
        else _musicSeconds = 0;
        bool showMeter = OwnsMusic && !_opening && !_closing && _engine.SoundMgr.BgmId != -1;
        BgmPlayer.Visible = showMeter;
        if (!OwnsInput) { _seconds = 0; ClearPointer(); _surface.QueueRedraw(); return; }
        // Deliberate native60Hz/catchup policy; original physical cadence open.
        if (_opening || _closing || _pagePhase != PagePhase.None)
        {
            _seconds = Math.Min(1, _seconds + Math.Max(0, delta));
            int updates = 0;
            while (_seconds >= 1 / NativeUpdateRate && updates++ < MaximumCatchupUpdates &&
                (_opening || _closing || _pagePhase != PagePhase.None))
            {
                _seconds -= 1 / NativeUpdateRate;
                if (_opening || _closing) IntroUpdate(); else PageUpdate();
            }
        }
        else _seconds = 0;
        if (_pageFinishedThisFrame) _pageFinishedThisFrame = false;
        else RefreshBrowser();
        // Footer reflects backend current-ID/meter activity without requiring
        // mouse movement. Pointer text still uses the separate selected tuple.
        _surface.QueueRedraw();
    }

    public override void _Input(InputEvent input)
    {
        if (!_configured || input is not InputEventMouse mouse ||
            input is not InputEventMouseMotion && input is not InputEventMouseButton ||
            !GodotObject.IsInstanceValid(_window) || mouse.WindowId != _window.GetWindowId() ||
            !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        if (!BrowserInput)
        {
            if (OwnsInput) { _pointerKnown = true; _pointer = mouse.Position; }
            else ClearPointer();
            return;
        }
        _pointerKnown = true; _pointer = mouse.Position;
        RefreshBrowser();
        if (input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        { PlayCancelCue(); Close(); GetViewport().SetInputAsHandled(); return; }
        if (button.ButtonIndex != MouseButton.Left) return;
        if (!button.Pressed) { _activationId = -1; _surface.QueueRedraw(); return; }
        int selected = _hoverId;
        if (selected < 0) return;
        _activationId = _chromeHoverId = selected;
        GetViewport().SetInputAsHandled();
        if (selected < 32)
        {
            var request = NativeBgmModePolicy.DecideActivation(Wa2Def.BgmSlot,
                _pageNum, selected, _bundledIc, _engine.ReadSysFlag, _selected);
            _selected = request.NextSelection;
            if (request.Kind == NativeBgmModePolicy.CommandKind.Start)
                _engine.SoundMgr.PlayScriptBgm(request.PlaybackId, request.RawDuration, true, 255);
            else if (request.Kind == NativeBgmModePolicy.CommandKind.Stop)
                _engine.SoundMgr.StopScriptBgm(request.RawDuration);
            // Source updates selected metadata after this visit's prior artwork;
            // the next browser visit refreshes it, without restarting on hover.
        }
        else if (selected == 51) RequestPage(NativeBgmModePolicy.PreviousPage(_pageNum));
        else if (selected == 52) RequestPage(NativeBgmModePolicy.NextPage(_pageNum));
        else if (selected == 50) { PlayCancelCue(); Close(); }
        _surface.QueueRedraw();
    }

    private void RefreshBrowser()
    {
        if (!BrowserInput) return;
        if (_activationFromPage) { _activationId = -1; _activationFromPage = false; }
        _hoverId = _pointerKnown && TryLocalPointer(out Vector2 local) ? Hit(local) : -1;
        _chromeHoverId = _hoverId;
        _selectedBackground = _selected.Exists && _selected.Page == _pageNum ? _selected.Row : -1;
        _previewOrdinal = NativeBgmModePolicy.PreviewOrdinal(Wa2Def.BgmSlot,
            _pageNum, _hoverId < 32 ? _hoverId : -1, _bundledIc, _engine.ReadSysFlag, _selected);
    }

    private int Hit(Vector2 point)
    {
        for (int i = 0; i < 32; i++)
            if (_rows[i].CanActivate && RowRect(i).HasPoint(point)) return i;
        if (new Rect2(1164, 688, 56, 24).HasPoint(point)) return 50;
        if (new Rect2(440, 600, 48, 64).HasPoint(point)) return 51;
        if (new Rect2(792, 600, 48, 64).HasPoint(point)) return 52;
        return -1;
    }

    private static Rect2 RowRect(int row) => new(40 + 400 * (row / 13), 88 + 32 * (row % 13), 400, 32);
    private bool TryLocalPointer(out Vector2 point)
    {
        var transform = GetGlobalTransformWithCanvas();
        float determinant = transform.Determinant(); point = Vector2.Zero;
        if (!float.IsFinite(determinant) || determinant == 0) return false;
        point = transform.AffineInverse() * _pointer;
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }

    private void DrawMusic()
    {
        var chrome = new Color(1, 1, 1, _introAlpha);
        _surface.DrawRect(new Rect2(0, 0, 1280, 720),
            new Color(0, 0, 0, ClampAlpha(128.0 * (1.0 - _introR)) / 255f));
        DrawRegion("sys_04000", new Rect2(0, -32 * _introR, 1280, 40),
            new Rect2(0, 0, 1280, 40), chrome);
        DrawRegion("sys_09000", new Rect2(0, 664 + 32 * _introR, 1280, 56),
            new Rect2(0, 0, 1280, 56), chrome);
        DrawRegion("sys_04010", IntroScaled(new Rect2(40, 0, 304, 168)),
            new Rect2(0, 0, 304, 168), chrome);
        var tint = new Color(1, 1, 1, _introAlpha * _rowAlpha);
        for (int i = 0; i < 32; i++)
        {
            var row = _rows[i];
            if (!row.Visible) continue;
            Rect2 rect = RowRect(i); rect.Position += new Vector2(_rowShift, 0);
            int sourceY = !row.CanActivate ? 0 : _selectedBackground == i ? 64 : 32;
            DrawRegion("sys_04100", RowScaled(rect), new Rect2(0, sourceY, 400, 32), tint);
        }
        // A separate transparent hover layer can coexist with another selected
        // row. The source owns no direct Gallery hover or row-activation cue.
        if (BrowserInput && _hoverId is >= 0 and < 32)
            DrawRegion("sys_04100", RowRect(_hoverId), new Rect2(0, 96, 400, 32), Colors.White);
        for (int i = 0; i < 32; i++)
        {
            var row = _rows[i];
            if (!row.CanActivate) continue;
            Rect2 label = new(80 + 400 * (i / 13) + _rowShift, 92 + 32 * (i % 13), 344, 24);
            DrawRegion("sys_04101", RowScaled(label),
                new Rect2(0, 24 * row.CatalogOrdinal, 344, 24), tint);
        }
        if (!_closing)
            DrawRegion("sys_04030", IntroScaled(new Rect2(120, 528, 1040, 56)),
                new Rect2(0, 0, 1040, 56), chrome);
        if (!_opening && !_closing && _previewOrdinal >= 0)
        {
            DrawRegion("sys_04101", new Rect2(160, 552, 344, 24),
                new Rect2(0, 24 * _previewOrdinal, 344, 24), Colors.White);
            DrawRegion("sys_04031", new Rect2(536, 552, 512, 24),
                new Rect2(0, 24 * _previewOrdinal, 512, 24), Colors.White);
        }
        DrawRegion("sys_05020", IntroScaled(new Rect2(440, 600, 48, 64)),
            new Rect2(_activationId == 51 ? 96 : _chromeHoverId == 51 ? 48 : 0, 0, 48, 64), chrome);
        DrawRegion("sys_05020", IntroScaled(new Rect2(792, 600, 48, 64)),
            new Rect2(_activationId == 52 ? 96 : _chromeHoverId == 52 ? 48 : 0, 64, 48, 64), chrome);
        DrawRegion("sys_04021", IntroScaled(new Rect2(496, 608, 288, 40)),
            new Rect2(0, 0, 288, 40), chrome);
        DrawRegion("sys_09100", new Rect2(1164, 688 + 32 * _introR, 56, 24),
            new Rect2(0, _activationId == 50 ? 48 : _chromeHoverId == 50 ? 24 : 0, 56, 24), chrome);
        if (!_opening && !_closing)
        {
            int footer = NativeBgmModePolicy.FooterOrdinal(Wa2Def.BgmSlot, _engine.SoundMgr.BgmId);
            if (footer >= 0)
                DrawRegion("sys_00300", new Rect2(24, 696, 264, 16),
                    new Rect2(0, 16 * footer, 264, 16), Colors.White);
        }
    }

    private void DrawRegion(string texture, Rect2 destination, Rect2 source, Color tint) =>
        EnhancedUiArtwork.DrawRegion(_surface, Texture(texture), destination, source, tint);
    private Texture2D Texture(string name)
    {
        if (_textures.TryGetValue(name, out var texture)) return texture;
        byte[] bytes = Wa2Resource.LoadFileBuffer(name + ".tga");
        using var image = new Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok)
            throw new InvalidDataException("Music menu texture unavailable: " + name);
        texture = EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), name + ".tga");
        _textures.Add(name, texture); return texture;
    }
    private Rect2 IntroScaled(Rect2 rect)
    {
        Vector2 pivot = new(640, 360);
        return new Rect2(pivot + (rect.Position - pivot) * _introScale, rect.Size * _introScale);
    }
    private Rect2 RowScaled(Rect2 rect)
    {
        Vector2 pivot = new(640, 360);
        float scale = _introScale * _rowScale;
        return new Rect2(pivot + (rect.Position - pivot) * scale, rect.Size * scale);
    }
    private static int ClampAlpha(double value) => Math.Clamp((int)value, 0, 255);
    private static AudioStream LoadCue(int id) =>
        ResourceLoader.Load<AudioStream>($"res://assets/se/SE_{id:D4}.wa2wav");
    private void PlayCancelCue()
    { _cancelSound ??= LoadCue(9213); _engine.SoundMgr.PlaySysSe(_cancelSound); }
    private void ClearPointer()
    {
        _pointerKnown = false; _hoverId = -1;
        if (_pagePhase == PagePhase.None && !_closing)
        { _chromeHoverId = _activationId = -1; _activationFromPage = false; }
        if (_configured && !_opening && !_closing && _pagePhase == PagePhase.None)
            _previewOrdinal = NativeBgmModePolicy.PreviewOrdinal(Wa2Def.BgmSlot,
                _pageNum, -1, _bundledIc, _engine.ReadSysFlag, _selected);
        _surface?.QueueRedraw();
    }
    public override void _ExitTree()
    {
        if (GodotObject.IsInstanceValid(_window))
        {
            _window.MouseExited -= ClearPointer;
            _window.FocusExited -= ClearPointer;
            _window.SizeChanged -= ClearPointer;
        }
        _seconds = _musicSeconds = 0;
    }

    // Unchanged research/non-Base behavior; not an implementation of Special.
    public void ChangePage(int val)
    {
        if (_configured)
        {
            if (val < 0) RequestPage(NativeBgmModePolicy.PreviousPage(_pageNum));
            else if (val > 0) RequestPage(NativeBgmModePolicy.NextPage(_pageNum));
            return;
        }
        _pageNum += val;
        if (_pageNum < 0) _pageNum = 1; else if (_pageNum > 1) _pageNum = 0;
        UpdatePage();
    }
    public void UpdatePage()
    {
        if (_configured) { BindPage(); ResetRowPose(); return; }
        int count = _pageNum == 0 ? 31 : 32;
        int start = _pageNum == 0 ? 0 : 31;
        var last = BgmBtnContainer.GetChild<VBoxContainer>(2).GetChild<Wa2Button>(5);
        if (_pageNum == 0) last.Hide(); else last.Show();
        for (int i = 0; i < count; i++)
        {
            var button = BgmBtnContainer.GetChild<VBoxContainer>(i / 13).GetChild<Wa2Button>(i % 13);
            button.ButtonPressed = false;
            var label = button.GetChild<TextureRect>(0);
            if (_engine.GetBgmFlag(Wa2Def.BgmSlot[start + i]) == 1)
            {
                button.Disabled = false; label.Show();
                int ordinal = Array.IndexOf(Wa2Def.BgmSlot, Wa2Def.BgmSlot[start + i]);
                (label.Texture as AtlasTexture).Region = new Rect2(0, 24 * ordinal, 344, 24);
            }
            else { label.Hide(); button.Disabled = true; }
        }
    }
}
