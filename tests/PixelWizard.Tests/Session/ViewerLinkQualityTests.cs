using System;
using System.Collections.Generic;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

/// <summary>P7.1: the viewer's display-only link snapshot (no rung, no adaptation, no safety decisions).</summary>
public class ViewerLinkQualityTests
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg | SupportedCodecs.H264, MaxConcurrentStreams = 1
    };

    private sealed class VideoTransport : FakeSessionTransport, IVideoTrackTransport
    {
        public bool VideoTrackNegotiated => true;
        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits) { }
        public event Action<byte[], uint>? VideoAccessUnitReceived;
        public void RaiseAccessUnit() => VideoAccessUnitReceived?.Invoke(new byte[] { 0, 0, 0, 1 }, 0);
        public void RequestKeyframe() { }
        public event Action? KeyframeRequested { add { } remove { } }
    }

    [Fact]
    public void StartsUnknownWithTheTransportName_AndNeverHasARung()
    {
        var tcp = new FakeSessionTransport();
        var s = new ViewerSession(() => tcp, Hello);
        Assert.Equal("tcp", s.LinkQuality.Transport);
        Assert.Equal(MediaPath.None, s.LinkQuality.Path);
        Assert.Null(s.LinkQuality.Rung);
        Assert.Null(s.LinkQuality.RttMs);

        var rtc = new VideoTransport();
        Assert.Equal("webrtc", new ViewerSession(() => rtc, Hello).LinkQuality.Transport);
    }

    [Fact]
    public void ReceivingH264AccessUnits_ShowsTheH264Path_AndDisconnectResetsIt()
    {
        var t = new VideoTransport();
        var s = new ViewerSession(() => t, Hello);
        var seen = new List<LinkQualitySnapshot>();
        s.LinkQualityChanged += seen.Add;

        t.RaiseAccessUnit();
        t.RaiseAccessUnit();

        Assert.Equal(MediaPath.H264, s.LinkQuality.Path);
        Assert.Single(seen); // a change event only when something changed
        Assert.Null(s.LinkQuality.Rung);

        t.RaiseDisconnected();
        Assert.Equal(MediaPath.None, s.LinkQuality.Path);
        Assert.Equal(2, seen.Count);
    }
}
