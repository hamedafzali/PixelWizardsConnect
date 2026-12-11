using System;

namespace PixelWizard.Core.Interfaces
{
    /// <summary>
    /// What a transport measured about the media link since the previous <see cref="ILinkTelemetry.TakeMeasurement"/>.
    /// Unknown values are null. Display and adaptation input only: it never decides consent or ends a session.
    /// </summary>
    /// <param name="RttMs">Round-trip time in milliseconds (RTCP receiver report), or null when unknown.</param>
    /// <param name="LossFraction">Fraction of packets lost in the latest report, 0..1, or null when unknown.</param>
    /// <param name="Backpressured">True when a media send queue exceeded its high-water mark since the previous call.</param>
    public readonly record struct LinkMeasurement(double? RttMs, double? LossFraction, bool Backpressured);

    /// <summary>
    /// Optional capability of a transport (or a test fake) that can report link health to the session's quality
    /// ladder. A transport without it simply never adapts.
    /// </summary>
    public interface ILinkTelemetry
    {
        /// <summary>"webrtc", "tcp" or "websocket".</summary>
        string TransportName { get; }

        /// <summary>
        /// Returns what was observed since the previous call and starts a new interval (the backpressure latch resets).
        /// Called about once a second, from one thread.
        /// </summary>
        LinkMeasurement TakeMeasurement();
    }
}
