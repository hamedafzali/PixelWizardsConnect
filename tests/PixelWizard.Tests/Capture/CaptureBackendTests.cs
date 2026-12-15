using System.Runtime.InteropServices;
using PixelWizard.MacHost;
using Xunit;

namespace PixelWizard.Tests.Capture;

public unsafe class CaptureBackendTests
{
    private sealed class FakeSource : IDisplayImageSource
    {
        public FakeSource(string name, bool excludes) { Name = name; ExcludesOverlay = excludes; }
        public string Name { get; }
        public bool ExcludesOverlay { get; }
        public IntPtr Grab(int w, int h) => IntPtr.Zero;
        public void Dispose() { }
    }

    private static CaptureBackendChoice Select(Func<ScreenCaptureKitSupport> probe, Func<IDisplayImageSource>? sck = null) =>
        CaptureBackendSelector.Select(probe, sck ?? (() => new FakeSource("sck", true)), () => new FakeSource("cg", false));

    [Fact]
    public void Available_SelectsScreenCaptureKit_AndClaimsExclusion()
    {
        var c = Select(() => ScreenCaptureKitSupport.Available);
        Assert.Equal("sck", c.Source.Name);
        Assert.True(c.OverlayExclusionActive);
        Assert.Contains("excluded", c.Message);
    }

    [Theory]
    [InlineData(ScreenCaptureKitSupport.OsTooOld, "macOS 14")]
    [InlineData(ScreenCaptureKitSupport.FrameworkMissing, "could not be loaded")]
    [InlineData(ScreenCaptureKitSupport.SelectorMissing, "missing")]
    [InlineData(ScreenCaptureKitSupport.DisabledByEnvironment, CaptureBackendSelector.DisableEnvironmentVariable)]
    [InlineData(ScreenCaptureKitSupport.NotMacOS, "not running on macOS")]
    public void Unavailable_FallsBackToCoreGraphics_AndSaysExclusionIsNotActive(ScreenCaptureKitSupport s, string why)
    {
        var c = Select(() => s);
        Assert.Equal("cg", c.Source.Name);
        Assert.False(c.OverlayExclusionActive);
        Assert.Contains("NOT active", c.Message);
        Assert.Contains(why, c.Message);
    }

    [Fact]
    public void ScreenCaptureKitSetupFailure_FallsBack_NeverClaimsExclusion()
    {
        var c = Select(() => ScreenCaptureKitSupport.Available, () => throw new InvalidOperationException("boom"));
        Assert.Equal("cg", c.Source.Name);
        Assert.False(c.OverlayExclusionActive);
        Assert.Contains("NOT active", c.Message);
    }

    [Fact]
    public void ProbeThrowing_FallsBack()
    {
        var c = Select(() => throw new DllNotFoundException());
        Assert.Equal("cg", c.Source.Name);
        Assert.False(c.OverlayExclusionActive);
    }

    [Fact]
    public void Resolver_SplitsKnownAndUnknownWindows_AndIgnoresDuplicatesAndBadNumbers()
    {
        var (resolved, unresolved) = ExclusionResolver.Resolve(new long[] { 10, 10, 20, 30, -4, 0, 1L << 40 }, new uint[] { 10, 30, 99 });
        Assert.Equal(new uint[] { 10, 30 }, resolved);
        Assert.Equal(new long[] { 20, -4, 0, 1L << 40 }, unresolved);
    }

    [Theory]
    [InlineData(new long[] { 10, 20 }, new uint[] { 10 }, false)]      // unresolved registered window: withhold
    [InlineData(new long[] { 10, 20 }, new uint[] { 10, 20, 5 }, true) ] // once resolved: frames resume
    [InlineData(new long[0], new uint[] { 10 }, true)]                  // empty registry: frames
    public void FailClosed_FramesOnlyWhenEveryRegisteredWindowResolved(long[] wanted, uint[] available, bool frame)
    {
        var (_, unresolved) = ExclusionResolver.Resolve(wanted, available);
        Assert.Equal(frame, ExclusionResolver.CanProduceFrame(unresolved.Count));
    }

    [Fact]
    public void Resolver_EmptyWanted_ResolvesNothing()
    {
        var (resolved, unresolved) = ExclusionResolver.Resolve(Array.Empty<long>(), new uint[] { 1 });
        Assert.Empty(resolved);
        Assert.Empty(unresolved);
    }

    [Theory]
    [InlineData(false, 1, 1, 0, 0, 0, false)]    // no filter, attempted just now: wait
    [InlineData(false, 1, 1, 0, 0, 300, true)]   // no filter, retry window passed
    [InlineData(true, 1, 2, 100, 0, 0, true)]    // exclusion set changed
    [InlineData(true, 1, 1, 100, 0, 0, false)]   // fresh and unchanged
    [InlineData(true, 1, 1, 5000, 0, 0, true)]   // too old
    [InlineData(true, 1, 1, 100, 1, 200, false)] // unresolved but retried recently
    [InlineData(true, 1, 1, 100, 1, 1000, true)] // unresolved, retry due
    public void RefreshPolicy(bool have, int cachedV, int curV, int builtMs, int unresolved, int attemptMs, bool expected) =>
        Assert.Equal(expected, FilterRefreshPolicy.NeedsRefresh(have, cachedV, curV,
            TimeSpan.FromMilliseconds(builtMs), unresolved, TimeSpan.FromMilliseconds(attemptMs)));

    // ---- ObjCAsync: the bounded wait ----

    private static readonly IntPtr Isa = (IntPtr)0x1234;

    private static void Fire(IntPtr block, IntPtr a)
    {
        var fn = (delegate* unmanaged<IntPtr, IntPtr, IntPtr, void>)Marshal.ReadIntPtr(block, ObjCBlock.InvokeOffset);
        fn(block, a, IntPtr.Zero);
    }

    [Fact]
    public void Async_ResultArrivingInTime_IsRetainedAndReturned()
    {
        int retained = 0;
        // A dedicated thread and a generous bound: the thread pool can be starved under a full-suite run.
        // The timeout path is covered by Async_NeverCompleting_* and Async_LateResultAfterTimeout_*.
        var outcome = ObjCAsync.Run(Isa, b => new Thread(() => Fire(b, (IntPtr)7)) { IsBackground = true }.Start(),
            p => { retained++; return p; }, TimeSpan.FromSeconds(30), out var result);
        Assert.Equal(ObjCAsyncOutcome.Ok, outcome);
        Assert.Equal((IntPtr)7, result);
        Assert.Equal(1, retained);
    }

    [Fact]
    public void Async_NeverCompleting_TimesOutPromptly_ReturnsNoFrame()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var outcome = ObjCAsync.Run(Isa, _ => { }, p => p, TimeSpan.FromMilliseconds(100), out var result);
        sw.Stop();
        Assert.Equal(ObjCAsyncOutcome.TimedOut, outcome);
        Assert.Equal(IntPtr.Zero, result);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Async_LateResultAfterTimeout_IsNotRetained()
    {
        int retained = 0; IntPtr captured = default;
        var outcome = ObjCAsync.Run(Isa, b => captured = b, p => { retained++; return p; }, TimeSpan.FromMilliseconds(50), out _);
        Assert.Equal(ObjCAsyncOutcome.TimedOut, outcome);
        Fire(captured, (IntPtr)9); // arrives too late
        Assert.Equal(0, retained);
    }

    [Fact]
    public void Async_ErrorWithNoResult_IsNoResult()
    {
        var outcome = ObjCAsync.Run(Isa, b => Fire(b, IntPtr.Zero), p => p, TimeSpan.FromSeconds(5), out var result);
        Assert.Equal(ObjCAsyncOutcome.NoResult, outcome);
        Assert.Equal(IntPtr.Zero, result);
    }

    [Fact]
    public void Async_StartThrowing_ReportsStartFailed_AndLeavesNothingPending()
    {
        int before = ObjCBlock.PendingCount;
        var outcome = ObjCAsync.Run(Isa, _ => throw new InvalidOperationException(), p => p, TimeSpan.FromSeconds(1), out _);
        Assert.Equal(ObjCAsyncOutcome.StartFailed, outcome);
        Assert.Equal(before, ObjCBlock.PendingCount);
    }
}
