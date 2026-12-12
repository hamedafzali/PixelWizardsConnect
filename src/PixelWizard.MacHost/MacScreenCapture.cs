using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SkiaSharp;
using PixelWizard.Core;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using PixelWizard.Media;
using PixelWizard.Protocol;

namespace PixelWizard.MacHost;

[SupportedOSPlatform("osx")]
public sealed class MacScreenCapture : IScreenCapture, IRawScreenCapture, ICaptureExclusionStatus, ICaptureHoldbackStatus
{
    private readonly HoldbackTracker _holdback = new();
    private readonly SkiaScreenChangeDetector _detector = new();
    private readonly TimeSpan _fullRefreshInterval;
    private DateTime _lastFull = DateTime.MinValue;
    private readonly uint _displayId;

    private readonly ICaptureExclusions _exclusions;
    private readonly Action<string> _log;
    private readonly Func<CaptureBackendChoice>? _backendOverride;
    private readonly object _backendGate = new();
    private CaptureBackendChoice? _backend;

    /// <param name="exclusions">Windows to leave out of the video (overlay, viewing badge). Defaults to the process-wide registry.</param>
    /// <param name="log">Receives the one-time backend message and capture problems. Defaults to stderr.</param>
    public MacScreenCapture(TimeSpan? fullRefreshInterval = null, uint displayId = 0,
        ICaptureExclusions? exclusions = null, Action<string>? log = null)
        : this(fullRefreshInterval, displayId, exclusions, log, null) { }

    // Test seam: the backend choice can be injected (availability probe, fake sources).
    internal MacScreenCapture(TimeSpan? fullRefreshInterval, uint displayId, ICaptureExclusions? exclusions,
        Action<string>? log, Func<CaptureBackendChoice>? backendOverride)
    {
        _exclusions = exclusions ?? CaptureExclusionRegistry.Shared;
        _log = log ?? (m => Console.Error.WriteLine("[MacScreenCapture] " + m));
        _backendOverride = backendOverride;
        _fullRefreshInterval = fullRefreshInterval ?? TimeSpan.FromSeconds(10);
        _displayId = displayId == 0 ? CGMainDisplayID() : displayId;

        // Request Screen Recording permission (macOS 10.15+).
        if (!CGPreflightScreenCaptureAccess())
        {
            CGRequestScreenCaptureAccess();
            // Also open the panel so the user knows where to grant permission.
            Process.Start(new ProcessStartInfo("open",
                "x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture")
            { UseShellExecute = false });
        }
    }

    /// <summary>
    /// True when the capture leaves the host annotation overlay and viewing badge out of the video
    /// (ScreenCaptureKit). False means the legacy CoreGraphics fallback is in use and annotations could be
    /// captured; <see cref="OverlayExclusionStatus"/> says why. The backend is chosen on first use, not at construction.
    /// </summary>
    public bool OverlayExclusionActive => Backend.OverlayExclusionActive;

    /// <summary>Human-readable backend and exclusion status, suitable for a log or the session timeline.</summary>
    public string OverlayExclusionStatus => Backend.Message;

    /// <summary>True while ScreenCaptureKit withholds frames because an exclusion window is unresolved. Always false on the CoreGraphics fallback, which never withholds.</summary>
    public bool IsWithholdingFrames => _holdback.IsWithholdingFrames;

    /// <summary>Unresolved exclusion windows as of the last filter build (zero on the fallback).</summary>
    public int UnresolvedExclusionCount => _holdback.UnresolvedExclusionCount;

    /// <summary>Raised only on a change of <see cref="IsWithholdingFrames"/>, on the capture thread.</summary>
    public event Action<bool>? WithholdingChanged
    {
        add => _holdback.WithholdingChanged += value;
        remove => _holdback.WithholdingChanged -= value;
    }

    private CaptureBackendChoice Backend
    {
        get
        {
            lock (_backendGate)
            {
                if (_backend != null) return _backend;
                _backend = _backendOverride != null
                    ? _backendOverride()
                    : CaptureBackendSelector.Select(ScreenCaptureKitProbe.Probe,
                        () => new ScreenCaptureKitImageSource(_displayId, _exclusions, _log, holdback: _holdback),
                        () => new CoreGraphicsImageSource(_displayId));
                _log(_backend.Message);
                return _backend;
            }
        }
    }

    public (int Width, int Height) Resolution
    {
        get
        {
            var bounds = CGDisplayBounds(_displayId);
            return ((int)bounds.Size.Width, (int)bounds.Size.Height);
        }
    }

    public List<ScreenDelta> Capture(bool forceFullFrame, long jpegQuality)
    {
        bool force = forceFullFrame || (DateTime.UtcNow - _lastFull) >= _fullRefreshInterval;

        var logical = CGDisplayBounds(_displayId);
        var cgImage = Backend.Source.Grab((int)logical.Size.Width, (int)logical.Size.Height);
        if (cgImage == IntPtr.Zero) return new List<ScreenDelta>();

        try
        {
            // CGDisplayBounds returns logical (point) size; CGDisplayCreateImage returns
            // physical pixels. On a 2× Retina display they differ by the backing scale factor.
            // Scale the bitmap down to logical size so the viewer sees the correct dimensions.
            var bounds   = CGDisplayBounds(_displayId);
            int logicalW = (int)bounds.Size.Width;
            int logicalH = (int)bounds.Size.Height;

            using var bitmap = CGImageToSKBitmap(cgImage, logicalW, logicalH);
            if (bitmap == null) return new List<ScreenDelta>();

            var deltas = _detector.DetectChanges(bitmap, force, jpegQuality);
            if (force) _lastFull = DateTime.UtcNow;
            return deltas;
        }
        finally
        {
            CGImageRelease(cgImage);
        }
    }

    private static unsafe SKBitmap? CGImageToSKBitmap(IntPtr cgImage, int logicalWidth, int logicalHeight)
    {
        int physW = (int)CGImageGetWidth(cgImage);
        int physH = (int)CGImageGetHeight(cgImage);
        int bpr   = (int)CGImageGetBytesPerRow(cgImage);

        var provider = CGImageGetDataProvider(cgImage);
        var cfData   = CGDataProviderCopyData(provider);
        if (cfData == IntPtr.Zero) return null;

        try
        {
            byte* src = (byte*)CFDataGetBytePtr(cfData);

            // macOS CGDisplayCreateImage returns kCGBitmapByteOrder32Host | kCGImageAlphaPremultipliedFirst
            // which on little-endian Intel/Apple Silicon is BGRA in memory.
            var info = new SKImageInfo(physW, physH, SKColorType.Bgra8888, SKAlphaType.Premul);
            var raw  = new SKBitmap(info);
            byte* dst = (byte*)raw.GetPixels();

            for (int row = 0; row < physH; row++)
                Buffer.MemoryCopy(src + row * bpr, dst + row * physW * 4, physW * 4, physW * 4);

            // Scale down to logical resolution when the display is HiDPI/Retina.
            if (physW == logicalWidth && physH == logicalHeight)
                return raw;

            var scaled = raw.Resize(
                new SKImageInfo(logicalWidth, logicalHeight, SKColorType.Bgra8888, SKAlphaType.Premul),
                SKFilterQuality.Medium);
            raw.Dispose();
            return scaled;
        }
        finally
        {
            CFRelease(cfData);
        }
    }

    /// <summary>True when this process may capture the screen (no prompt, no side effects).</summary>
    public static bool HasScreenCaptureAccess() => CGPreflightScreenCaptureAccess();

    public string DisplayId => _displayId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Same display grab (ScreenCaptureKit, or CoreGraphics as the fallback) and logical-size convention as the JPEG path (so, like it,
    /// no cursor). Size is the logical display size cropped to even; on a Retina display the
    /// physical pixels are scaled straight into the pooled frame buffer (no intermediate bitmap).
    /// </summary>
    public unsafe RawFrame? CaptureRaw()
    {
        var bounds = CGDisplayBounds(_displayId);
        int w = RawFrame.EvenFloor((int)bounds.Size.Width);
        int h = RawFrame.EvenFloor((int)bounds.Size.Height);
        if (w <= 0 || h <= 0) return null;

        var cgImage = Backend.Source.Grab((int)bounds.Size.Width, (int)bounds.Size.Height);
        if (cgImage == IntPtr.Zero) return null;
        try
        {
            int physW = (int)CGImageGetWidth(cgImage);
            int physH = (int)CGImageGetHeight(cgImage);
            int bpr   = (int)CGImageGetBytesPerRow(cgImage);
            var cfData = CGDataProviderCopyData(CGImageGetDataProvider(cgImage));
            if (cfData == IntPtr.Zero) return null;
            try
            {
                byte* src = (byte*)CFDataGetBytePtr(cfData);
                var frame = RawFrame.Rent(w, h, DisplayId);
                try
                {
                    if (physW >= w && physH >= h && physW == (int)bounds.Size.Width && physH == (int)bounds.Size.Height)
                    {
                        frame.CopyFrom(new ReadOnlySpan<byte>(src, bpr * (physH - 1) + physW * 4), bpr);
                    }
                    else
                    {
                        var srcInfo = new SKImageInfo(physW, physH, SKColorType.Bgra8888, SKAlphaType.Premul);
                        var dstInfo = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                        fixed (byte* dst = frame.Pixels)
                        {
                            using var srcPix = new SKPixmap(srcInfo, (IntPtr)src, bpr);
                            using var dstPix = new SKPixmap(dstInfo, (IntPtr)dst, frame.Stride);
                            if (!srcPix.ScalePixels(dstPix, SKFilterQuality.Medium))
                            {
                                frame.Dispose();
                                return null;
                            }
                        }
                    }
                    return frame;
                }
                catch
                {
                    frame.Dispose();
                    throw;
                }
            }
            finally { CFRelease(cfData); }
        }
        finally { CGImageRelease(cgImage); }
    }

    public void Reset()   => _detector.Reset();
    public void Dispose()
    {
        _detector.Dispose();
        lock (_backendGate) { _backend?.Source.Dispose(); }
    }

    // ── CoreGraphics ─────────────────────────────────────────────────────────

    internal const string CG = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private  const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";

    [DllImport(CG)] internal static extern uint   CGMainDisplayID();
    [DllImport(CG)] internal static extern CGRect CGDisplayBounds(uint displayId);
    [DllImport(CG)] internal static extern IntPtr CGDisplayCreateImage(uint displayId);
    [DllImport(CG)] static extern void    CGImageRelease(IntPtr image);
    [DllImport(CG)] static extern nuint   CGImageGetWidth(IntPtr image);
    [DllImport(CG)] static extern nuint   CGImageGetHeight(IntPtr image);
    [DllImport(CG)] static extern nuint   CGImageGetBytesPerRow(IntPtr image);
    [DllImport(CG)] static extern IntPtr  CGImageGetDataProvider(IntPtr image);
    [DllImport(CG)] static extern IntPtr  CGDataProviderCopyData(IntPtr provider);
    [DllImport(CG)] static extern bool    CGPreflightScreenCaptureAccess();
    [DllImport(CG)] static extern bool    CGRequestScreenCaptureAccess();

    /// <summary>
    /// Populates <paramref name="displayArray"/> with active display IDs.
    /// Pass null/0 to query just the count.
    /// </summary>
    [DllImport(CG)]
    internal static extern int CGGetActiveDisplayList(
        uint maxDisplays,
        [Out] uint[]? displayArray,
        out uint displayCount);

    [DllImport(CG)] internal static extern bool CGDisplayIsMain(uint displayId);

    [DllImport(CF)] static extern nint    CFDataGetLength(IntPtr cfData);
    [DllImport(CF)] static extern IntPtr  CFDataGetBytePtr(IntPtr cfData);
    [DllImport(CF)] static extern void    CFRelease(IntPtr cf);
}

// Minimal CGRect / CGPoint / CGSize structs that match CoreGraphics ABI on 64-bit macOS
[StructLayout(LayoutKind.Sequential)]
internal struct CGPoint { public double X; public double Y; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGSize  { public double Width; public double Height; }

[StructLayout(LayoutKind.Sequential)]
internal struct CGRect  { public CGPoint Origin; public CGSize Size; }
