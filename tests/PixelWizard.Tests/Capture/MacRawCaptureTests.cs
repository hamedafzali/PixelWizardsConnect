using System.Linq;
using PixelWizard.Core.Interfaces;
using PixelWizard.MacHost;
using System.Runtime.Versioning;
using Xunit;

namespace PixelWizard.Tests.Capture;

/// <summary>
/// Real CoreGraphics capture of the main display. Skips off macOS, and on macOS when the process
/// has no Screen Recording permission (CI runners typically do not) or no display. The permission
/// check is a side-effect-free preflight, run before constructing the capture, because the
/// MacScreenCapture constructor would otherwise prompt and open System Settings.
/// </summary>
[SupportedOSPlatform("osx")]
public class MacRawCaptureTests
{
    /// <summary>
    /// Called when a capture that registered no exclusions returned no frame. Two different situations:
    /// a fail-closed holdback (a real failure: nothing was registered, so nothing may be unresolved) versus an
    /// environment that cannot capture at all (no display or no effective permission: a specific skip).
    /// </summary>
    private static void ExplainNoFrame(MacScreenCapture cap, IReadOnlyCollection<string> log)
    {
        string[] snapshot;
        lock (log) snapshot = log.ToArray();
        if (cap.IsWithholdingFrames)
            Assert.Fail($"The capture withheld its frame (fail closed) although this test registered no exclusion windows: " +
                        $"{cap.UnresolvedExclusionCount} unresolved exclusion window(s). Log: {string.Join(" | ", snapshot)}");

        if (snapshot.Any(m => m.Contains("listed 0 display")))
            Skip.If(true, "ScreenCaptureKit lists no displays: headless session or no effective Screen Recording permission.");
        if (snapshot.Any(m => m.Contains("could not list shareable content")))
            Skip.If(true, "ScreenCaptureKit could not list shareable content: no effective Screen Recording permission.");
        if (!cap.OverlayExclusionActive)
            Skip.If(true, "The legacy CoreGraphics fallback returned no frame (no display or no permission); nothing was withheld.");

        Assert.Fail("The capture returned no frame, it is not withholding, and the log does not explain why. Log: " +
                    string.Join(" | ", snapshot));
    }

    private static MacScreenCapture NewCapture(List<string> log) =>
        // A fresh, empty registry: the parameterless constructor uses CaptureExclusionRegistry.Shared, which other
        // tests (or the host app) may have registered windows in, and that would legitimately withhold frames.
        new(null, 0, new CaptureExclusionRegistry(), m => { lock (log) log.Add(m); });

    private static void RequireCapturableDisplay()
    {
        Skip.IfNot(OperatingSystem.IsMacOS(), "CoreGraphics capture only runs on macOS.");
        Skip.IfNot(MacScreenCapture.HasScreenCaptureAccess(),
            "This process has no Screen Recording permission (CGPreflightScreenCaptureAccess is false).");
        // The preflight can say yes in a headless or unattributed session that still cannot grab a frame.
        var log = new List<string>();
        using var probe = NewCapture(log);
        using var first = ((IRawScreenCapture)probe).CaptureRaw();
        if (first == null) ExplainNoFrame(probe, log);
    }

    [SkippableFact]
    public void CaptureRaw_ReturnsEvenSizedBgraFrameOfTheMainDisplay()
    {
        RequireCapturableDisplay();
        var log = new List<string>();
        using var cap = NewCapture(log);
        var (rw, rh) = cap.Resolution;
        Skip.If(rw <= 1 || rh <= 1, "No display attached.");

        IRawScreenCapture raw = cap;
        using var frame = raw.CaptureRaw();
        if (frame == null) ExplainNoFrame(cap, log);
        Assert.NotNull(frame);
        Assert.Equal(raw.DisplayId, frame!.DisplayId);
        Assert.Equal(rw & ~1, frame.Width);
        Assert.Equal(rh & ~1, frame.Height);
        Assert.Equal(0, frame.Width % 2);
        Assert.Equal(0, frame.Height % 2);
        Assert.True(frame.Stride >= frame.Width * 4);
        Assert.Equal(frame.Stride * frame.Height, frame.Pixels.Length);
        // A real desktop is never uniformly one value; also catches an all-zero (unwritten) buffer.
        var px = frame.Pixels;
        bool varied = false;
        for (int i = 4; i < px.Length && !varied; i += 4 * 97)
            varied = px[i] != px[0] || px[i + 1] != px[1] || px[i + 2] != px[2];
        Assert.True(varied, "Captured frame is uniform.");
    }

    [SkippableFact]
    public void CaptureRaw_RepeatedCaptures_Work()
    {
        RequireCapturableDisplay();
        var log = new List<string>();
        using var cap = NewCapture(log);
        Skip.If(cap.Resolution.Width <= 1, "No display attached.");
        for (int i = 0; i < 3; i++)
        {
            using var f = ((IRawScreenCapture)cap).CaptureRaw();
            if (f == null) ExplainNoFrame(cap, log);
            Assert.NotNull(f);
        }
        Assert.False(cap.IsWithholdingFrames);
    }

    [SkippableFact]
    public void ScreenCaptureKit_IsUsedOnMacOS14Plus_AndWithholdsFramesWhileAnExclusionIsUnresolved()
    {
        RequireCapturableDisplay();
        Skip.IfNot(OperatingSystem.IsMacOSVersionAtLeast(14), "ScreenCaptureKit screenshots need macOS 14+.");
        var exclusions = new CaptureExclusionRegistry();
        var bogus = new object();
        exclusions.Register(bogus, 2_000_000_000); // no such window: fail closed
        var log = new List<string>();
        using var cap = new MacScreenCapture(null, 0, exclusions, log.Add);
        Skip.If(cap.Resolution.Width <= 1, "No display attached.");

        Assert.True(cap.OverlayExclusionActive, cap.OverlayExclusionStatus);
        using (var withheld = ((IRawScreenCapture)cap).CaptureRaw())
        {
            Skip.If(log.Exists(m => m.Contains("listed 0 display")),
                "ScreenCaptureKit lists no displays: this process has no real Screen Recording permission.");
            Assert.Null(withheld);
            Assert.Contains(log, m => m.Contains("withholding frames"));
        }

        exclusions.Unregister(bogus);
        using var frame = ((IRawScreenCapture)cap).CaptureRaw();
        Assert.NotNull(frame);
        Assert.Equal(cap.Resolution.Width & ~1, frame!.Width);
    }
}
