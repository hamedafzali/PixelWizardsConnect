using System.Runtime.InteropServices;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>The two native protections every overlay window needs before it is first shown. Each returns false on failure.</summary>
public interface IOverlayWindowNative
{
    /// <summary>Makes the window ignore the pointer and keyboard entirely and never take activation (ADR-002 B3, click-through).</summary>
    bool ApplyClickThrough(IntPtr handle);

    /// <summary>Asks the OS to leave this window out of screen capture, so annotations are never burned into the stream or echoed.</summary>
    bool ExcludeFromCapture(IntPtr handle);
}

/// <summary>
/// Applies the protections before the first show and decides whether showing is safe. Click-through is
/// mandatory (fail closed: a window that could swallow clicks is never shown); capture exclusion is best
/// effort (a Warning goes to the session timeline and drawing continues, because the annotations are vector
/// data that the video pipeline never rasterizes in any case).
/// </summary>
public sealed class OverlayWindowGuard
{
    private readonly IOverlayWindowNative _native;
    private readonly Action<string> _warn;

    public OverlayWindowGuard(IOverlayWindowNative native, Action<string> warn)
    {
        _native = native;
        _warn = warn;
    }

    /// <summary>True when the window may be shown.</summary>
    public bool PrepareBeforeShow(IntPtr handle)
    {
        bool clickThrough = Safe(() => _native.ApplyClickThrough(handle));
        if (!clickThrough) _warn("Overlay not shown: could not make the drawing overlay click-through");
        // Applied even when click-through failed so the result is reported once, but the window will not be shown.
        bool excluded = Safe(() => _native.ExcludeFromCapture(handle));
        if (!excluded) _warn("Overlay could not be excluded from screen capture on this system");
        return clickThrough;
    }

    private static bool Safe(Func<bool> f)
    {
        try { return f(); } catch { return false; }
    }
}

/// <summary>
/// Real implementation. Windows: extended styles via SetWindowLongPtr and SetWindowDisplayAffinity.
/// macOS: NSWindow ignoresMouseEvents and sharingType through the Objective-C runtime.
/// Linux and anything else: no-op returning false (documented best effort; the guard then refuses to show).
/// </summary>
public sealed class OverlayWindowNative : IOverlayWindowNative
{
    // ---- Windows ----
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr value);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int value);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    // ---- macOS ----
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const ulong NSWindowSharingNone = 0;

    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern void SendULong(IntPtr receiver, IntPtr selector, ulong arg);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool RecvBool(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern ulong RecvULong(IntPtr receiver, IntPtr selector);

    public bool ApplyClickThrough(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return false;
        if (OperatingSystem.IsWindows())
        {
            long add = WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            if (IntPtr.Size == 8)
            {
                long cur = GetWindowLongPtr64(handle, GWL_EXSTYLE).ToInt64();
                SetWindowLongPtr64(handle, GWL_EXSTYLE, new IntPtr(cur | add));
                return (GetWindowLongPtr64(handle, GWL_EXSTYLE).ToInt64() & add) == add;
            }
            int cur32 = GetWindowLong32(handle, GWL_EXSTYLE);
            SetWindowLong32(handle, GWL_EXSTYLE, cur32 | (int)add);
            return (GetWindowLong32(handle, GWL_EXSTYLE) & (int)add) == (int)add;
        }
        if (OperatingSystem.IsMacOS())
        {
            SendBool(handle, sel_registerName("setIgnoresMouseEvents:"), true);
            return RecvBool(handle, sel_registerName("ignoresMouseEvents"));
        }
        return false; // Linux: no portable click-through here; the guard refuses to show the overlay.
    }

    public bool ExcludeFromCapture(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return false;
        if (OperatingSystem.IsWindows())
            return SetWindowDisplayAffinity(handle, WDA_EXCLUDEFROMCAPTURE); // Windows 10 2004+; false on older builds
        if (OperatingSystem.IsMacOS())
        {
            SendULong(handle, sel_registerName("setSharingType:"), NSWindowSharingNone);
            return RecvULong(handle, sel_registerName("sharingType")) == NSWindowSharingNone;
        }
        return false;
    }
}
