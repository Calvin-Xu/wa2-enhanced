// SPDX-License-Identifier: MIT
// Presentation policy only. The scenario and original animation ticks stay 60 Hz.
using Godot;
using System;

public partial class EnhancedDisplayPacing : Node
{
    private const string NodeName = "EnhancedDisplayPacing";
    private static WeakReference<EnhancedDisplayPacing> attached;
    private Window mainWindow;
    private double elapsed;
    private int lastLimit = -1;
    private bool initialized;
    public static bool ActiveVsync { get; private set; } = true;
    public static int ScreenMaximum { get; private set; } = 60;
    public static string ScreenMaximumSource { get; private set; } = "fallback";
    public static bool RestartRequired => EnhancedRuntime.Available &&
        ActiveVsync != (!EnhancedRuntime.Enabled || EnhancedRuntime.RenderVsync);

    public static void Attach(Window window)
    {
        if (!EnhancedRuntime.Available || !GodotObject.IsInstanceValid(window) ||
            window != window.GetTree().Root || window.HasNode(NodeName)) return;
        if (attached != null && attached.TryGetTarget(out var previous) &&
            GodotObject.IsInstanceValid(previous)) return;
        var host = new EnhancedDisplayPacing { Name = NodeName, mainWindow = window,
            ProcessMode = ProcessModeEnum.Always };
        attached = new WeakReference<EnhancedDisplayPacing>(host);
        // Setup may be entering the root; avoid its busy-tree boundary.
        Callable.From(() => {
            if (GodotObject.IsInstanceValid(window) && window.IsInsideTree()) window.AddChild(host);
            else host.Free();
        }).CallDeferred();
    }

    public override void _Ready()
    {
        EnhancedRuntime.Initialize();
        // In Godot 4.5 macOS Compatibility this sets the CURRENT CGL context,
        // not a context selected by window ID. Apply once during main-window
        // admission, before companion windows. Later windows inherit it.
        // User changes therefore take effect on restart, never via context tricks.
        ActiveVsync = !EnhancedRuntime.Enabled || EnhancedRuntime.RenderVsync;
        DisplayServer.WindowSetVsyncMode(ActiveVsync
            ? DisplayServer.VSyncMode.Enabled : DisplayServer.VSyncMode.Disabled,
            (int)mainWindow.GetWindowId());
        initialized = true;
        Refresh();
    }

    internal static int ResolveLimit(bool enhanced, int selected, bool vsync, int screenMaximum)
    {
        if (!enhanced) return 60;
        if (selected != 0) return selected;
        // Automatic avoids a second software limiter with synchronized swaps.
        // With synchronization disabled, retain a bounded display-capability
        // ceiling rather than silently driving the GPU without a limit.
        return vsync ? 0 : (screenMaximum is >= 24 and <= 1000 ? screenMaximum : 60);
    }

    public static void ApplyPreferences()
    {
        if (attached != null && attached.TryGetTarget(out var host) &&
            GodotObject.IsInstanceValid(host) && host.initialized) host.Refresh();
        else Engine.MaxFps = ResolveLimit(EnhancedRuntime.Enabled,
            EnhancedRuntime.RenderFrameLimit, ActiveVsync, ScreenMaximum);
    }

    public override void _Process(double delta)
    {
        elapsed += delta;
        if (elapsed < .5) return;
        elapsed = 0;
        // A move between displays or a display-mode change updates the bounded
        // unsynchronized Auto ceiling. No native query runs at frame frequency.
        Refresh();
    }

    private void Refresh()
    {
        if (!GodotObject.IsInstanceValid(mainWindow) || !mainWindow.IsInsideTree()) return;
        if (EnhancedMainWindowAppearance.TryGetScreenMaximumFramesPerSecond(mainWindow, out int maximum))
        { ScreenMaximum = maximum; ScreenMaximumSource = "NSScreen"; }
        else
        {
            double nominal = DisplayServer.ScreenGetRefreshRate(mainWindow.CurrentScreen);
            if (double.IsFinite(nominal) && nominal >= 24 && nominal <= 1000)
            { ScreenMaximum = (int)Math.Round(nominal); ScreenMaximumSource = "nominal"; }
            else { ScreenMaximum = 60; ScreenMaximumSource = "fallback"; }
        }
        int limit = ResolveLimit(EnhancedRuntime.Enabled, EnhancedRuntime.RenderFrameLimit,
            ActiveVsync, ScreenMaximum);
        if (limit != lastLimit) { Engine.MaxFps = limit; lastLimit = limit; }
    }
}
