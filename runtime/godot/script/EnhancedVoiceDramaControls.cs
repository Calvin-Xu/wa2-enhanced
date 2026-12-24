// SPDX-License-Identifier: MIT
// Optional transport UI for the existing Special Voice owner. No audio player,
// playback clock, shared BGM state, save flag or unlock state lives here.
using Godot;
using System;

public partial class EnhancedVoiceDramaControls : Control
{
    private static readonly Rect2 Panel = new(120, 596, 1040, 76);
    private static readonly Rect2 Track = new(140, 650, 1000, 12);
    private static readonly Rect2[] Buttons = {
        new(140, 602, 40, 40), new(196, 602, 40, 40),
        new(252, 602, 40, 40)
    };
    private Texture2D _toolbar;
    private ImageTexture _toolbarSource;
    private StyleBoxFlat _panelStyle, _trackStyle, _fillStyle;
    private readonly Vector2[] _reflectionRing = new Vector2[49], _reflectionQuad = new Vector2[4];
    private readonly Color[] _reflectionInk = new Color[49], _reflectionEdge = new Color[49], _reflectionQuadColors = new Color[4];
    private static readonly Color Cyan = new(162 / 255f, 230 / 255f, 236 / 255f);
    private static readonly Color Outline = new(12 / 255f, 81 / 255f, 91 / 255f);
    private NativeVoiceDramaResourceOwner _owner;
    private Func<bool> _shown, _ownsInput;
    private NativeVoiceDramaResourceOwner.TransportSnapshot _latest, _dragOrigin, _pressOrigin;
    private bool _hasSnapshot, _dragging;
    private double _dragSeconds;
    private int _hover = -1, _pressed = -1;
    private bool _initialized;

    public void Initialize(NativeVoiceDramaResourceOwner owner, Func<bool> shown, Func<bool> ownsInput)
    {
        if (_initialized) throw new InvalidOperationException("Voice controls already initialized");
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _shown = shown ?? throw new ArgumentNullException(nameof(shown));
        _ownsInput = ownsInput ?? throw new ArgumentNullException(nameof(ownsInput));
        Name = "EnhancedVoiceDramaControls"; Size = new Vector2(1280, 720);
        MouseFilter = MouseFilterEnum.Ignore; ZIndex = 10; Hide();
        _panelStyle = Rounded(new Color(0, 0.075f, 0.1f, 0.72f), 10);
        _trackStyle = Rounded(Outline, 6);
        _fillStyle = Rounded(Cyan, 6);
        if (EnhancedRuntime.Available) EnhancedUiTheme.Attach(this);
        EnhancedRuntime.Changed += FeatureChanged; _initialized = true;
    }
    private static StyleBoxFlat Rounded(Color color, int radius) => new() {
        BgColor = color,
        CornerRadiusTopLeft = radius, CornerRadiusTopRight = radius,
        CornerRadiusBottomLeft = radius, CornerRadiusBottomRight = radius,
        CornerDetail = 12, AntiAliasing = true
    };
    private void ReleaseDecoration()
    {
        _panelStyle?.Dispose(); _panelStyle = null;
        _trackStyle?.Dispose(); _trackStyle = null;
        _fillStyle?.Dispose(); _fillStyle = null;
    }
    public void CancelInteraction()
    { _dragging = false; _hover = _pressed = -1; QueueRedraw(); }
    private void FeatureChanged()
    {
        CancelInteraction();
        if (!EnhancedRuntime.Enabled) { _owner.ReleaseEnhancedPause(); Hide(); }
        QueueRedraw();
    }
    private static bool SameSelection(NativeVoiceDramaResourceOwner.TransportSnapshot a,
        NativeVoiceDramaResourceOwner.TransportSnapshot b) =>
        a.Invocation == b.Invocation && a.Group == b.Group && a.HasSelection == b.HasSelection &&
        (!a.HasSelection || (a.Audio.Generation == b.Audio.Generation && a.Audio.Chapter == b.Audio.Chapter));
    private bool Capture()
    {
        _hasSnapshot = EnhancedRuntime.Enabled && _shown() && _owner.TryGetTransport(out _latest);
        if (!_hasSnapshot || !_ownsInput()) CancelInteraction();
        else
        {
            if (_dragging && !SameSelection(_dragOrigin, _latest)) CancelInteraction();
            if (_pressed >= 0 && !SameSelection(_pressOrigin, _latest)) CancelInteraction();
        }
        return _hasSnapshot;
    }
    public override void _Process(double delta)
    {
        if (!_initialized) return;
        bool shown = EnhancedRuntime.Enabled && _shown();
        Visible = shown;
        if (!shown) { if (_dragging || _pressed >= 0) CancelInteraction(); return; }
        EnsureArtwork();
        Capture(); QueueRedraw();
    }
    private void EnsureArtwork()
    {
        if (_toolbar != null) return;
        // Same original atlas and cells as Wa2AdvMain.ConfigureCommandToolbar:
        // back=5, auto/play=6, skip/forward=7; normal/hover/pressed rows0/40/80.
        // Match NativeVoiceDramaPlayer's pathless raw-resource loader. Both the
        // source texture and optional presentation wrapper are exclusively ours.
        const string name = "sys_00010.tga";
        byte[] bytes = Wa2Resource.LoadFileBuffer(name);
        using var image = new Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok)
            throw new System.IO.InvalidDataException("Voice transport artwork is unavailable");
        ImageTexture source = ImageTexture.CreateFromImage(image);
        try
        {
            Texture2D toolbar = EnhancedArtwork.PrepareUi(source, name);
            if (toolbar == null || !GodotObject.IsInstanceValid(toolbar))
                throw new System.IO.InvalidDataException("Voice transport artwork preparation failed");
            _toolbarSource = source; _toolbar = toolbar;
        }
        catch { source.Dispose(); throw; }
    }
    private void ReleaseArtwork()
    {
        Texture2D toolbar = _toolbar;
        ImageTexture source = _toolbarSource;
        _toolbar = null; _toolbarSource = null;
        // Never dispose a shared ResourceLoader object or a player's texture.
        // PrepareUi's registries hold weak references or numeric identities.
        if (toolbar != null && !ReferenceEquals(toolbar, source) && GodotObject.IsInstanceValid(toolbar))
            toolbar.Dispose();
        if (source != null && GodotObject.IsInstanceValid(source)) source.Dispose();
    }
    private bool LocalPoint(InputEventMouse mouse, out Vector2 point)
    {
        point = Vector2.Zero; var window = GetWindow();
        if (!GodotObject.IsInstanceValid(window) || mouse.WindowId != window.GetWindowId() ||
            !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return false;
        var transform = GetGlobalTransformWithCanvas();
        if (!float.IsFinite(transform.Determinant()) || transform.Determinant() == 0) return false;
        point = transform.AffineInverse() * mouse.Position;
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
    private static int ButtonAt(Vector2 point)
    {
        for (int index = 0; index < Buttons.Length; index++)
            if (Buttons[index].HasPoint(point)) return index;
        return -1;
    }
    private bool ButtonEnabled(int index) => index switch
    {
        0 => _latest.HasSelection && _latest.Audio.Chapter > 0,
        1 => true,
        2 => !_latest.HasSelection || _latest.Audio.Chapter + 1 < NativeVoiceDramaPolicy.ChapterCount(_latest.Group),
        _ => false
    };
    private double SeekPosition(Vector2 point) => _dragOrigin.Audio.ChapterDurationSeconds *
        Math.Clamp((point.X - Track.Position.X) / Track.Size.X, 0, 1);
    // Called FIRST by NativeVoiceDramaPlayer._Input. No independent _Input or
    // GUI handler can race its chapter buttons. Seek commits only on release.
    public bool HandleInput(InputEvent input)
    {
        if (!_initialized || !EnhancedRuntime.Enabled || !_shown() || !_ownsInput())
        { CancelInteraction(); return false; }
        if (!Capture()) return false;
        if (input is InputEventKey key && key.Pressed && !key.Echo)
        {
            if (key.Keycode == Key.Space) { _owner.PlayPauseTransport(_latest); return true; }
            if (_latest.HasSelection && key.Keycode is Key.Left or Key.Right)
            {
                _owner.SeekTransport(_latest, _latest.Audio.ChapterPositionSeconds + (key.Keycode == Key.Left ? -10 : 10));
                return true;
            }
            return false;
        }
        if (input is not InputEventMouse mouse || !LocalPoint(mouse, out Vector2 point)) return false;
        bool inside = Panel.HasPoint(point), wasDragging = _dragging;
        _hover = inside ? ButtonAt(point) : -1; QueueRedraw();
        if (input is InputEventMouseMotion)
        {
            if (_dragging) _dragSeconds = SeekPosition(point);
            return inside || _dragging;
        }
        if (input is not InputEventMouseButton button) return inside;
        if (button.ButtonIndex != MouseButton.Left)
        { if (_dragging) CancelInteraction(); return false; } // Preserve native right-click return.
        if (button.Pressed)
        {
            if (!inside) return false;
            if (_latest.HasSelection && new Rect2(132, 644, 1016, 24).HasPoint(point))
            { _dragOrigin = _latest; _dragging = true; _pressed = -1; _dragSeconds = SeekPosition(point); }
            else { _pressed = ButtonEnabled(_hover) ? _hover : -1; _pressOrigin = _latest; }
            return true;
        }
        if (wasDragging)
        {
            double position = SeekPosition(point); var expected = _dragOrigin;
            CancelInteraction(); _owner.SeekTransport(expected, position); return true;
        }
        int pressed = _pressed; var origin = _pressOrigin; _pressed = -1;
        if (pressed >= 0 && pressed == _hover)
        {
            switch (pressed)
            {
                case 0: _owner.SkipTransport(origin, -1); break;
                case 1: _owner.PlayPauseTransport(origin); break;
                case 2: _owner.SkipTransport(origin, 1); break;
            }
        }
        return inside || pressed >= 0;
    }
    private static string TimeText(double seconds)
    {
        long value = (long)Math.Max(0, Math.Floor(seconds));
        return value >= 3600 ? $"{value / 3600}:{value / 60 % 60:00}:{value % 60:00}"
            : $"{value / 60}:{value % 60:00}";
    }
    private void DrawTransportIcon(int index, bool enabled, bool pause)
    {
        Rect2 rect = Buttons[index];
        int row = index == _pressed ? 80 : index == _hover && enabled ? 40 : 0;
        Color tint = new(1, 1, 1, enabled ? 1 : 0.35f);
        if (!(index == 1 && pause))
        {
            int cell = index == 0 ? 5 : index == 1 ? 6 : 7;
            EnhancedUiArtwork.DrawRegion(this, _toolbar, rect, new Rect2(cell * 40, row, 40, 40), tint);
            return;
        }
        // No pause cell exists in the supplied toolbar. This Enhanced symbol
        // matches its foreground footprint and reflected tail; the three
        // other states above are the actual original pixels.
        Color ink = row == 80 ? new Color(1, 0.66f, 0.22f) : row == 40 ? Colors.White : Cyan;
        ink.A = enabled ? 1 : 0.35f;
        Color edge = new(Outline, ink.A);
        // Original cells5/6/7 share a foreground center at(20,15), with
        // normal alpha>=128 bounds[7,2,33,28] and opaque ink[8,3,32,27].
        // Match that footprint; preserve the original larger pressed outline.
        Vector2 center = rect.Position + new Vector2(20, 15);
        float radius = row == 80 ? 13 : 11;
        DrawArc(center, radius, 0, Mathf.Tau, 48, edge, row == 40 ? 6 : 4, true);
        DrawArc(center, radius, 0, Mathf.Tau, 48, ink, 2, true);
        for (int barIndex = 0; barIndex < 2; barIndex++)
        {
            int x = 15 + 7 * barIndex;
            var bar = new Rect2(rect.Position + new Vector2(x, 9), new Vector2(3, 12));
            DrawRect(bar.Grow(1), edge); DrawRect(bar, ink);
        }
        DrawPauseReflection(rect.Position, radius, ink, edge, row == 40 ? 6 : 4);
    }
    private static Vector2 Reflected(Vector2 origin, Vector2 point) =>
        origin + new Vector2(point.X, 57 - point.Y);
    private static Color ReflectionColor(Color color, float localY)
    {
        color.A *= 0.30f * Math.Clamp((40 - localY) / 11, 0, 1);
        return color;
    }
    private void DrawReflectionBar(Vector2 origin, Rect2 bar, Color color)
    {
        _reflectionQuad[0] = Reflected(origin, bar.Position);
        _reflectionQuad[1] = Reflected(origin, bar.Position + new Vector2(bar.Size.X, 0));
        _reflectionQuad[2] = Reflected(origin, bar.End);
        _reflectionQuad[3] = Reflected(origin, bar.Position + new Vector2(0, bar.Size.Y));
        for (int i = 0; i < 4; i++)
            _reflectionQuadColors[i] = ReflectionColor(color, _reflectionQuad[i].Y - origin.Y);
        DrawPolygon(_reflectionQuad, _reflectionQuadColors);
    }
    private void DrawPauseReflection(Vector2 origin, float radius, Color ink, Color edge, float edgeWidth)
    {
        // Baked original reflections occupy the bottom of each40px cell.
        // Mirror at full scale, with no vertical compression. As in the
        // original cell, the reflected circle continues below the cell while
        // its downward fade reaches zero at40. The visible tail ends above
        // the timeline. Reuse fixed arrays; no per-frame buffers.
        for (int i = 0; i < _reflectionRing.Length; i++)
        {
            float angle = Mathf.Tau * i / (_reflectionRing.Length - 1);
            var point = new Vector2(20 + radius * Mathf.Cos(angle), 15 + radius * Mathf.Sin(angle));
            _reflectionRing[i] = Reflected(origin, point);
            float y = _reflectionRing[i].Y - origin.Y;
            _reflectionInk[i] = ReflectionColor(ink, y);
            _reflectionEdge[i] = ReflectionColor(edge, y);
        }
        DrawPolylineColors(_reflectionRing, _reflectionEdge, edgeWidth, true);
        DrawPolylineColors(_reflectionRing, _reflectionInk, 2, true);
        for (int barIndex = 0; barIndex < 2; barIndex++)
        {
            var bar = new Rect2(15 + 7 * barIndex, 9, 3, 12);
            DrawReflectionBar(origin, bar.Grow(1), edge);
            DrawReflectionBar(origin, bar, ink);
        }
    }
    public override void _Draw()
    {
        if (!_initialized || !EnhancedRuntime.Enabled || !_shown() || !_hasSnapshot || _toolbar == null) return;
        // Enhanced decoration, not a duplicated original labeled preview frame.
        // Reuse the rounded geometry; no per-frame style resources. The track
        // is a capsule, while the larger panel has gentler game-like corners.
        DrawStyleBox(_panelStyle, Panel);
        var font = GetThemeFont("font", "Label");
        bool pause = _latest.HasSelection && !_latest.Audio.Stopped && !_latest.Audio.Paused;
        for (int index = 0; index < Buttons.Length; index++)
            DrawTransportIcon(index, ButtonEnabled(index), pause);
        double duration = _latest.HasSelection ? _latest.Audio.ChapterDurationSeconds : 0;
        double position = _dragging ? _dragSeconds : _latest.HasSelection ? _latest.Audio.ChapterPositionSeconds : 0;
        int chapter = _latest.HasSelection ? _latest.Audio.Chapter + 1 : 1;
        string info = $"第 {chapter} 章 / {NativeVoiceDramaPolicy.ChapterCount(_latest.Group)}    {TimeText(position)} / {TimeText(duration)}";
        DrawString(font, new Vector2(530, 629), info, HorizontalAlignment.Right, 610, 17, Cyan);
        DrawStyleBox(_trackStyle, Track);
        float amount = duration > 0 ? (float)Math.Clamp(position / duration, 0, 1) : 0;
        // StyleBoxFlat clamps its corner radii for very short fills. Do not
        // draw a zero-width fill: an empty chapter must have an empty track.
        if (amount > 0)
            DrawStyleBox(_fillStyle, new Rect2(Track.Position, new Vector2(Track.Size.X * amount, Track.Size.Y)));
        if (_latest.HasSelection) DrawCircle(new Vector2(Track.Position.X + Track.Size.X * amount, Track.GetCenter().Y), 7, Colors.White);
    }
    public override void _ExitTree()
    {
        if (!_initialized) { ReleaseArtwork(); ReleaseDecoration(); return; }
        EnhancedRuntime.Changed -= FeatureChanged; CancelInteraction();
        _initialized = false;
        try { _owner.ReleaseEnhancedPause(); }
        finally { ReleaseArtwork(); ReleaseDecoration(); }
    }
}
