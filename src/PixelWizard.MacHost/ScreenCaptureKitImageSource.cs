using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using PixelWizard.Core.Interfaces;

namespace PixelWizard.MacHost;

/// <summary>Finds out, without side effects, whether the ScreenCaptureKit screenshot API can be used.</summary>
[SupportedOSPlatform("osx")]
internal static class ScreenCaptureKitProbe
{
    public const string FrameworkPath = "/System/Library/Frameworks/ScreenCaptureKit.framework/ScreenCaptureKit";

    public static ScreenCaptureKitSupport Probe()
    {
        if (!OperatingSystem.IsMacOS()) return ScreenCaptureKitSupport.NotMacOS;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(CaptureBackendSelector.DisableEnvironmentVariable)))
            return ScreenCaptureKitSupport.DisabledByEnvironment;
        // SCScreenshotManager is macOS 14+. (Environment.OSVersion reports the Darwin version on macOS, so ask the OS properly.)
        if (!OperatingSystem.IsMacOSVersionAtLeast(14)) return ScreenCaptureKitSupport.OsTooOld;
        if (!NativeLibrary.TryLoad(FrameworkPath, out _)) return ScreenCaptureKitSupport.FrameworkMissing;
        if (ObjCBlock.ResolveGlobalBlockIsa() == IntPtr.Zero) return ScreenCaptureKitSupport.SelectorMissing;

        return HasClassMethod("SCScreenshotManager", "captureImageWithFilter:configuration:completionHandler:")
            && HasClassMethod("SCShareableContent", "getShareableContentExcludingDesktopWindows:onScreenWindowsOnly:completionHandler:")
            && HasInstanceMethod("SCContentFilter", "initWithDisplay:excludingWindows:")
            && HasInstanceMethod("SCStreamConfiguration", "setWidth:")
            && HasInstanceMethod("SCStreamConfiguration", "setHeight:")
            ? ScreenCaptureKitSupport.Available
            : ScreenCaptureKitSupport.SelectorMissing;
    }

    private static bool HasClassMethod(string cls, string sel)
    {
        var c = ObjC.objc_getClass(cls);
        return c != IntPtr.Zero && ObjC.class_getClassMethod(c, ObjC.Sel(sel)) != IntPtr.Zero;
    }

    private static bool HasInstanceMethod(string cls, string sel)
    {
        var c = ObjC.objc_getClass(cls);
        return c != IntPtr.Zero && ObjC.class_getInstanceMethod(c, ObjC.Sel(sel)) != IntPtr.Zero;
    }
}

/// <summary>
/// Display grab through <c>SCScreenshotManager</c> (macOS 14+) with the registered overlay and badge
/// windows excluded by an <c>SCContentFilter</c>, so annotations never reach the video. The filter is
/// rebuilt (from fresh shareable content) when the exclusion set changes, when a registered window has
/// not been found yet, and every few seconds. Every asynchronous call waits at most <c>timeout</c>.
/// Nothing is started in the constructor; the first <see cref="Grab"/> does the work.
/// </summary>
[SupportedOSPlatform("osx")]
internal sealed class ScreenCaptureKitImageSource : IDisplayImageSource
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMilliseconds(500);
    private const uint PixelFormatBgra = 0x42475241; // 'BGRA'

    private readonly uint _displayId;
    private readonly ICaptureExclusions _exclusions;
    private readonly Action<string> _log;
    private readonly TimeSpan _timeout;
    private readonly IntPtr _isa;
    private readonly object _gate = new();

    private IntPtr _filter, _config;
    private int _configW, _configH;
    private int _builtVersion = -1;
    private int _unresolved;
    private readonly HoldbackTracker _holdback;
    private string _lastUnresolvedLog = "";
    private ObjCAsyncOutcome? _lastCaptureOutcome;
    private readonly Stopwatch _sinceBuilt = new();
    private readonly Stopwatch _sinceAttempt = Stopwatch.StartNew();
    private bool _attempted;

    public ScreenCaptureKitImageSource(uint displayId, ICaptureExclusions exclusions, Action<string> log, TimeSpan? timeout = null,
        HoldbackTracker? holdback = null)
    {
        _holdback = holdback ?? new HoldbackTracker();
        _displayId = displayId;
        _exclusions = exclusions;
        _log = log;
        _timeout = timeout ?? DefaultTimeout;
        _isa = ObjCBlock.ResolveGlobalBlockIsa();
        if (_isa == IntPtr.Zero) throw new InvalidOperationException("_NSConcreteGlobalBlock not found");
    }

    public string Name => "ScreenCaptureKit";
    public bool ExcludesOverlay => true;

    public IntPtr Grab(int logicalWidth, int logicalHeight)
    {
        if (logicalWidth <= 0 || logicalHeight <= 0) return IntPtr.Zero;
        lock (_gate)
        {
            var pool = ObjC.objc_autoreleasePoolPush();
            try
            {
                if (!EnsureFilter()) return IntPtr.Zero;
                EnsureConfig(logicalWidth, logicalHeight);

                var cls = ObjC.objc_getClass("SCScreenshotManager");
                var sel = ObjC.Sel("captureImageWithFilter:configuration:completionHandler:");
                var outcome = ObjCAsync.Run(_isa,
                    block => ObjC.Msg(cls, sel, _filter, _config, block),
                    CGImageRetain, _timeout, out var image);

                if (_lastCaptureOutcome != outcome)
                {
                    if (outcome != ObjCAsyncOutcome.Ok || _lastCaptureOutcome != null)
                        _log(outcome == ObjCAsyncOutcome.Ok
                            ? "ScreenCaptureKit capture recovered."
                            : $"ScreenCaptureKit capture returned no frame ({outcome}); check Screen Recording permission.");
                    _lastCaptureOutcome = outcome;
                }
                return outcome == ObjCAsyncOutcome.Ok ? image : IntPtr.Zero;
            }
            finally { ObjC.objc_autoreleasePoolPop(pool); }
        }
    }

    private bool EnsureFilter()
    {
        int version = _exclusions.Version;
        bool have = _filter != IntPtr.Zero;
        var sinceBuilt = _sinceBuilt.IsRunning ? _sinceBuilt.Elapsed : TimeSpan.Zero;
        var sinceAttempt = _attempted ? _sinceAttempt.Elapsed : TimeSpan.MaxValue;
        if (!FilterRefreshPolicy.NeedsRefresh(have, _builtVersion, version, sinceBuilt, _unresolved, sinceAttempt))
            return ExclusionResolver.MayProduceFrame(have, _unresolved);

        _attempted = true;
        _sinceAttempt.Restart();
        // Fail safe: if the exclusion set changed and the rebuild failed, the old filter would not hide
        // the new window, so produce no frame rather than burn an annotation into the video.
        if (!RebuildFilter(version) && have && _builtVersion != version) ReleaseFilter();
        // One decision for success and failure alike: a rebuild that left exclusion windows unresolved
        // must not produce a frame either.
        return ExclusionResolver.MayProduceFrame(_filter != IntPtr.Zero, _unresolved);
    }

    private bool RebuildFilter(int version)
    {
        var wanted = _exclusions.Snapshot(); // read after the version so a racing change is picked up next time
        var contentCls = ObjC.objc_getClass("SCShareableContent");
        var sel = ObjC.Sel("getShareableContentExcludingDesktopWindows:onScreenWindowsOnly:completionHandler:");
        var outcome = ObjCAsync.Run(_isa,
            block => ObjC.MsgBoolBoolPtr(contentCls, sel, true, false, block),
            ObjC.objc_retain, _timeout, out var content);
        if (outcome != ObjCAsyncOutcome.Ok)
        {
            _log($"ScreenCaptureKit could not list shareable content ({outcome}); check Screen Recording permission.");
            return false;
        }

        try
        {
            var display = FindDisplay(content);
            if (display == IntPtr.Zero)
            {
                _log($"ScreenCaptureKit does not list display {_displayId}.");
                return false;
            }

            var windowsById = new Dictionary<uint, IntPtr>();
            var windows = ObjC.Msg(content, ObjC.Sel("windows"));
            nuint n = windows == IntPtr.Zero ? 0 : ObjC.GetNUInt(windows, ObjC.Sel("count"));
            for (nuint i = 0; i < n; i++)
            {
                var w = ObjC.MsgIndex(windows, ObjC.Sel("objectAtIndex:"), i);
                windowsById[ObjC.GetUInt(w, ObjC.Sel("windowID"))] = w;
            }

            var (resolved, unresolved) = ExclusionResolver.Resolve(wanted, windowsById.Keys);
            LogUnresolved(unresolved);

            var array = ObjC.New(ObjC.objc_getClass("NSMutableArray"));
            IntPtr filter;
            try
            {
                var add = ObjC.Sel("addObject:");
                foreach (var id in resolved) ObjC.Msg(array, add, windowsById[id]);
                filter = ObjC.Msg(ObjC.Msg(ObjC.objc_getClass("SCContentFilter"), ObjC.Sel("alloc")),
                    ObjC.Sel("initWithDisplay:excludingWindows:"), display, array);
            }
            finally { ObjC.objc_release(array); }
            if (filter == IntPtr.Zero)
            {
                _log("ScreenCaptureKit could not build a content filter.");
                return false;
            }

            ReleaseFilter();
            _filter = filter;
            _builtVersion = version;
            _unresolved = unresolved.Count;
            _holdback.Update(_unresolved); // report only; the frame decision stays in EnsureFilter
            _sinceBuilt.Restart();
            return true;
        }
        finally { ObjC.objc_release(content); }
    }

    private IntPtr FindDisplay(IntPtr content)
    {
        var displays = ObjC.Msg(content, ObjC.Sel("displays"));
        if (displays == IntPtr.Zero) return IntPtr.Zero;
        nuint n = ObjC.GetNUInt(displays, ObjC.Sel("count"));
        var seen = new List<uint>();
        for (nuint i = 0; i < n; i++)
        {
            var d = ObjC.MsgIndex(displays, ObjC.Sel("objectAtIndex:"), i);
            uint id = ObjC.GetUInt(d, ObjC.Sel("displayID"));
            if (id == _displayId) return d;
            seen.Add(id);
        }
        _log($"ScreenCaptureKit listed {n} display(s): [{string.Join(",", seen)}].");
        return IntPtr.Zero;
    }

    private void LogUnresolved(List<long> unresolved)
    {
        string key = string.Join(",", unresolved);
        if (key == _lastUnresolvedLog) return;
        _lastUnresolvedLog = key;
        if (unresolved.Count > 0)
            _log($"ScreenCaptureKit could not resolve {unresolved.Count} exclusion window(s) ({key}): withholding frames until the overlay window can be excluded.");
    }

    private void EnsureConfig(int w, int h)
    {
        if (_config != IntPtr.Zero && _configW == w && _configH == h) return;
        if (_config != IntPtr.Zero) { ObjC.objc_release(_config); _config = IntPtr.Zero; }
        var c = ObjC.New(ObjC.objc_getClass("SCStreamConfiguration"));
        ObjC.SetNUInt(c, ObjC.Sel("setWidth:"), (nuint)w);   // logical size: matches the CoreGraphics path's convention
        ObjC.SetNUInt(c, ObjC.Sel("setHeight:"), (nuint)h);
        ObjC.SetBool(c, ObjC.Sel("setShowsCursor:"), false);  // the CoreGraphics path never drew the cursor either
        ObjC.SetUInt(c, ObjC.Sel("setPixelFormat:"), PixelFormatBgra);
        _config = c; _configW = w; _configH = h;
    }

    private void ReleaseFilter()
    {
        if (_filter != IntPtr.Zero) { ObjC.objc_release(_filter); _filter = IntPtr.Zero; }
        _builtVersion = -1;
        _sinceBuilt.Reset();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            ReleaseFilter();
            if (_config != IntPtr.Zero) { ObjC.objc_release(_config); _config = IntPtr.Zero; }
        }
    }

    [DllImport(MacScreenCapture.CG)] private static extern IntPtr CGImageRetain(IntPtr image);
}

/// <summary>The original grab: <c>CGDisplayCreateImage</c>. Cannot exclude windows, so it is only the fallback.</summary>
[SupportedOSPlatform("osx")]
internal sealed class CoreGraphicsImageSource : IDisplayImageSource
{
    private readonly uint _displayId;
    public CoreGraphicsImageSource(uint displayId) => _displayId = displayId;
    public string Name => "CoreGraphics";
    public bool ExcludesOverlay => false;
    public IntPtr Grab(int logicalWidth, int logicalHeight) => MacScreenCapture.CGDisplayCreateImage(_displayId);
    public void Dispose() { }
}
