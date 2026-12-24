// SPDX-License-Identifier: Apache-2.0
// Modified for WA2 Enhanced. See ../UPSTREAM.json and ../NOTICE.
// Copyright 2026 WA2 Godot port contributors.
// Extends the inherited Wa2Engine CGViewer; see runtime/godot/UPSTREAM.json.
// Original Base CG viewer; native scheduling policy is explicit below.
using System;
using System.Collections.Generic;
using Godot;

public partial class CGViewer : TextureRect
{
    public List<int> CgList = new();
    public int CurIdx;
    public CGModeMenu Gallery;
    private enum ViewerPhase { Closed, Entry, Steady, Variation }
    private ViewerPhase _phase;
    private Texture2D _active, _old;
    private Rect2 _destination;
    private Rect2 _activeSource, _oldSource;
    private float _alpha;
    private int _counter, _slot, _panX, _panY;
    private double _seconds;
    private bool _native, _advance;
    private Vector2 _pointer;
    private bool _pointerKnown;
    private const double NativeUpdateRate = 60.0;
    public bool CanClose => !_native || _phase == ViewerPhase.Steady;

    public void Open(List<int> list)
    {
        // Compatibility with existing research callers only.
        _native = false; CgList = new List<int>(list); CurIdx = 0;
        if (CgList.Count == 0) { Close(); return; }
        Texture = Wa2Resource.GetCgImage(CgList[0]); Show();
    }

    public void OpenEarned(IReadOnlyList<int> earned, int cardSlot, Vector2? ownedPointer = null)
    {
        CgList = new List<int>(earned); CurIdx = 0;
        if (CgList.Count == 0) { Close(); return; }
        _native = true; _slot = cardSlot; _counter = 0;
        _old = null; _active = CGModeMenu.RawTexture($"v{CgList[0]:D6}.tga");
        _panX = _panY = 0; _alpha = 0; _seconds = 0; _advance = false;
        _activeSource = new Rect2(0, 0, 1280, 720);
        _pointerKnown = ownedPointer.HasValue && float.IsFinite(ownedPointer.Value.X) &&
            float.IsFinite(ownedPointer.Value.Y);
        _pointer = ownedPointer ?? Vector2.Zero; _phase = ViewerPhase.Entry;
        Texture = null; MouseFilter = MouseFilterEnum.Stop;
        SetAnchorsAndOffsetsPreset(LayoutPreset.TopLeft);
        Position = Vector2.Zero; Size = new Vector2(1280, 720);
        Scale = Vector2.One; Modulate = Colors.White; ClipContents = true;
        _destination = new Rect2(104 + 272 * (_slot % 4), 116 + 160 * (_slot / 4), 256, 144);
        Show(); QueueRedraw();
    }

    public override void _Input(InputEvent input)
    {
        if (!_native || !Visible || Gallery == null || !Gallery.OwnsViewerInput ||
            input is not InputEventMouse mouse ||
            mouse.WindowId != GetWindow().GetWindowId() ||
            !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        var transform = GetGlobalTransformWithCanvas();
        float determinant = transform.Determinant();
        if (!float.IsFinite(determinant) || determinant == 0) return;
        _pointer = transform.AffineInverse() * mouse.Position;
        _pointerKnown = float.IsFinite(_pointer.X) && float.IsFinite(_pointer.Y);
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is not InputEventMouseButton button || !button.Pressed) return;
        if (!_native)
        {
            if (button.ButtonIndex != MouseButton.Left) return;
            if (++CurIdx >= CgList.Count) Close();
            else Texture = Wa2Resource.GetCgImage(CgList[CurIdx]);
            return;
        }
        if (Gallery == null || !Gallery.OwnsViewerInput) return;
        // Escape remains Wa2EngineMain.Back -> Gallery.Close with one9213.
        if (button.ButtonIndex == MouseButton.Right && CanClose)
        { Gallery.PlayCancelCue(); Close(); AcceptEvent(); }
        else if (button.ButtonIndex == MouseButton.Left && _phase == ViewerPhase.Steady)
        { _advance = true; AcceptEvent(); }
    }

    public override void _Process(double delta)
    {
        if (!_native || !Visible || _phase == ViewerPhase.Closed) return;
        if (Gallery == null || !Gallery.OwnsViewerInput)
        { _seconds = 0; _pointerKnown = false; return; }
        // Native 60Hz/focus/catch-up policy is distinct from source callbacks.
        _seconds = Math.Min(1, _seconds + Math.Max(0, delta));
        int updates = 0;
        while (_seconds >= 1 / NativeUpdateRate && updates++ < 60 &&
            _phase != ViewerPhase.Closed)
        { _seconds -= 1 / NativeUpdateRate; UpdateViewer(); }
    }

    private void UpdateViewer()
    {
        if (_phase == ViewerPhase.Entry)
        {
            _counter++;
            // Numerator square and binary32 stores are source-qualified.
            // Denominator256 uses the separately retained power-helper join;
            // this does not claim complete x87/CRT bit-for-bit emulation.
            float remaining = 16 - _counter;
            float q = (float)(remaining * remaining) / 256f;
            _alpha = Math.Clamp((int)(255 * (1 - q)), 0, 255) / 255f;
            _destination = new Rect2(
                (int)((104 + 272 * (_slot % 4)) * q),
                (int)((116 + 160 * (_slot / 4)) * q),
                (int)(256 * q + 1280 * (1 - q)),
                (int)(144 * q + 720 * (1 - q)));
            if (_counter >= 16)
            {
                _alpha = 1; _panX = _panY = 0;
                _destination = new Rect2(0, 0, 1280, 720);
                _phase = ViewerPhase.Steady;
            }
        }
        else if (_phase == ViewerPhase.Variation)
        {
            // The state8 binding arm already increments counter to1. Thus
            // the first state9 callback enters here at n2/alpha32.
            _counter++;
            _alpha = Math.Clamp(_counter << 4, 0, 255) / 255f;
            if (_counter >= 16) { _old = null; _alpha = 1; _phase = ViewerPhase.Steady; }
        }
        else if (_phase == ViewerPhase.Steady)
        {
            if (_counter == 0)
            {
                if (++CurIdx >= CgList.Count) { Close(); return; }
                Gallery.PlayImageCue();
                _old = _active; // Remains opaque under the new layer.
                _oldSource = _activeSource;
                // Retained42d626/42d62c explicitly reset both shared offsets
                // on the state8 next-variation binding path.
                _panX = _panY = 0;
                _active = CGModeMenu.RawTexture($"v{CgList[CurIdx]:D6}.tga");
                _activeSource = new Rect2(0, 0, 1280, 720);
                _alpha = 0; _counter = 1; _phase = ViewerPhase.Variation;
                Pan(); QueueRedraw(); return;
            }
            Pan(); _counter++;
            // Original click occurs after the common pan/counter tail. Set0
            // last so the following state8 invocation selects the next item.
            if (_advance) { _advance = false; _counter = 0; }
        }
        QueueRedraw();
    }

    private void Pan()
    {
        if (!_pointerKnown || _active == null) return;
        // Source4496a0 returns two bounds, independently unqualified as an API
        // body. Intrinsic texture dimensions are the concrete native mapping.
        // max0 prevents a negative offset for smaller native textures; this
        // guard is not arbitrary malformed-resource original parity.
        int maxX = Math.Max(0, _active.GetWidth() - 1280);
        int maxY = Math.Max(0, _active.GetHeight() - 720);
        if (_pointer.X < 100) _panX = Math.Max(0, _panX - 4);
        if (_pointer.X > 1180) _panX = Math.Min(maxX, _panX + 4);
        if (_pointer.X < 200) _panX = Math.Max(0, _panX - 4);
        if (_pointer.X > 1080) _panX = Math.Min(maxX, _panX + 4);
        if (_pointer.Y < 100) _panY = Math.Max(0, _panY - 4);
        if (_pointer.Y > 620) _panY = Math.Min(maxY, _panY + 4);
        if (_pointer.Y < 200) _panY = Math.Max(0, _panY - 4);
        if (_pointer.Y > 520) _panY = Math.Min(maxY, _panY + 4);
        _activeSource = new Rect2(_panX, _panY, 1280, 720);
    }

    public override void _Draw()
    {
        if (!_native || _phase == ViewerPhase.Closed || _active == null) return;
        // Opaque old layer followed by fading new layer; not a crossfade.
        // Original initial449870/449970 visibility/order still needs its own
        // complete source join / Wine timing evidence before first-frame parity.
        if (_old != null) EnhancedUiArtwork.DrawRegion(this, _old, new Rect2(0, 0, 1280, 720), _oldSource);
        EnhancedUiArtwork.DrawRegion(this, _active, _destination, _activeSource, new Color(1, 1, 1, _alpha));
    }

    public void Close()
    {
        _phase = ViewerPhase.Closed; _active = _old = null;
        _seconds = 0; _advance = false; _pointerKnown = false;
        Texture = null; Hide(); QueueRedraw();
    }
}
