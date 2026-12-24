// SPDX-License-Identifier: MIT
// Shift-hover lookup ownership. No interpreter, input-policy or dictionary writes.
using Godot;
using System;
using System.Collections.Generic;

public partial class EnhancedLookup : Node
{
    private static readonly List<WeakReference<Wa2Label>> labels = new();
    private static EnhancedDictionaryService dictionary;
    private static readonly List<EnhancedLookupPopup> popups = new();
    private static readonly Dictionary<ulong, (string Key, EnhancedLookupPopup Popup)> lookupOwners = new();
    private static readonly Dictionary<ulong, string> dismissed = new();
    private sealed class Overlay
    {
        public CanvasLayer Layer;
        public Control Shield;
        public Vector2 Scale = Vector2.One;
        public Action Refresh;
        public readonly List<EnhancedLookupPopup> Panels = new();
    }
    private static readonly Dictionary<ulong, Overlay> overlays = new();
    private static string serviceKey;
    private sealed class Pointer
    {
        public Vector2 Screen, Local;
        public bool Inside, Shift, Ctrl, Alt;
    }
    private static readonly Dictionary<long, Pointer> pointers = new();
    public static void Track(Window window, InputEvent input)
    {
        if (!EnhancedRuntime.Available || input is not InputEventFromWindow owned || owned.WindowId != window.GetWindowId()) return;
        long id = window.GetWindowId();
        if (!pointers.TryGetValue(id, out var pointer))
        {
            if (pointers.Count >= 32) return;
            pointers[id] = pointer = new Pointer();
            window.MouseExited += () => pointer.Inside = false;
            window.FocusExited += () => pointer.Inside = false;
            window.SizeChanged += () => pointer.Inside = false;
            window.TreeExiting += () => pointers.Remove(id);
        }
        if (input is InputEventWithModifiers modifiers)
        { pointer.Shift = modifiers.ShiftPressed; pointer.Ctrl = modifiers.CtrlPressed; pointer.Alt = modifiers.AltPressed; }
        if (input is InputEventKey key)
        {
            if (key.Keycode == Key.Shift) pointer.Shift = key.Pressed;
            if (key.Keycode == Key.Ctrl) pointer.Ctrl = key.Pressed;
            if (key.Keycode == Key.Alt) pointer.Alt = key.Pressed;
        }
        bool held = EnhancedLookupSettings.Modifier switch { "none" => true, "ctrl" => pointer.Ctrl, "alt" => pointer.Alt, _ => pointer.Shift };
        if (!held) dismissed.Clear();
        if (input is InputEventMouse mouse)
        {
            pointer.Local = mouse.Position;
            pointer.Screen = window.GetScreenTransform() * mouse.Position;
            pointer.Inside = window.GetVisibleRect().HasPoint(mouse.Position);
        }
    }
    public static bool TryPointer(Window window, out Vector2 screen)
    {
        screen = Vector2.Zero;
        if (!pointers.TryGetValue(window.GetWindowId(), out var pointer) || !pointer.Inside || !window.Visible) return false;
        screen = pointer.Screen;
        return EnhancedLookupSettings.Modifier switch
        { "none" => true, "ctrl" => pointer.Ctrl || Input.IsKeyPressed(Key.Ctrl),
            "alt" => pointer.Alt || Input.IsKeyPressed(Key.Alt), _ => pointer.Shift || Input.IsKeyPressed(Key.Shift) };
    }
    public static bool TryLocalPointer(Window window, out Vector2 local, out Vector2 screen)
    {
        local = Vector2.Zero;
        if (!TryPointer(window, out screen)) return false;
        local = pointers[window.GetWindowId()].Local;
        return true;
    }
    public override void _Input(InputEvent input) => Track(GetWindow(), input);
    private Wa2Label target;
    private int targetIndex = -1;
    private double dwell;
    public static void Register(Wa2Label label)
    {
        if (!EnhancedRuntime.Available || label == null) return;
        foreach (var weak in labels) if (weak.TryGetTarget(out var item) && ReferenceEquals(item, label)) return;
        labels.Add(new WeakReference<Wa2Label>(label));
    }
    internal static EnhancedDictionaryService Dictionary()
    {
        string key = EnhancedLookupSettings.DictionaryPath + "\n" + EnhancedLookupSettings.DeconjugationDataPath;
        if (dictionary == null || key != serviceKey)
        {
            _ = ShutdownDictionaryAsync(); serviceKey = key;
            dictionary = new EnhancedDictionaryService(ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString(),
                ProjectSettings.GetSetting("wa2/enhanced_uv", "uv").AsString(), EnhancedLookupSettings.DictionaryPath, EnhancedLookupSettings.DeconjugationDataPath);
            _ = dictionary.WarmupAsync();
        }
        return dictionary;
    }
    private static System.Threading.Tasks.Task dictionaryShutdown = System.Threading.Tasks.Task.CompletedTask;
    internal static System.Threading.Tasks.Task ShutdownDictionaryAsync()
    {
        var closing = dictionary; dictionary = null;
        if (closing != null)
        {
            var pending = closing.ShutdownAsync();
            dictionaryShutdown = dictionaryShutdown.IsCompletedSuccessfully ? pending :
                System.Threading.Tasks.Task.WhenAll(dictionaryShutdown, pending);
        }
        return dictionaryShutdown;
    }
    public override void _Ready()
    {
        EnhancedLookupSettings.Initialize();
#if DEBUG
        EnhancedAnkiMedia.Diagnostic = label => EnhancedFlowTrace.Mark(label);
#endif
        EnhancedAnkiMedia.Warmup(ProjectSettings.GetSetting("wa2/enhanced_workspace", "").AsString(),
            ProjectSettings.GetSetting("wa2/enhanced_uv", "uv").AsString());
        EnhancedLookupSettings.Changed += PrepareDictionary;
        PrepareDictionary();
    }
    private static void PrepareDictionary() { if (EnhancedLookupSettings.Active) _ = Dictionary(); }
    public override void _Process(double delta)
    {
        // Monitor/DPI transitions need not emit a Window resize. Recompute the
        // small transform pair, and mutate layout only when it actually changed.
        foreach (var overlay in overlays.Values) overlay.Refresh?.Invoke();
        var engine = Wa2EngineMain.Engine;
        if (!EnhancedLookupSettings.Active || !GodotObject.IsInstanceValid(engine) || engine.State != Wa2EngineMain.GameState.GAME)
        { target = null; dwell = 0; return; }
        if (EnhancedLookupSettings.CaptureHistory) EnhancedMiningContext.Observe(engine);
        var window = engine.GetWindow();
        if (!TryLocalPointer(window, out Vector2 pointer, out Vector2 screen) || !CanHover(this, pointer))
        { target = null; dwell = 0; return; }
        if (engine.UiMgr.UiQueue.Count == 0) return;
        Node page = engine.UiMgr.UiQueue.Peek();
        for (int n = labels.Count - 1; n >= 0; n--)
        {
            if (!labels[n].TryGetTarget(out var label) || !GodotObject.IsInstanceValid(label)) { labels.RemoveAt(n); continue; }
            if (!label.IsVisibleInTree() || label.GetViewport() != window || label.GetWindow() != window || !page.IsAncestorOf(label)) continue;
            bool clipped = false;
            for (Node node = label.GetParent(); node is CanvasItem; node = node.GetParent())
                if (node is Control clip && clip.ClipContents && !new Rect2(Vector2.Zero, clip.Size).HasPoint(clip.GetGlobalTransformWithCanvas().AffineInverse() * pointer))
                { clipped = true; break; }
            if (clipped || !label.TryEnhancedLookupAt(pointer, out string text, out int index) || char.IsWhiteSpace(text[index])) continue;
            if (!ReferenceEquals(target, label) || targetIndex != index) { target = label; targetIndex = index; dwell = 0; }
            dwell += delta;
            if (dwell < 0.15) return;
            dwell = -100000;
            var entry = label.EnhancedLookupEntry;
            if (entry == null && ReferenceEquals(label, engine.AdvMain.TextLabel) && engine.Backlogs.Count > 0) entry = engine.Backlogs[^1];
            // During an inline segment reveal the backlog still describes
            // its previous completed segment. Lookup is safe; that old scene
            // and voice must not be presented as the newly visible context.
            if (ReferenceEquals(label, engine.AdvMain.TextLabel) && engine.AdvMain.State != Wa2AdvMain.AdvState.WAIT_CLICK) entry = null;
            Open(this, engine, entry, text, index, screen, false, false, label.EnhancedLookupFingerprint); return;
        }
        target = null; targetIndex = -1; dwell = 0;
    }
    public static void Open(Node source, Wa2EngineMain engine, BacklogEntry entry, string sentence, int index, Vector2 screen, bool recursive, bool manual = false, string expectedFingerprint = null)
    {
        EnhancedLookupSettings.Initialize();
        if (!EnhancedLookupSettings.Active || sentence == null || index < 0 || index >= sentence.Length ||
            !GodotObject.IsInstanceValid(source) || !source.IsInsideTree() || recursive && !manual && !EnhancedLookupSettings.RecursiveLookups) return;
        popups.RemoveAll(p => !GodotObject.IsInstanceValid(p) || p.IsQueuedForDeletion());
        // One child per text owner; recursive children are embedded siblings in
        // the same native viewport, never separate desktop windows.
        EnhancedLookupPopup parent = ParentPopup(source);
        ulong ownerId = parent?.GetInstanceId() ?? source.GetWindow().GetInstanceId();
        string lookupKey = sentence + "\n" + index + "\n" + recursive + "\n" + manual + "\n" +
            (expectedFingerprint ?? (entry == null ? "" : EnhancedMiningContext.RowFingerprint(entry)));
        if (!manual && dismissed.TryGetValue(ownerId, out string closedKey) && closedKey == lookupKey) return;
        dismissed.Remove(ownerId);
        if (lookupOwners.TryGetValue(ownerId, out var previous) && GodotObject.IsInstanceValid(previous.Popup))
        {
            if (previous.Key == lookupKey && !previous.Popup.IsQueuedForDeletion()) return;
            previous.Popup.Close(false);
            popups.Remove(previous.Popup);
        }
        if (popups.Count >= 8) return;
        Window window = source.GetWindow();
        Overlay overlay = OverlayFor(window);
        Vector2 area = overlay.Shield.Size;
        var popup = new EnhancedLookupPopup { Visible = false,
            Size = DesiredPopupSize(area),
            MouseFilter = Control.MouseFilterEnum.Stop };
        popup.Configure(engine, entry, sentence, index, recursive, expectedFingerprint ?? (entry == null ? null : EnhancedMiningContext.RowFingerprint(entry)));
        overlay.Shield.AddChild(popup); popups.Add(popup); overlay.Panels.Add(popup);
        lookupOwners[ownerId] = (lookupKey, popup);
        popup.TreeExiting += () =>
        {
            if (lookupOwners.TryGetValue(ownerId, out var owned) && ReferenceEquals(owned.Popup, popup)) lookupOwners.Remove(ownerId);
            popups.Remove(popup);
            overlay.Panels.Remove(popup);
            if (overlay.Panels.Count == 0 && GodotObject.IsInstanceValid(overlay.Layer))
            { overlays.Remove(window.GetInstanceId()); overlay.Layer.QueueFree(); }
        };
        Vector2 viewportPointer = window.GetScreenTransform().AffineInverse() * screen;
        Vector2 pointer = overlay.Shield.GetGlobalTransformWithCanvas().AffineInverse() * viewportPointer;
        popup.Position = Place(pointer, popup.Size, area);
        popup.Show(); popup.GrabFocus();
        if (EnhancedRuntime.QaDiagnostics) GD.Print(System.Text.Json.JsonSerializer.Serialize(new {
            kind = "enhanced_lookup_open", recursive, manual, source = source.GetType().Name,
            qualified_row = entry != null, displayed_fingerprint = expectedFingerprint }));
        parent?.ChildPopup(popup);
    }
    internal static float PopupMargin(Vector2 area) => Math.Max(0, Math.Min(12, Math.Min(area.X, area.Y) / 4));
    internal static Vector2 DesiredPopupSize(Vector2 area)
    {
        float margin = PopupMargin(area);
        var available = new Vector2(Math.Max(1, area.X - margin * 2), Math.Max(1, area.Y - margin * 2));
        return new Vector2(Math.Clamp(EnhancedLookupSettings.FontSize * 28, Math.Min(240, available.X), available.X),
            Math.Clamp(EnhancedLookupSettings.FontSize * (640f / 24), Math.Min(240, available.Y), available.Y));
    }
    internal static Vector2 Place(Vector2 pointer, Vector2 size, Vector2 area)
    {
        float margin = PopupMargin(area);
        float x = pointer.X + 14, y = pointer.Y + 20;
        if (x + size.X > area.X - margin) x = pointer.X - size.X - 14;
        if (y + size.Y > area.Y - margin) y = Math.Max(margin, pointer.Y - size.Y - 14);
        return new Vector2(Math.Clamp(x, margin, Math.Max(margin, area.X - size.X - margin)),
            Math.Clamp(y, margin, Math.Max(margin, area.Y - size.Y - margin)));
    }
    internal static EnhancedLookupPopup ParentPopup(Node source)
    {
        for (Node parent = source; parent != null && parent is not Window; parent = parent.GetParent())
            if (parent is EnhancedLookupPopup popup) return popup;
        return null;
    }
    public static bool InputBlocked(Window window)
    {
        if (EnhancedRouteCoordinator.GameplayBlocked) return true;
        if (!EnhancedRuntime.Enabled || !GodotObject.IsInstanceValid(window) || !overlays.TryGetValue(window.GetInstanceId(), out var layer)) return false;
        return layer.Panels.Exists(p => GodotObject.IsInstanceValid(p) && p.Visible && !p.IsQueuedForDeletion());
    }
    // Godot's polled action state is process-wide, including native Transcript
    // windows. A Control/Command key in any dictionary must not skip the game.
    public static bool GameplayBlocked => EnhancedRouteCoordinator.GameplayBlocked || (EnhancedRuntime.Enabled &&
        popups.Exists(p => GodotObject.IsInstanceValid(p) && p.Visible && !p.IsQueuedForDeletion()));
    internal static bool CanHover(Node source, Vector2 pointer)
    {
        if (!overlays.TryGetValue(source.GetWindow().GetInstanceId(), out var layer)) return true;
        for (int n = layer.Panels.Count - 1; n >= 0; n--)
        {
            var panel = layer.Panels[n];
            if (!GodotObject.IsInstanceValid(panel) || !panel.Visible || panel.IsQueuedForDeletion() || !new Rect2(Vector2.Zero, panel.Size).HasPoint(panel.GetGlobalTransformWithCanvas().AffineInverse() * pointer)) continue;
            return !panel.SceneShowing && panel.IsAncestorOf(source);
        }
        // The shield continues to consume clicks and block gameplay. Polling
        // an uncovered original text region is nevertheless allowed, so a new
        // Shift-hover can replace the root popup at its new pointer anchor.
        // A visible foreground dictionary always wins over text beneath it.
        return ParentPopup(source) == null;
    }
    internal static bool IsTopmost(EnhancedLookupPopup popup)
    {
        if (!overlays.TryGetValue(popup.GetWindow().GetInstanceId(), out var overlay)) return false;
        for (int n = overlay.Panels.Count - 1; n >= 0; n--)
            if (GodotObject.IsInstanceValid(overlay.Panels[n]) && overlay.Panels[n].Visible && !overlay.Panels[n].IsQueuedForDeletion())
                return ReferenceEquals(overlay.Panels[n], popup);
        return false;
    }
    internal static void Dismiss(EnhancedLookupPopup popup)
    {
        foreach (var pair in lookupOwners)
            if (ReferenceEquals(pair.Value.Popup, popup))
            { if (dismissed.Count >= 64) dismissed.Clear(); dismissed[pair.Key] = pair.Value.Key; break; }
    }
    private static Overlay OverlayFor(Window window)
    {
        ulong id = window.GetInstanceId();
        if (overlays.TryGetValue(id, out var existing) && GodotObject.IsInstanceValid(existing.Layer) && !existing.Layer.IsQueuedForDeletion()) return existing;
        var result = new Overlay { Layer = new CanvasLayer { Layer = 200, Name = "EnhancedDictionaryOverlay" },
            Shield = new Control { MouseFilter = Control.MouseFilterEnum.Stop } };
        window.AddChild(result.Layer); result.Layer.AddChild(result.Shield);
        result.Shield.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopLeft);
        result.Shield.Position = Vector2.Zero;
        result.Shield.GuiInput += input =>
        {
            if (input is InputEventMouseButton mouse && mouse.Pressed && mouse.ButtonIndex is MouseButton.Left or MouseButton.Right)
            { CloseWindow(window); result.Shield.AcceptEvent(); }
        };
        Window canonical = CanonicalWindow(window);
        window.SizeChanged += Resize;
        if (!ReferenceEquals(canonical, window)) canonical.SizeChanged += Resize;
        void Resize()
        {
            if (!GodotObject.IsInstanceValid(result.Shield) || !GodotObject.IsInstanceValid(window)) return;
            Vector2 scale = PopupScale(CanonicalWindow(window), window);
            Vector2 size = window.GetVisibleRect().Size / scale;
            if (scale.IsEqualApprox(result.Scale) && size.IsEqualApprox(result.Shield.Size)) return;
            result.Scale = scale; result.Layer.Scale = scale; result.Shield.Size = size;
            foreach (var popup in result.Panels.ToArray())
                if (GodotObject.IsInstanceValid(popup)) popup.FitWithin(size);
        }
        result.Layer.TreeExiting += () => {
            if (GodotObject.IsInstanceValid(window)) window.SizeChanged -= Resize;
            if (!ReferenceEquals(canonical, window) && GodotObject.IsInstanceValid(canonical)) canonical.SizeChanged -= Resize;
            if (overlays.TryGetValue(id, out var current) && ReferenceEquals(current, result)) overlays.Remove(id);
        };
        result.Refresh = Resize;
        overlays[id] = result; Resize(); return result;
    }
    private static Window CanonicalWindow(Window fallback)
    {
        var engine = Wa2EngineMain.Engine;
        return GodotObject.IsInstanceValid(engine) && engine.IsInsideTree() ? engine.GetWindow() : fallback;
    }
    internal static Vector2 PopupScale(Window canonical, Window source)
    {
        // Screen-transform basis vectors include each Window's actual viewport
        // stretch (and any shared Retina factor); their ratio ignores desktop
        // origins and gives equal physical popup text in game and Transcript.
        // Source text/input retain their original viewport coordinates.
        Transform2D target = canonical.GetScreenTransform(), current = source.GetScreenTransform();
        return PopupScale(new Vector2(target.X.Length(), target.Y.Length()),
            new Vector2(current.X.Length(), current.Y.Length()));
    }
    internal static Vector2 PopupScale(Vector2 canonicalPixelsPerUnit, Vector2 sourcePixelsPerUnit)
    {
        static float Ratio(float target, float current)
        {
            if (!float.IsFinite(target) || !float.IsFinite(current) || target <= 0 || current <= 0) return 1;
            float ratio = target / current;
            return float.IsFinite(ratio) && ratio > 0 ? ratio : 1;
        }
        return new Vector2(Ratio(canonicalPixelsPerUnit.X, sourcePixelsPerUnit.X), Ratio(canonicalPixelsPerUnit.Y, sourcePixelsPerUnit.Y));
    }
    public static void CloseWindow(Window window)
    {
        if (!GodotObject.IsInstanceValid(window) || !overlays.TryGetValue(window.GetInstanceId(), out var overlay)) return;
        foreach (var popup in overlay.Panels.ToArray()) if (GodotObject.IsInstanceValid(popup)) popup.Close();
    }
    public static void OpenManual(Node source, Wa2EngineMain owner)
    { Open(source, owner, null, "日本語", 0, source.GetWindow().GetScreenTransform() * new Vector2(80, 80), true, true); }
    public static void CloseAll()
    {
        foreach (var p in popups.ToArray()) if (GodotObject.IsInstanceValid(p)) p.Close(false);
        popups.Clear(); lookupOwners.Clear(); dismissed.Clear();
    }
    public override void _ExitTree()
    {
        EnhancedLookupSettings.Changed -= PrepareDictionary;
        CloseAll();
        var dictionaryShutdown = ShutdownDictionaryAsync();
        var mediaShutdown = EnhancedAnkiMedia.Shutdown();
        EnhancedMiningContext.CloseForSession(); labels.Clear();
        // Only final session teardown waits. A background cleanup task can be
        // cut short when the managed process exits, orphaning uv's Python child.
        try
        {
            if (!System.Threading.Tasks.Task.WhenAll(dictionaryShutdown, mediaShutdown).Wait(TimeSpan.FromSeconds(12)))
                GD.PushWarning("Enhanced lookup worker shutdown exceeded its final-exit deadline.");
        }
        catch (Exception error) { GD.PushWarning("Enhanced lookup worker shutdown: " + error.GetBaseException().Message); }
    }
}
