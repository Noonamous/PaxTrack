using System.Runtime.InteropServices;

namespace PaxTrack;

/// <summary>
/// The small part of AppKit and Foundation that Avalonia does not expose. Every member is a
/// quiet no-op away from macOS, so the desk can run on a development host.
/// </summary>
internal static unsafe partial class Cocoa
{
    const string ObjC = "/usr/lib/libobjc.A.dylib";
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string AppKit = "/System/Library/Frameworks/AppKit.framework/AppKit";

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_allocateClassPair(nint parent, string name, nint extra);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial byte class_addMethod(nint type, nint selector, nint code, string signature);
    [LibraryImport(ObjC)] private static partial void objc_registerClassPair(nint type);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Send(nint target, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Send(nint target, nint selector, nint a);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint Send(nint target, nint selector, ulong a, nint b);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void Send(nint target, nint selector, nint a, nint b);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void Send(nint target, nint selector, nint a, nint b, nint c, nint d);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial void Send(nint target, nint selector, nint a, nint b, nint c, nint d, nint e);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial byte Ask(nint target, nint selector);
    [LibraryImport(CF)] private static partial nint CFStringCreateWithCharacters(nint allocator, char* text, nint length);
    [LibraryImport(CF)] private static partial void CFRelease(nint item);
    [LibraryImport(CF)] private static partial int CFUserNotificationDisplayAlert(double timeout, uint flags, nint icon, nint sound, nint localization,
        nint header, nint message, nint accept, nint other, nint third, out nuint response);

    static nint Selector(string name) => sel_registerName(name);
    static nint Text(string value) { fixed (char* text = value) return CFStringCreateWithCharacters(0, text, value.Length); }

    /// <summary>A stop alert that works before any window exists and after one has failed.</summary>
    internal static void Alert(string title, string message)
    {
        if (!OperatingSystem.IsMacOS()) { Console.Error.WriteLine($"{title}\n{message}"); return; }
        nint head = Text(title), body = Text(message), accept = Text("OK");
        try { _ = CFUserNotificationDisplayAlert(0, 0, 0, 0, 0, head, body, accept, 0, 0, out _); }
        finally { CFRelease(head); CFRelease(body); CFRelease(accept); }
    }

    /// <summary>Whether the key event being handled comes from holding the key down.</summary>
    internal static bool? KeyRepeats()
    {
        if (!OperatingSystem.IsMacOS()) return null;
        nint app = Send(objc_getClass("NSApplication"), Selector("sharedApplication"));
        nint current = app == 0 ? 0 : Send(app, Selector("currentEvent"));
        const nint keyDown = 10;
        if (current == 0 || Send(current, Selector("type")) != keyDown) return null;
        return Ask(current, Selector("isARepeat")) != 0;
    }

    /// <summary>The user's own choice for double-clicking a title bar, from System Settings.</summary>
    internal static string TitleBarAction()
    {
        if (!OperatingSystem.IsMacOS()) return "Maximize";
        nint key = Text("AppleActionOnDoubleClick");
        try
        {
            nint value = Send(Send(objc_getClass("NSUserDefaults"), Selector("standardUserDefaults")), Selector("stringForKey:"), key);
            nint utf8 = value == 0 ? 0 : Send(value, Selector("UTF8String"));
            return Marshal.PtrToStringUTF8(utf8) ?? "Maximize";
        }
        finally { CFRelease(key); }
    }

    // App Nap and timer coalescing would starve the silent rehearsal clock while the window is
    // covered. This asks for neither display nor system wakefulness.
    const ulong Rehearsing = 0x00EF_FFFFUL | 0xFF_0000_0000UL;
    static nint activity;
    internal static void KeepResponsive(bool playing)
    {
        if (!OperatingSystem.IsMacOS() || playing == (activity != 0)) return;
        nint process = Send(objc_getClass("NSProcessInfo"), Selector("processInfo"));
        if (playing)
        {
            nint reason = Text("Rehearsal playback");
            try { activity = Send(Send(process, Selector("beginActivityWithOptions:reason:"), Rehearsing, reason), Selector("retain")); }
            finally { CFRelease(reason); }
        }
        else
        {
            nint finished = activity; activity = 0;
            Send(process, Selector("endActivity:"), finished);
            Send(finished, Selector("release"));
        }
    }

    /// <summary>Workspace notices that must stop playback. Each names an exported AppKit constant.</summary>
    internal static readonly string[] Interruptions =
    [
        "NSWorkspaceWillSleepNotification", "NSWorkspaceDidWakeNotification",
        "NSWorkspaceSessionDidResignActiveNotification", "NSWorkspaceWillPowerOffNotification"
    ];
    internal const string ScreenLocked = "com.apple.screenIsLocked";

    static Action? interrupted;
    static nint observer;

    /// <summary>Calls back on the main thread for sleep, wake, user switch, shutdown and screen lock.</summary>
    internal static void ObserveSession(Action stop)
    {
        if (!OperatingSystem.IsMacOS() || observer != 0) return;
        interrupted = stop;
        nint type = objc_allocateClassPair(objc_getClass("NSObject"), "PaxTrackSessionObserver", 0);
        nint notice = Selector("sessionChanged:");
        class_addMethod(type, notice, (nint)(delegate* unmanaged<nint, nint, nint, void>)&SessionChanged, "v@:@");
        objc_registerClassPair(type);
        observer = Send(Send(type, Selector("alloc")), Selector("init"));

        nint center = Send(Send(objc_getClass("NSWorkspace"), Selector("sharedWorkspace")), Selector("notificationCenter"));
        nint library = NativeLibrary.Load(AppKit);
        foreach (string name in Interruptions)
        {
            nint constant = *(nint*)NativeLibrary.GetExport(library, name);
            Send(center, Selector("addObserver:selector:name:object:"), observer, notice, constant, 0);
        }
        // Deliver at once. By default these wait until the application is active again.
        const nint deliverImmediately = 4;
        nint locked = Text(ScreenLocked);
        Send(Send(objc_getClass("NSDistributedNotificationCenter"), Selector("defaultCenter")),
            Selector("addObserver:selector:name:object:suspensionBehavior:"), observer, notice, locked, 0, deliverImmediately);
        CFRelease(locked);
    }

    internal static void ForgetSession()
    {
        if (observer == 0) return;
        nint gone = observer; observer = 0; interrupted = null;
        Send(Send(Send(objc_getClass("NSWorkspace"), Selector("sharedWorkspace")), Selector("notificationCenter")), Selector("removeObserver:"), gone);
        Send(Send(objc_getClass("NSDistributedNotificationCenter"), Selector("defaultCenter")), Selector("removeObserver:"), gone);
        Send(gone, Selector("release"));
    }

    /// <summary>Posts one of the notices above inside this process only. Used by --verify-mac.</summary>
    internal static void Rehearse(string notice)
    {
        nint constant = *(nint*)NativeLibrary.GetExport(NativeLibrary.Load(AppKit), notice);
        nint center = Send(Send(objc_getClass("NSWorkspace"), Selector("sharedWorkspace")), Selector("notificationCenter"));
        Send(center, Selector("postNotificationName:object:"), constant, 0);
    }
    internal static bool Observing => observer != 0;
    internal static bool Responsive => activity != 0;

    [UnmanagedCallersOnly]
    static void SessionChanged(nint self, nint selector, nint notice)
    {
        try { interrupted?.Invoke(); }
        catch (Exception e) { App.RecordFault(e); }
    }
}
