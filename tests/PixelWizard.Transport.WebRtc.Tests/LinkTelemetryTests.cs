using PixelWizard.Core.Interfaces;
using Xunit;

namespace PixelWizard.Transport.WebRtc.Tests;

/// <summary>P7.1: RTT and loss from RTCP reception reports. No connection needed.</summary>
public class LinkTelemetryTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Rtt_IsNowMinusLsrMinusDlsr()
    {
        uint now = RtcpRtt.ToCompactNtp(Now);
        uint lsr = now - 65536 / 2;          // the sender report was sent 500 ms ago
        uint dlsr = 65536 / 5;               // the receiver held it for 200 ms
        Assert.Equal(300, RtcpRtt.Compute(now, lsr, dlsr)!.Value, 0.5);
    }

    [Fact]
    public void Rtt_IsUnknownWithoutASenderReportOrWithNonsense()
    {
        uint now = RtcpRtt.ToCompactNtp(Now);
        Assert.Null(RtcpRtt.Compute(now, 0, 0));
        Assert.Null(RtcpRtt.Compute(now, now + 1000, 0)); // from the future: wraps far above a minute
    }

    [Fact]
    public void TakeMeasurement_ReportsLossAndRttFromTheLatestReport()
    {
        var t = new WebRtcTransport();
        ILinkTelemetry telemetry = t;
        Assert.Equal("webrtc", telemetry.TransportName);
        Assert.Equal(new LinkMeasurement(null, null, false), telemetry.TakeMeasurement());

        uint now = RtcpRtt.ToCompactNtp(DateTime.UtcNow);
        t.RecordReport(fractionLost: 64, lastSr: now - 65536 / 4, delaySinceLastSr: 0, DateTime.UtcNow);

        var m = telemetry.TakeMeasurement();
        Assert.Equal(0.25, m.LossFraction!.Value, 3);
        Assert.InRange(m.RttMs!.Value, 200, 400);
        Assert.False(m.Backpressured);
    }
}
