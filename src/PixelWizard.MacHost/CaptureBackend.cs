using System;
using System.Collections.Generic;
using System.Linq;

namespace PixelWizard.MacHost;

/// <summary>Grabs the display as a CGImage. The caller releases the returned image with CGImageRelease.</summary>
internal interface IDisplayImageSource : IDisposable
{
    /// <summary>Short name for logs, for example "ScreenCaptureKit".</summary>
    string Name { get; }

    /// <summary>True when this source leaves the registered overlay and badge windows out of the image.</summary>
    bool ExcludesOverlay { get; }

    /// <summary>Returns a retained CGImageRef of the display at the given logical size, or zero when no frame is available.</summary>
    IntPtr Grab(int logicalWidth, int logicalHeight);
}

/// <summary>What the probe found about ScreenCaptureKit on this machine.</summary>
public enum ScreenCaptureKitSupport
{
    Available,
    NotMacOS,
    OsTooOld,
    FrameworkMissing,
    SelectorMissing,
    DisabledByEnvironment,
}

internal sealed record CaptureBackendChoice(IDisplayImageSource Source, bool OverlayExclusionActive, string Message);

internal static class CaptureBackendSelector
{
    /// <summary>Environment variable that forces the legacy CoreGraphics path (diagnostics only; overlay exclusion is then off).</summary>
    public const string DisableEnvironmentVariable = "PIXELWIZARD_MAC_CAPTURE_LEGACY";

    /// <summary>
    /// Picks ScreenCaptureKit when the probe says it is available, otherwise the CoreGraphics fallback. The
    /// message always states whether overlay exclusion is active, so the session never silently claims it.
    /// </summary>
    public static CaptureBackendChoice Select(Func<ScreenCaptureKitSupport> probe,
        Func<IDisplayImageSource> makeScreenCaptureKit, Func<IDisplayImageSource> makeCoreGraphics)
    {
        ScreenCaptureKitSupport support;
        try { support = probe(); }
        catch (Exception ex) { return Fallback($"probe failed ({ex.GetType().Name})"); }

        if (support != ScreenCaptureKitSupport.Available) return Fallback(Describe(support));

        try
        {
            var sck = makeScreenCaptureKit();
            return new CaptureBackendChoice(sck, true,
                "Screen capture uses ScreenCaptureKit; the annotation overlay and viewing badge are excluded from the video.");
        }
        catch (Exception ex)
        {
            return Fallback($"ScreenCaptureKit could not be set up ({ex.GetType().Name})");
        }

        CaptureBackendChoice Fallback(string why) => new(makeCoreGraphics(), false,
            $"Overlay exclusion is NOT active: {why}. Screen capture uses the legacy CoreGraphics path, so host annotations could appear in the shared video.");
    }

    private static string Describe(ScreenCaptureKitSupport s) => s switch
    {
        ScreenCaptureKitSupport.NotMacOS => "not running on macOS",
        ScreenCaptureKitSupport.OsTooOld => "ScreenCaptureKit screenshots need macOS 14 or newer",
        ScreenCaptureKitSupport.FrameworkMissing => "the ScreenCaptureKit framework could not be loaded",
        ScreenCaptureKitSupport.SelectorMissing => "the required ScreenCaptureKit methods are missing on this system",
        ScreenCaptureKitSupport.DisabledByEnvironment => $"disabled by {DisableEnvironmentVariable}",
        _ => "ScreenCaptureKit is unavailable",
    };
}

/// <summary>Splits the wanted exclusion window numbers into those the system knows about and those it does not. Fails closed: see <see cref="CanProduceFrame"/>.</summary>
internal static class ExclusionResolver
{
    /// <summary>
    /// The overlay must never be burned into the stream, so a frame is produced only when every registered
    /// exclusion window was resolved. Any unresolved window means no frame until a retry resolves it.
    /// </summary>
    public static bool CanProduceFrame(int unresolvedCount) => unresolvedCount == 0;

    /// <summary>
    /// The single decision every return path of the filter refresh goes through: a frame is allowed only when
    /// a filter exists afterwards and every registered exclusion window was resolved. A successful rebuild that
    /// left windows unresolved therefore still yields no frame.
    /// </summary>
    public static bool MayProduceFrame(bool haveFilterAfterwards, int unresolvedCount) =>
        haveFilterAfterwards && CanProduceFrame(unresolvedCount);

    public static (List<uint> Resolved, List<long> Unresolved) Resolve(IReadOnlyCollection<long> wanted, IEnumerable<uint> available)
    {
        var have = new HashSet<uint>(available);
        var resolved = new List<uint>();
        var unresolved = new List<long>();
        foreach (var w in wanted.Distinct())
        {
            if (w > 0 && w <= uint.MaxValue && have.Contains((uint)w)) resolved.Add((uint)w);
            else unresolved.Add(w);
        }
        return (resolved, unresolved);
    }
}

/// <summary>Decides when the cached shareable content and content filter must be rebuilt. While a registered window is unresolved frames are withheld, so the 1 s retry bounds how long a just-created window blanks the video.</summary>
internal static class FilterRefreshPolicy
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan UnresolvedRetry = TimeSpan.FromSeconds(1);

    public static bool NeedsRefresh(bool haveFilter, int cachedVersion, int currentVersion,
        TimeSpan sinceBuilt, int unresolvedCount, TimeSpan sinceLastAttempt)
    {
        if (!haveFilter) return sinceLastAttempt >= TimeSpan.FromMilliseconds(250);
        if (cachedVersion != currentVersion) return true;   // an overlay or badge appeared or went away
        if (sinceBuilt >= MaxAge) return true;               // windows come and go; keep the list fresh
        if (unresolvedCount > 0 && sinceLastAttempt >= UnresolvedRetry) return true; // a registered window not seen yet
        return false;
    }
}
