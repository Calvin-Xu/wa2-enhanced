// SPDX-License-Identifier: MIT
// Enhanced main-window chrome only. Scene coordinates and native buttons stay
// under Godot's ownership; the framebuffer itself remains opaque.
using Godot;
using System;
using System.Runtime.InteropServices;

public partial class EnhancedMainWindowAppearance : Node
{
    private const string NodeName = "EnhancedMainWindowAppearance";
    private static WeakReference<EnhancedMainWindowAppearance> attached;
    private Window ownerWindow;
    private nint nativeWindowHandle;
    private long nativeWindowId = DisplayServer.InvalidWindowId;
    private nint liveResizeSelector;
    private bool liveResizeFailed;
    private bool refreshQueued, warned, startupLogged, initialFrameSized;
    private Window.ModeEnum? appliedNativeMode;
    private double[] initialFrameBefore, initialFrameAfter, initialContentBefore, initialContentAfter, nativeFrameAspect;

    public static void Attach(Window window)
    {
        if (!EnhancedRuntime.Available || OS.GetName() != "macOS" ||
            !GodotObject.IsInstanceValid(window) || !window.IsInsideTree() ||
            window != window.GetTree().Root || window.IsEmbedded() ||
            !DisplayServer.HasFeature(DisplayServer.Feature.ExtendToTitle) ||
            window.HasNode(NodeName)) return;
        if (attached != null && attached.TryGetTarget(out var previous) &&
            GodotObject.IsInstanceValid(previous)) return;
        var appearance = new EnhancedMainWindowAppearance {
            Name = NodeName, ownerWindow = window,
            ProcessMode = ProcessModeEnum.Always
        };
        attached = new WeakReference<EnhancedMainWindowAppearance>(appearance);
        // Setup can be ready while the root is still admitting its main scene.
        // Keep this insertion beyond that busy-tree boundary.
        Callable.From(() => {
            if (GodotObject.IsInstanceValid(window) && window.IsInsideTree())
            {
                // Install the observer before chrome work can start a transition.
                EnhancedMacWindowLifecycle.Attach(window);
                window.AddChild(appearance);
            }
            else appearance.Free();
        }).CallDeferred();
    }

    public override void _Ready()
    {
        // Unlike a borderless window, ExtendToTitle preserves the native frame,
        // traffic lights, resize behavior and fullscreen transitions. The
        // initial full-size native frame is normalized below; content scaling,
        // canvas transforms, input and scene layout remain under Godot's control.
        ownerWindow.ExtendToTitle = true;
        // Reuse the companion-window native drag strip without adding content
        // padding. Keep it below Enhanced buttons and dictionary overlays.
        var dragLayer = new CanvasLayer { Name = "EnhancedMainTitleDrag", Layer = 127 };
        AddChild(dragLayer);
        dragLayer.AddChild(new EnhancedNativeTitlebar {
            Name = "EnhancedMainNativeTitlebar", OwnerWindow = ownerWindow, WindowedOnly = true,
            MouseFilter = Control.MouseFilterEnum.Stop, FocusMode = Control.FocusModeEnum.None
        });
        ownerWindow.TitlebarChanged += QueueRefresh;
        ownerWindow.VisibilityChanged += QueueRefresh;
        // Fullscreen exit can finish after TitlebarChanged. Its final size
        // notification reapplies the windowed constraint on the restored frame.
        ownerWindow.SizeChanged += QueueModeRefresh;
        RefreshNativeTitle();
        QueueRefresh();
    }

    public override void _Input(InputEvent input)
    {
        if (input is not InputEventKey key || !key.Pressed || key.Echo ||
            key.Keycode != Key.F || !key.MetaPressed || !key.CtrlPressed ||
            key.AltPressed || key.ShiftPressed ||
            !GodotObject.IsInstanceValid(ownerWindow) || !ownerWindow.IsInsideTree() ||
            ownerWindow != GetTree().Root || !ownerWindow.Visible || !ownerWindow.HasFocus() ||
            key.WindowId != ownerWindow.GetWindowId()) return;

        // The macOS main-window shortcut does not claim Cmd-F or events from
        // Transcript/settings windows. Godot and the existing lifecycle owner
        // retain fullscreen transitions, native chrome and keep-aspect layout.
        ownerWindow.SetInputAsHandled();
        ownerWindow.Mode = ownerWindow.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen
            ? Window.ModeEnum.Windowed : Window.ModeEnum.Fullscreen;
    }

    private void QueueModeRefresh()
    {
        // An ordinary user resize is handled entirely by AppKit's constraint.
        // Only a mode transition (not every intermediate pixel) needs native
        // chrome/aspect reapplication, especially on settled fullscreen exit.
        if (!initialFrameSized || appliedNativeMode != ownerWindow.Mode) QueueRefresh();
    }

    private void QueueRefresh()
    {
        if (refreshQueued || !IsInsideTree()) return;
        refreshQueued = true;
        Callable.From(() => {
            refreshQueued = false;
            if (IsInsideTree()) RefreshNativeTitle();
        }).CallDeferred();
    }

    private void RefreshNativeTitle()
    {
        if (!GodotObject.IsInstanceValid(ownerWindow) || !ownerWindow.Visible ||
            ownerWindow.GetWindowId() == DisplayServer.InvalidWindowId) return;
        // Godot exposes NSWindow* directly on macOS. Hiding its decorative title
        // leaves Window.Title intact for the Dock, accessibility and window menu.
        // Godot owns the full-size-content-view flag and its resize callbacks.
        try
        {
            nint handle = (nint)DisplayServer.WindowGetNativeHandle(
                DisplayServer.HandleType.WindowHandle, ownerWindow.GetWindowId());
            if (handle == 0) return;
            nativeWindowHandle = handle;
            nativeWindowId = ownerWindow.GetWindowId();
            // Avoid forcing native chrome/layout invalidation at each live
            // resize step. Only repair the decorative title if it changed.
            if (GetInteger(handle, Selector("titleVisibility")) != 1)
                SetInteger(handle, Selector("setTitleVisibility:"), 1); // NSWindowTitleHidden
            SizeInitialNativeFrame(handle);
            SetNativeWindowAspect(handle);
            appliedNativeMode = ownerWindow.Mode;
            if (!startupLogged) nativeFrameAspect = GetSize(handle, Selector("aspectRatio")).Values();
        }
        catch (DllNotFoundException) { WarnOnce(); }
        catch (EntryPointNotFoundException) { WarnOnce(); }
        if (!startupLogged)
        {
            startupLogged = true;
            Rect2 visible = ownerWindow.GetVisibleRect();
            // One bounded non-sensitive startup observation. No profile path,
            // scene text, input tracking, repeated telemetry or QA bypass.
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
                kind = "enhanced_main_window_startup", debug_build = OS.IsDebugBuild(),
                extend_to_title = ownerWindow.ExtendToTitle, transparent_bg = ownerWindow.TransparentBg,
                window_id = ownerWindow.GetWindowId(), mode = ownerWindow.Mode.ToString(),
                initial_size = new[] { ownerWindow.Size.X, ownerWindow.Size.Y },
                decorated_size = new[] { ownerWindow.GetSizeWithDecorations().X, ownerWindow.GetSizeWithDecorations().Y },
                visible_rect = new[] { visible.Position.X, visible.Position.Y, visible.Size.X, visible.Size.Y },
                native_frame_before = initialFrameBefore, native_frame_after = initialFrameAfter,
                native_content_before = initialContentBefore, native_content_after = initialContentAfter,
                native_frame_aspect = nativeFrameAspect,
                managed_mvid = typeof(EnhancedMainWindowAppearance).Assembly.ManifestModule.ModuleVersionId.ToString()
            }));
        }
    }

    internal static void RefreshNativeState(Window window)
    {
        if (attached != null && attached.TryGetTarget(out var appearance) &&
            GodotObject.IsInstanceValid(appearance) && appearance.ownerWindow == window)
            appearance.QueueRefresh();
    }

    internal static bool IsLiveResizing(Window window)
    {
        if (attached == null || !attached.TryGetTarget(out var appearance) ||
            !GodotObject.IsInstanceValid(appearance) || !GodotObject.IsInstanceValid(window) ||
            appearance.ownerWindow != window || appearance.nativeWindowHandle == 0 || appearance.liveResizeFailed ||
            appearance.nativeWindowId != window.GetWindowId()) return false;
        // Called on the normal main-thread render path. This does not advance
        // clocks or synthesize events; AppKit owns the live-resize interval.
        try
        {
            if (appearance.liveResizeSelector == 0) appearance.liveResizeSelector = Selector("inLiveResize");
            return GetBoolean(appearance.nativeWindowHandle, appearance.liveResizeSelector);
        }
        catch (DllNotFoundException) { appearance.liveResizeFailed = true; }
        catch (EntryPointNotFoundException) { appearance.liveResizeFailed = true; }
        return false; // Preserve the existing debounce on an unavailable bridge.
    }

    internal static bool TryGetScreenMaximumFramesPerSecond(Window window, out int maximum)
    {
        maximum = 0;
        if (OS.GetName() != "macOS" || !GodotObject.IsInstanceValid(window) ||
            !window.IsInsideTree() || window.IsEmbedded()) return false;
        try
        {
            nint handle = (nint)DisplayServer.WindowGetNativeHandle(
                DisplayServer.HandleType.WindowHandle, window.GetWindowId());
            if (handle == 0) return false;
            nint screen = GetObject(handle, Selector("screen"));
            nint getter = Selector("maximumFramesPerSecond");
            if (screen == 0 || !RespondsToSelector(screen, Selector("respondsToSelector:"), getter)) return false;
            long value = (long)GetInteger(screen, getter);
            if (value < 24 || value > 1000) return false;
            maximum = (int)value;
            return true; // Capability only, never an instantaneous ProMotion measurement.
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    private void SetNativeWindowAspect(nint handle)
    {
        if (RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return;
        int width = ProjectSettings.GetSetting("display/window/size/viewport_width", 0).AsInt32();
        int height = ProjectSettings.GetSetting("display/window/size/viewport_height", 0).AsInt32();
        if (width <= 0 || height <= 0) return;
        int divisor = width, remainder = height;
        while (remainder != 0)
        {
            int next = divisor % remainder;
            divisor = remainder;
            remainder = next;
        }
        width /= divisor;
        height /= divisor;

        // FullSizeContentView fills the whole native frame, including the title
        // area. Constrain that frame, not the conventional title-excluded
        // content rectangle. AppKit handles edge/corner dragging continuously;
        // there is no resize-and-snap loop or canvas/input compensation.
        NativeSize content = GetSize(handle, Selector("contentAspectRatio"));
        if (content.Width != 0 || content.Height != 0)
            SetSize(handle, Selector("setContentAspectRatio:"), new NativeSize());
        bool fullscreen = ownerWindow.Mode == Window.ModeEnum.Fullscreen ||
            ownerWindow.Mode == Window.ModeEnum.ExclusiveFullscreen ||
            EnhancedMacWindowLifecycle.IsFullscreenOrTransition(ownerWindow);
        NativeSize current = GetSize(handle, Selector("aspectRatio"));
        if (fullscreen)
        {
            // AppKit documents resetting resize increments as the operation
            // that clears an established frame-aspect constraint.
            if (current.Width != 0 || current.Height != 0)
                SetSize(handle, Selector("setResizeIncrements:"), new NativeSize { Width = 1, Height = 1 });
        }
        else if (current.Width != width || current.Height != height)
            SetSize(handle, Selector("setAspectRatio:"), new NativeSize { Width = width, Height = height });
        // Fullscreen remains screen-sized. Godot's unchanged keep-aspect
        // stretch fits the game without cropping or stretching its image.
    }

    private void SizeInitialNativeFrame(nint handle)
    {
        if (initialFrameSized || EnhancedMacWindowLifecycle.IsFullscreenOrTransition(ownerWindow)) return;
        if (ownerWindow.Mode != Window.ModeEnum.Windowed || !ownerWindow.ExtendToTitle ||
            RuntimeInformation.ProcessArchitecture != Architecture.Arm64) return;
        int width = ProjectSettings.GetSetting("display/window/size/viewport_width", 0).AsInt32();
        int height = ProjectSettings.GetSetting("display/window/size/viewport_height", 0).AsInt32();
        if (width <= 0 || height <= 0) return;

        // Godot creates an ordinary content-sized NSWindow, then enables
        // FullSizeContentView while retaining its taller decorated frame.
        // Its set-size API also uses frameRectForContentRect. Set only that
        // initial native height to the game's aspect at its existing width;
        // AppKit's normal resize notification updates Godot's viewport and input.
        NativeRect frame = GetRect(handle, Selector("frame"));
        nint view = GetObject(handle, Selector("contentView"));
        if (!double.IsFinite(frame.Width) || !double.IsFinite(frame.Height) ||
            !double.IsFinite(frame.Y) || frame.Width <= 0 || frame.Height <= 0 || view == 0) return;
        // A fullscreen launch defers this until the first windowed frame.
        initialFrameSized = true;
        initialFrameBefore = frame.Values();
        initialContentBefore = GetRect(view, Selector("frame")).Values();
        double nextHeight = frame.Width * height / width;
        if (double.IsFinite(nextHeight) && nextHeight > 0 && Math.Abs(frame.Height - nextHeight) > .01)
        {
            frame.Y += frame.Height - nextHeight; // Keep the native top-left fixed.
            frame.Height = nextHeight;
            SetRect(handle, Selector("setFrame:display:"), frame, true);
        }
        initialFrameAfter = GetRect(handle, Selector("frame")).Values();
        initialContentAfter = GetRect(view, Selector("frame")).Values();
    }

    private void WarnOnce()
    {
        if (warned) return;
        warned = true;
        GD.PushWarning("ウインドウのタイトル表示を変更できませんでした。");
    }

    public override void _ExitTree()
    {
        nativeWindowHandle = 0;
        nativeWindowId = DisplayServer.InvalidWindowId;
        if (!GodotObject.IsInstanceValid(ownerWindow)) return;
        ownerWindow.TitlebarChanged -= QueueRefresh;
        ownerWindow.VisibilityChanged -= QueueRefresh;
        ownerWindow.SizeChanged -= QueueModeRefresh;
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetInteger(nint receiver, nint selector, nint value);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint GetInteger(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool GetBoolean(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool RespondsToSelector(nint receiver, nint selector, nint argument);

    // NSRect is four CGFloat doubles on this package's arm64 macOS target.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public double X, Y, Width, Height;
        public readonly double[] Values() => new[] { X, Y, Width, Height };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public double Width, Height;
        public readonly double[] Values() => new[] { Width, Height };
    }

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint GetObject(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern NativeRect GetRect(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern NativeSize GetSize(nint receiver, nint selector);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetSize(nint receiver, nint selector, NativeSize value);

    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SetRect(nint receiver, nint selector, NativeRect value,
        [MarshalAs(UnmanagedType.I1)] bool display);
}
