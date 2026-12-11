using System.Runtime.InteropServices;
using Avalonia.Controls;
using PixelWizard.Core.Interfaces;

namespace PixelWizard.AvaloniaClient.Platform;

/// <summary>
/// Tells the screen capture which native windows to leave out of the video (macOS ScreenCaptureKit
/// excludes them by window number). A window registers once it is open, because an NSWindow only has a
/// window number after it is ordered in, and unregisters when it closes. No-op off macOS, where the
/// per-window capture exclusion is done by the window itself (display affinity on Windows).
/// </summary>
public static class CaptureExclusionBinder
{
    /// <summary>Registers <paramref name="window"/> for exclusion for as long as it is open. Call before Show.</summary>
    public static void Bind(Window window, ICaptureExclusions? exclusions = null, Action<string>? warn = null)
    {
        if (!OperatingSystem.IsMacOS()) return;
        exclusions ??= CaptureExclusionRegistry.Shared;
        void Register() => TryRegister(window, window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero,
            window.TryGetPlatformHandle()?.HandleDescriptor, exclusions, MacWindowNumber, warn);
        window.Opened += (_, _) => Register();
        window.Closed += (_, _) => exclusions.Unregister(window);
        if (window.IsVisible) Register();
    }

    /// <summary>The testable core: resolves the window number from the native handle and registers it. Returns true when registered.</summary>
    internal static bool TryRegister(object owner, IntPtr handle, string? descriptor, ICaptureExclusions exclusions,
        Func<IntPtr, long> windowNumber, Action<string>? warn = null)
    {
        if (handle == IntPtr.Zero || descriptor != "NSWindow")
        {
            warn?.Invoke("A window could not be registered for capture exclusion (no NSWindow handle).");
            return false;
        }
        long number;
        try { number = windowNumber(handle); }
        catch (Exception ex)
        {
            warn?.Invoke($"A window could not be registered for capture exclusion ({ex.GetType().Name}).");
            return false;
        }
        if (number <= 0)
        {
            warn?.Invoke("A window could not be registered for capture exclusion (it has no window number yet).");
            return false;
        }
        exclusions.Register(owner, number);
        return true;
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern nint SendNInt(IntPtr receiver, IntPtr selector);

    /// <summary>NSWindow windowNumber (the CGWindowID ScreenCaptureKit calls windowID).</summary>
    internal static long MacWindowNumber(IntPtr nsWindow) => SendNInt(nsWindow, sel_registerName("windowNumber"));
}
