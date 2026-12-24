// SPDX-License-Identifier: MIT
// Independently authored from retained Special429770 own player/source consumers.
// PRIVATE SOURCE CANDIDATE: native primary/mode0, finite chapter chain and own UI phases.
// Wine/native motion, audio and strict rendering acceptance remain runtime gates.
using Godot;
using System;
using System.Collections.Generic;

public partial class NativeVoiceDramaPlayer : Control
{
    private TitleMenu _title;
    private Wa2EngineMain _engine;
    private NativeVoiceDramaResourceOwner _owner;
    private Window _window;
    private Vector2 _pointer;
    private bool _pointerKnown, _open;
    private int _group = -1, _hover = -1, _pressed = -1;
    private readonly Dictionary<string, Texture2D> _textures = new();
    public Action ReturnedToVoiceSelector;
    // Separate page/Title-logo underlay, never player/BG/root modulation.
    public Action<int,bool> TransitionUnderlay;
    private enum Phase { Opening, Settled, Closing, CleanupPending }
    private Phase _phase;
    private int _phaseCounter;
    private double _phaseSeconds;
    private NativeVoiceDramaPhasePolicy.Sample _phaseSample;
    private NativeVoiceDramaResourceOwner.PresentationContext _drawContext;
    private NativeVoiceDramaDispatchPolicy.Selection _drawSelection;
    private AudioStream _cancelCue;
    private EnhancedVoiceDramaControls _enhancedControls;
    public bool IsOpen => _open;
    public bool HostReady => _owner != null;
    public bool CanClose => _open && _phase == Phase.Settled;
    private bool OwnsContext => _open && IsVisibleInTree() &&
        _engine.State == Wa2EngineMain.GameState.TITLE &&
        _engine.UiMgr.UiQueue.Count > 0 && _engine.UiMgr.UiQueue.Peek() == this &&
        GodotObject.IsInstanceValid(_window);
    private bool OwnsInput => OwnsContext && _phase == Phase.Settled && _window.HasFocus();

    public void Initialize(TitleMenu title, Wa2EngineMain engine,
        NativeVoiceDramaResourceOwner owner)
    {
        if (_engine != null) throw new InvalidOperationException("Voice player already initialized");
        _title = title ?? throw new ArgumentNullException(nameof(title));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        Name = "NativeVoiceDramaPlayer"; Size = new Vector2(1280,720);
        MouseFilter = MouseFilterEnum.Ignore; _window = GetWindow();
        _window.MouseExited += ClearPointer; _window.FocusExited += ClearPointer; _window.SizeChanged += ClearPointer;
        _cancelCue = ResourceLoader.Load<AudioStream>("res://assets/se/SE_9213.wa2wav");
        Draw += DrawPlayer; Hide();
        _enhancedControls = new EnhancedVoiceDramaControls();
        _enhancedControls.Initialize(_owner, () => OwnsContext && _phase == Phase.Settled, () => OwnsInput);
        AddChild(_enhancedControls);
    }

    public void OpenGroup(int group, Vector2? initialOwnedPointer = null)
    {
        if (_engine == null || _open || !NativePlayerMode.Enabled ||
            OS.GetEnvironment("WA2_TRIAL_COMPONENT") != "special" ||
            _engine.Lang != Wa2EngineMain.Language.JP ||
            _engine.State != Wa2EngineMain.GameState.TITLE || _engine.UiMgr.UiQueue.Count == 0 ||
            _engine.UiMgr.UiQueue.Peek() != _title || !_title.IsVisibleInTree())
            throw new InvalidOperationException("Voice group needs ordinary Special Title ownership");
        _ = NativeVoiceDramaPolicy.ChapterCount(group);
        // Exact resource names and settled geometry; no imagined decoded bank.
        foreach (string name in new[] { "sys_04000.tga","sys_09000.tga","VD_Title.tga",
            "sys_04100.tga","sys_04101.tga","sys_04010.tga","sys_04021.tga",
            "sys_04030.tga","sys_09100.tga",NativeVoiceDramaMeterPolicy.ResourceName,NativeVoiceDramaPolicy.GroupArtwork(group) }) _ = Texture(name);
        _owner.Open(group); _group = group; _open = true; ClearPointer();
        _drawContext = _owner.CurrentContext; _drawSelection = _owner.Selection;
        _phase = Phase.Opening; _phaseCounter = 0; _phaseSeconds = 0;
        _phaseSample = NativeVoiceDramaPhasePolicy.Opening(0);
        _engine.UiMgr.UiQueue.Push(this); Show();
        // Ordinary selector activation supplies its actual same-window pointer.
        // Keep coordinates through phase2 while interaction remains blocked.
        if (initialOwnedPointer is Vector2 point && _window.HasFocus() &&
            float.IsFinite(point.X) && float.IsFinite(point.Y))
        { _pointer = point; _pointerKnown = true; }
        TransitionUnderlay?.Invoke(_phaseSample.UnderlayAlpha,false); QueueRedraw();
    }

    public void HandleNativeCancel()
    {
        if (!OwnsInput || !CanClose) return;
        BeginClose();
    }
    private void BeginClose()
    {
        if (!CanClose) return;
        _drawContext = _owner.CurrentContext; _drawSelection = _owner.Selection;
        // Own42AD21 cue9213 and42AD28 audio120 retirement precede phase3.
        _engine.SoundMgr.PlaySysSe(_cancelCue); _owner.Close();
        _phase = Phase.Closing; _phaseCounter = 0; _phaseSeconds = 0;
        _phaseSample = NativeVoiceDramaPhasePolicy.Closing(0); ClearPointer();
        TransitionUnderlay?.Invoke(_phaseSample.UnderlayAlpha,false); QueueRedraw();
    }
    private void CompleteClose()
    {
        if (!_open) return;
        if (_engine.UiMgr.UiQueue.Count == 0 || _engine.UiMgr.UiQueue.Peek() != this)
            throw new InvalidOperationException("Voice group no longer owns ordinary return");
        _open = false; _group = -1; ClearPointer();
        _engine.UiMgr.ReturnScene();
        // Source4291b5 returns to Voice selector, not Title.Open, story start,
        // a fake BNR entry, or another resource owner derived from this player.
        ReturnedToVoiceSelector?.Invoke();
    }
    private void ClearPointer()
    {
        _pointerKnown = false; _hover = _pressed = -1;
        _enhancedControls?.CancelInteraction(); QueueRedraw();
    }
    private int Hit(Vector2 point)
    {
        for (int chapter = 0; chapter < NativeVoiceDramaPolicy.ChapterCount(_group); chapter++)
        { var r = NativeVoiceDramaPolicy.ChapterBounds(_group,chapter); if (new Rect2(r.X,r.Y,r.Width,r.Height).HasPoint(point)) return chapter; }
        return new Rect2(1164,688,56,24).HasPoint(point) ? 50 : -1;
    }
    private bool Pointer(out Vector2 point)
    {
        point = Vector2.Zero; var transform = GetGlobalTransformWithCanvas();
        if (!_pointerKnown || !float.IsFinite(transform.Determinant()) || transform.Determinant() == 0) return false;
        point = transform.AffineInverse() * _pointer;
        return float.IsFinite(point.X) && float.IsFinite(point.Y);
    }
    public override void _Input(InputEvent input)
    {
        if (EnhancedRuntime.Enabled && _enhancedControls?.HandleInput(input) == true)
        {
            if (input is InputEventMouse enhancedMouse)
            { _pointerKnown = true; _pointer = enhancedMouse.Position; }
            _hover = _pressed = -1; GetViewport().SetInputAsHandled(); QueueRedraw(); return;
        }
        if (!_open || input is not InputEventMouse mouse || !GodotObject.IsInstanceValid(_window) ||
            mouse.WindowId != _window.GetWindowId() || !float.IsFinite(mouse.Position.X) || !float.IsFinite(mouse.Position.Y)) return;
        if (!OwnsContext || !_window.HasFocus()) { ClearPointer(); return; }
        _pointerKnown = true; _pointer = mouse.Position;
        // Coordinates stay current during phases, but no hit, action or cue
        // can be acquired until source state4. Focus loss still discards them.
        if (_phase != Phase.Settled) { _hover = _pressed = -1; return; }
        _hover = Pointer(out Vector2 point) ? Hit(point) : -1;
        // Own player has no chapter hover/select cue calls; selector does.
        QueueRedraw();
        if (input is not InputEventMouseButton button) return;
        if (button.ButtonIndex == MouseButton.Right && button.Pressed)
        { HandleNativeCancel(); GetViewport().SetInputAsHandled(); return; }
        if (button.ButtonIndex != MouseButton.Left) return;
        if (!button.Pressed) { _pressed = -1; QueueRedraw(); return; }
        _pressed = _hover;
        if (_hover < 0) return;
        GetViewport().SetInputAsHandled();
        if (_hover == 50) BeginClose();
        else { _owner.Activate(_hover); _drawSelection = _owner.Selection; QueueRedraw(); }
    }
    public override void _Process(double delta)
    {
        if (!_open) return;
        if (!OwnsContext) { ClearPointer(); _phaseSeconds = 0; return; }
        if (_phase != Phase.Settled)
        {
            // Explicit native60Hz menu policy, capped1s/60updates. This does
            // not claim original wallclock cadence or step shared GAME music.
            if (double.IsFinite(delta) && delta > 0)
                _phaseSeconds = Math.Min(1.0,_phaseSeconds+delta);
            int budget = 60;
            while (_phaseSeconds >= 1.0/60.0 && budget-- > 0 && _open && _phase != Phase.Settled)
            {
                _phaseSeconds -= 1.0/60.0;
                // Source terminalstate3 output precedes a separate state1
                // cleanup callback. Keep endpoint drawing/inputownership until
                // this following native update, rather than return early.
                if (_phase == Phase.CleanupPending) { CompleteClose(); return; }
                _phaseCounter++;
                bool closing = _phase == Phase.Closing;
                _phaseSample = closing ? NativeVoiceDramaPhasePolicy.Closing(_phaseCounter)
                    : NativeVoiceDramaPhasePolicy.Opening(_phaseCounter);
                TransitionUnderlay?.Invoke(_phaseSample.UnderlayAlpha,
                    !closing && _phaseSample.Endpoint);
                if (_phaseSample.Endpoint)
                {
                    _phaseCounter = 0; _phaseSeconds = 0;
                    if (closing) _phase = Phase.CleanupPending;
                    else _phase = Phase.Settled;
                }
            }
            QueueRedraw(); return;
        }
        if (!OwnsInput) { ClearPointer(); return; }
        int next = Pointer(out Vector2 point) ? Hit(point) : -1;
        if (next != _hover) _hover = next;
        _drawContext = _owner.CurrentContext; _drawSelection = _owner.Selection;
        // Native finite playlist may change chapter without pointer input.
        QueueRedraw();
    }

    private Texture2D Texture(string name)
    {
        if (_textures.TryGetValue(name,out var texture)) return texture;
        byte[] bytes = Wa2Resource.LoadFileBuffer(name); using var image = new Godot.Image();
        if (bytes == null || image.LoadTgaFromBuffer(bytes) != Error.Ok)
            throw new System.IO.InvalidDataException("Special Voice UI resource unavailable: " + name);
        texture = EnhancedArtwork.PrepareUi(ImageTexture.CreateFromImage(image), name);
        _textures.Add(name,texture); return texture;
    }
    private void Region(string name, Rect2 destination, Rect2 source, int alpha = 255) =>
        EnhancedUiArtwork.DrawRegion(this, Texture(name),destination,source,new Color(1,1,1,alpha/255f));
    private void ScaledRegion(string name, Rect2 destination, Rect2 source, int alpha)
    {
        var sample = _phaseSample;
        float x0 = NativeVoiceDramaPhasePolicy.ScaledX(destination.Position.X,sample);
        float y0 = NativeVoiceDramaPhasePolicy.ScaledY(destination.Position.Y,sample);
        float x1 = NativeVoiceDramaPhasePolicy.ScaledX(destination.End.X,sample);
        float y1 = NativeVoiceDramaPhasePolicy.ScaledY(destination.End.Y,sample);
        Region(name,new Rect2(x0,y0,x1-x0,y1-y0),source,alpha);
    }
    private int LabelRow(int chapter, int mode) => checked(
        (31 * mode + NativeVoiceDramaPolicy.ChapterAtlasRow(_group,chapter)) * 24);
    private void DrawPlayer()
    {
        if (!_open) return;
        var sample = _phaseSample;
        bool settled = _phase == Phase.Settled, closing = _phase is Phase.Closing or Phase.CleanupPending;
        var context = _drawContext; int selected = _drawSelection.Chapter;
        DrawRect(new Rect2(0,0,1280,720),new Color(0,0,0,sample.OverlayAlpha/255f));
        // Source0..3 translate only header/footer; art/title just fade.
        Region(NativeVoiceDramaPolicy.GroupArtwork(_group),new Rect2(664,80,384,376),new Rect2(0,0,384,376),sample.Alpha);
        Region("VD_Title.tga",new Rect2(152,488,384,32),new Rect2(0,_group*32,384,32),sample.Alpha);
        ScaledRegion("sys_04010.tga",new Rect2(45,-15,304,184),new Rect2(0,0,304,184),sample.Alpha);
        for (int chapter = 0; chapter < NativeVoiceDramaPolicy.ChapterCount(_group); chapter++)
        {
            int y = 88 + 32 * chapter;
            bool sameMode = _drawSelection.ModeSnapshot == context.ModeSnapshot;
            int backgroundV = selected == chapter && sameMode ? 64 : 32;
            ScaledRegion("sys_04100.tga",new Rect2(40,y,400,32),new Rect2(0,backgroundV,400,32),sample.Alpha);
            if (settled && _hover == chapter)
                ScaledRegion("sys_04100.tga",new Rect2(40,y,400,32),new Rect2(0,96,400,32),sample.Alpha);
            ScaledRegion("sys_04101.tga",new Rect2(80,y+4,344,24),new Rect2(0,LabelRow(chapter,context.ModeSnapshot),344,24),sample.Alpha);
        }
        ScaledRegion("sys_04021.tga",new Rect2(496,608,288,40),new Rect2(0,0,288,40),sample.Alpha);
        // Source hides previewframe10/label11 as soon as cancel starts. It
        // scales10 on entry but does not repeat its scale in outgoing state3.
        if (!closing)
        {
            ScaledRegion("sys_04030.tga",new Rect2(120,528,1040,56),new Rect2(0,0,1040,56),sample.Alpha);
            int preview = settled && _hover >= 0 && _hover < NativeVoiceDramaPolicy.ChapterCount(_group) ? _hover : selected;
            int previewMode = settled && _hover >= 0 && _hover < NativeVoiceDramaPolicy.ChapterCount(_group)
                ? context.ModeSnapshot : _drawSelection.ModeSnapshot;
            if (settled && preview >= 0)
                Region("sys_04101.tga",new Rect2(160,552,344,24),new Rect2(0,LabelRow(preview,previewMode),344,24));
        }
        Region("sys_04000.tga",new Rect2(0,sample.HeaderY,1280,40),new Rect2(0,0,1280,40),sample.Alpha);
        Region("sys_09000.tga",new Rect2(0,sample.FooterY,1280,56),new Rect2(0,0,1280,56),sample.Alpha);
        // Original meter layer+2 is above footer+1. This explicit native PCM
        // frontend does not claim original selected-slot/writecursor timing.
        if (settled && _owner.Meter?.Display == true && _owner.Meter.Width > 0)
        {
            int width = _owner.Meter.Width;
            Region(NativeVoiceDramaMeterPolicy.ResourceName,
                new Rect2(NativeVoiceDramaMeterPolicy.X,NativeVoiceDramaMeterPolicy.Y,width,NativeVoiceDramaMeterPolicy.Height),
                new Rect2(0,0,width,NativeVoiceDramaMeterPolicy.Height));
        }
        int exitV = _pressed == 50 ? 48 : _hover == 50 ? 24 : 0;
        Region("sys_09100.tga",new Rect2(1164,sample.ExitY,56,24),new Rect2(0,exitV,56,24),sample.Alpha);
    }
    public override void _ExitTree()
    {
        if (_open) { _owner.Close(); _open = false; }
        if (GodotObject.IsInstanceValid(_window))
        { _window.MouseExited -= ClearPointer; _window.FocusExited -= ClearPointer; _window.SizeChanged -= ClearPointer; }
    }
}
