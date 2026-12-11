using System;
using System.Collections.Generic;
using System.Threading;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using PixelWizard.Media;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.Tests.Media;

public class CaptureLoopAdaptiveTests
{
    private sealed class FakeCapture : IScreenCapture
    {
        public int Resets, Captures;
        public List<ScreenDelta> Capture(bool forceFullFrame, long jpegQuality) { Interlocked.Increment(ref Captures); return new(); }
        public void Reset() => Interlocked.Increment(ref Resets);
        public (int Width, int Height) Resolution => (100, 100);
        public void Dispose() { }
    }

    private static bool WaitFor(Func<bool> c) { for (int i = 0; i < 200 && !c(); i++) Thread.Sleep(10); return c(); }

    [Fact]
    public void NeedsFullFrame_ResetsTheCaptureOnceBeforeTheNextFrame()
    {
        var cap = new FakeCapture();
        int asked = 0;
        using var loop = new CaptureLoop(cap, () => StreamingSettings.HighQuality, () => true)
        {
            NeedsFullFrame = () => Interlocked.Exchange(ref asked, 1) == 0
        };
        loop.Start();
        Assert.True(WaitFor(() => cap.Captures >= 3));
        Assert.Equal(1, cap.Resets);
    }

    [Fact]
    public void FollowSettingsInterval_AppliesANewFrameRateWithoutRestarting()
    {
        var cap = new FakeCapture();
        var settings = StreamingSettings.HighQuality;
        using var loop = new CaptureLoop(cap, () => settings, () => true) { FollowSettingsInterval = true };
        loop.Start();
        Assert.True(WaitFor(() => cap.Captures >= 1));
        settings = settings with { Fps = 1 };
        int before = cap.Captures;
        Assert.True(WaitFor(() => cap.Captures > before)); // the tick that picks up the new interval
        int after = cap.Captures;
        Thread.Sleep(400);
        Assert.True(cap.Captures - after <= 1); // now ~1 fps instead of ~8
    }
}
