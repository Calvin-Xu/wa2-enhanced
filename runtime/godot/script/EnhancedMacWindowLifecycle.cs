// SPDX-License-Identifier: MIT
// Wait for owned fullscreen exit and this application's hide before tree teardown.
// Godot keeps its NSWindow delegate and remains the sole native window owner.
using Godot;
using System;
using System.Runtime.InteropServices;
using System.Threading;

public partial class EnhancedMacWindowLifecycle : Node
{
    internal const string NodeName = "EnhancedMacWindowLifecycle";
    private const ulong ExitDeadlineUsec = 8_000_000;
    private const ulong FullscreenStyle = 1UL << 14;
    private static EnhancedMacWindowLifecycle active;
    private static nint observerClass;
    private static readonly NotificationHandler Handler = ReceiveNotification;
    private static readonly string[] Names = {
        "NSWindowWillEnterFullScreenNotification", "NSWindowDidEnterFullScreenNotification",
        "NSWindowWillExitFullScreenNotification", "NSWindowDidExitFullScreenNotification",
        "NSApplicationDidHideNotification"
    };
    private static readonly string[] Methods = {
        "wa2WillEnter:", "wa2DidEnter:", "wa2WillExit:", "wa2DidExit:", "wa2ApplicationDidHide:"
    };
    private readonly nint[] selectors = new nint[5];
    private Window window;
    private nint nativeWindow, nativeApplication, observer, center;
    private int transition, fullScreen, exitSerial, callbackFailed;
    private int willEnterSerial, didEnterSerial, willExitSerial;
    private int loggedWillEnter, loggedDidEnter, loggedWillExit, loggedExit, events;
    private int refreshedWillEnter, refreshedDidEnter, refreshedWillExit, refreshedExitSerial, requiredExitSerial;
    private bool ready, quitStarted, waitingForExit, exitRequested, acknowledged, warned, quitReady;
    private ulong began, acknowledgeFrame;
    private int hideSerial, loggedHideSerial, requiredHideSerial;
    private bool hideStageStarted, hideRequested, hideAcknowledged, alreadyHiddenAtRequest;
    private bool visibilitySampled, applicationHidden, ownedWindowVisible;
    private ulong hideRequestFrame, hideAcknowledgementFrame, visibilitySampleFrame;

    internal static void Attach(Window root)
    {
        if (!EnhancedRuntime.Available || OS.GetName() != "macOS" ||
            !GodotObject.IsInstanceValid(root) || root != root.GetTree().Root || root.HasNode(NodeName)) return;
        root.AddChild(new EnhancedMacWindowLifecycle {
            Name = NodeName, window = root, ProcessMode = ProcessModeEnum.Always
        });
    }

    public override void _Ready()
    {
        try
        {
            nativeWindow = (nint)DisplayServer.WindowGetNativeHandle(
                DisplayServer.HandleType.WindowHandle, window.GetWindowId());
            if (nativeWindow == 0) throw new InvalidOperationException("Missing owned native window");
            nativeApplication = SendObject(GetClass("NSApplication"), Selector("sharedApplication"));
            if (nativeApplication == 0) throw new InvalidOperationException("Missing current native application");
            if (observerClass == 0)
            {
                const string name = "WA2EnhancedWindowLifecycleObserverV2";
                if (GetClass(name) != 0) throw new InvalidOperationException("Observer class name already registered");
                nint candidate = AllocateClass(GetClass("NSObject"), name, 0);
                if (candidate == 0) throw new InvalidOperationException("Cannot allocate native observer class");
                nint implementation = Marshal.GetFunctionPointerForDelegate(Handler);
                foreach (string method in Methods)
                    if (!AddMethod(candidate, Selector(method), implementation, "v@:@"))
                    { DisposeClass(candidate); throw new InvalidOperationException("Cannot register notification method"); }
                RegisterClass(candidate);
                observerClass = candidate;
            }
            observer = SendObject(observerClass, Selector("new"));
            center = SendObject(GetClass("NSNotificationCenter"), Selector("defaultCenter"));
            if (observer == 0 || center == 0) throw new InvalidOperationException("Cannot create native observer");
            active = this;
            for (int i = 0; i < Names.Length; i++)
            {
                selectors[i] = Selector(Methods[i]);
                nint name = SendString(GetClass("NSString"), Selector("stringWithUTF8String:"), Names[i]);
                AddObserver(center, Selector("addObserver:selector:name:object:"), observer, selectors[i], name,
                    i == 4 ? nativeApplication : nativeWindow);
            }
            fullScreen = HasFullscreenStyle() ? 1 : 0;
            ready = true;
            Event("observer_ready");
        }
        catch (Exception error)
        {
            ReleaseObserver();
            Warn("native observer unavailable: " + error.GetType().Name);
            Event("observer_unavailable");
        }
    }

    // The callback only records scalar state. It never calls a Godot API,
    // replaces a delegate, destroys a window, or lets an exception cross ABI.
    private static void ReceiveNotification(nint self, nint command, nint notification)
    {
        var owner = active;
        if (owner == null || owner.observer != self) return;
        try
        {
            if (command == owner.selectors[4])
            {
                if (SendObject(notification, Selector("object")) == owner.nativeApplication)
                    Interlocked.Increment(ref owner.hideSerial);
                return;
            }
            if (SendObject(notification, Selector("object")) != owner.nativeWindow) return;
            if (command == owner.selectors[0])
            { Volatile.Write(ref owner.transition, 1); Interlocked.Increment(ref owner.willEnterSerial); }
            else if (command == owner.selectors[1])
            { Volatile.Write(ref owner.fullScreen, 1); Volatile.Write(ref owner.transition, 0); Interlocked.Increment(ref owner.didEnterSerial); }
            else if (command == owner.selectors[2])
            { Volatile.Write(ref owner.transition, 2); Interlocked.Increment(ref owner.willExitSerial); }
            else if (command == owner.selectors[3])
            {
                Volatile.Write(ref owner.fullScreen, 0);
                Interlocked.Increment(ref owner.exitSerial);
                Volatile.Write(ref owner.transition, 0);
            }
        }
        catch { Volatile.Write(ref owner.callbackFailed, 1); }
    }

    public override void _Process(double delta)
    {
        ObserveNotifications();
        int entering = Volatile.Read(ref willEnterSerial), entered = Volatile.Read(ref didEnterSerial);
        int exiting = Volatile.Read(ref willExitSerial), exited = Volatile.Read(ref exitSerial);
        if (entering == refreshedWillEnter && entered == refreshedDidEnter &&
            exiting == refreshedWillExit && exited == refreshedExitSerial) return;
        refreshedWillEnter = entering; refreshedDidEnter = entered;
        refreshedWillExit = exiting; refreshedExitSerial = exited;
        // Main-thread deferred chrome refresh also clears the aspect constraint
        // during WillEnter, before AppKit finishes positioning a Split View tile.
        // No NSWindow frame is resized during a native transition.
        EnhancedMainWindowAppearance.RefreshNativeState(window);
    }

    internal static bool IsFullscreenOrTransition(Window target)
    {
        var owner = active;
        if (owner == null || !owner.ready || owner.window != target) return false;
        try { return Volatile.Read(ref owner.transition) != 0 || Volatile.Read(ref owner.fullScreen) != 0 || owner.HasFullscreenStyle(); }
        catch { return target.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen; }
    }

    // Called by the ordinary quit coordinator on normal process frames after
    // audio acknowledgement. Window.Mode is eager in Godot's macOS backend;
    // only the owned DidExit notification acknowledges native completion.
    public bool PrepareForQuit()
    {
        if (quitReady) return true;
        ObserveNotifications();
        if (!quitStarted)
        {
            quitStarted = true; began = Time.GetTicksUsec();
            requiredExitSerial = Volatile.Read(ref exitSerial);
            Event("quit_started");
        }
        if (!ready) return FinishQuit("quit_bridge_unavailable");
        if (Time.GetTicksUsec() - began >= ExitDeadlineUsec || Volatile.Read(ref callbackFailed) != 0)
        { Warn("native fullscreen exit or application hide was not acknowledged; using bounded ordinary shutdown"); return FinishQuit("quit_fallback"); }
        try
        {
            int state = Volatile.Read(ref transition);
            if (state == 2) waitingForExit = true;
            if (state != 0) return false; // Let an existing enter/exit finish once.
            if (waitingForExit)
            {
                if (Volatile.Read(ref exitSerial) <= requiredExitSerial || HasFullscreenStyle()) return false;
                if (!acknowledged)
                {
                    acknowledged = true; acknowledgeFrame = Engine.GetProcessFrames();
                    EnhancedMainWindowAppearance.RefreshNativeState(window);
                    Event("exit_acknowledged");
                    return false; // One regular pump after native acknowledgement.
                }
                // Preserve the existing ordinary frame after DidExit before
                // asking only this application's AppKit windows to hide.
                return Engine.GetProcessFrames() > acknowledgeFrame && PrepareApplicationHide();
            }
            bool fullscreen = Volatile.Read(ref fullScreen) != 0 || HasFullscreenStyle() ||
                window.Mode is Window.ModeEnum.Fullscreen or Window.ModeEnum.ExclusiveFullscreen;
            if (!fullscreen) return FinishQuit("quit_ready_windowed");
            waitingForExit = true;
            if (!exitRequested)
            {
                exitRequested = true;
                Event("exit_requested");
                window.Mode = Window.ModeEnum.Windowed;
            }
            return false;
        }
        catch (Exception error)
        { Warn("native shutdown bridge failed: " + error.GetType().Name); return FinishQuit("quit_bridge_failed"); }
    }

    private bool PrepareApplicationHide()
    {
        SampleVisibility();
        if (!hideStageStarted)
        {
            hideStageStarted = true;
            hideRequestFrame = Engine.GetProcessFrames();
            requiredHideSerial = Volatile.Read(ref hideSerial);
            alreadyHiddenAtRequest = applicationHidden;
            if (!alreadyHiddenAtRequest)
            {
                hideRequested = true; // Set before the potentially synchronous notification.
                Event("application_hide_requested");
                SendArgument(nativeApplication, Selector("hide:"), 0);
            }
            else Event("application_already_hidden");
            return false;
        }
        // DidHide is an application-level acknowledgement. Also confirm the
        // owned main window is no longer visible; neither proves Space cleanup.
        if (Engine.GetProcessFrames() <= hideRequestFrame) return false;
        if (!applicationHidden || ownedWindowVisible ||
            !alreadyHiddenAtRequest && Volatile.Read(ref hideSerial) <= requiredHideSerial) return false;
        if (!hideAcknowledged)
        {
            hideAcknowledged = true;
            hideAcknowledgementFrame = Engine.GetProcessFrames();
            Event("application_hide_acknowledged");
            return false;
        }
        return Engine.GetProcessFrames() > hideAcknowledgementFrame && FinishQuit("quit_ready_after_exit");
    }

    private void SampleVisibility()
    {
        applicationHidden = SendBool(nativeApplication, Selector("isHidden"));
        ownedWindowVisible = SendBool(nativeWindow, Selector("isVisible"));
        visibilitySampled = true;
        visibilitySampleFrame = Engine.GetProcessFrames();
    }

    private bool FinishQuit(string phase) { Event(phase); quitReady = true; return true; }
    private void ObserveNotifications()
    {
        int value = Volatile.Read(ref willEnterSerial);
        if (value != loggedWillEnter) { loggedWillEnter = value; Event("will_enter"); }
        value = Volatile.Read(ref didEnterSerial);
        if (value != loggedDidEnter) { loggedDidEnter = value; Event("did_enter"); }
        value = Volatile.Read(ref willExitSerial);
        if (value != loggedWillExit) { loggedWillExit = value; Event("will_exit"); }
        value = Volatile.Read(ref exitSerial);
        if (value != loggedExit) { loggedExit = value; Event("did_exit"); }
        value = Volatile.Read(ref hideSerial);
        if (value != loggedHideSerial) { loggedHideSerial = value; Event("application_did_hide"); }
    }
    private void Event(string phase)
    {
        // Main-thread only. Reserve twelve of the 32 lifetime rows for shutdown;
        // no paths, dialogue, input coordinates or native addresses are logged.
        if (events >= 32 || !quitStarted && events >= 20) return;
        events++;
        try
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {
                kind = "enhanced_macos_window_lifecycle", phase,
                process_frame = Engine.GetProcessFrames(), ticks_usec = Time.GetTicksUsec(),
                owned_window = true, observer_ready = ready, transition = Volatile.Read(ref transition),
                fullscreen = Volatile.Read(ref fullScreen) != 0, exit_serial = Volatile.Read(ref exitSerial),
                quit_started = quitStarted, exit_requested = exitRequested, acknowledged,
                hide_stage_started = hideStageStarted, hide_requested = hideRequested,
                hide_serial = Volatile.Read(ref hideSerial), required_hide_serial = requiredHideSerial,
                hide_request_frame = hideRequestFrame, already_hidden_at_request = alreadyHiddenAtRequest,
                hide_acknowledged = hideAcknowledged, hide_acknowledgement_frame = hideAcknowledgementFrame,
                visibility_sampled = visibilitySampled, visibility_sample_frame = visibilitySampleFrame,
                application_hidden = applicationHidden, owned_window_visible = ownedWindowVisible,
                callback_failed = Volatile.Read(ref callbackFailed) != 0
            }));
        }
        catch { /* Diagnostic output must not alter shutdown. */ }
    }

    private bool HasFullscreenStyle() => (unchecked((ulong)SendInteger(nativeWindow, Selector("styleMask"))) & FullscreenStyle) != 0;
    private void Warn(string detail)
    {
        if (warned) return;
        warned = true;
        GD.PushWarning("Enhanced macOS window shutdown: " + detail);
    }
    private void ReleaseObserver()
    {
        if (ReferenceEquals(active, this)) active = null;
        if (observer != 0)
        {
            if (center != 0) SendArgument(center, Selector("removeObserver:"), observer);
            SendVoid(observer, Selector("release"));
        }
        observer = center = nativeWindow = nativeApplication = 0; ready = false;
    }
    public override void _ExitTree() => ReleaseObserver();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void NotificationHandler(nint self, nint command, nint notification);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_getClass")]
    private static extern nint GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "sel_registerName")]
    private static extern nint Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_allocateClassPair")]
    private static extern nint AllocateClass(nint parent, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, nuint extra);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "class_addMethod")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool AddMethod(nint cls, nint selector, nint implementation, [MarshalAs(UnmanagedType.LPUTF8Str)] string types);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_registerClassPair")]
    private static extern void RegisterClass(nint cls);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_disposeClassPair")]
    private static extern void DisposeClass(nint cls);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint SendObject(nint target, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint SendInteger(nint target, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendBool(nint target, nint selector);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern nint SendString(nint target, nint selector, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void AddObserver(nint target, nint selector, nint observer, nint method, nint name, nint obj);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SendArgument(nint target, nint selector, nint argument);
    [DllImport("/usr/lib/libobjc.A.dylib", EntryPoint = "objc_msgSend")]
    private static extern void SendVoid(nint target, nint selector);
}
