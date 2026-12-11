namespace PixelWizard.Core.Media;

/// <summary>Which media path a session is using right now.</summary>
public enum MediaPath { None, H264, Jpeg }

/// <summary>Coarse link health for indicators: Good, Degraded (the ladder stepped down), Poor (lowest rung or very bad), Reconnecting.</summary>
public enum LinkHealth { Good, Degraded, Poor, Reconnecting }

/// <summary>
/// A read-only snapshot of the media link for the Pro Workbench quality indicator and the timeline (Phase 7).
/// Produced by the session; never used to make a consent or safety decision.
/// </summary>
/// <param name="Transport">"webrtc", "tcp" or "websocket".</param>
/// <param name="Path">The media path in use.</param>
/// <param name="RttMs">Latest round-trip time (Ping/Pong or RTCP), or null when not measured yet.</param>
/// <param name="LossFraction">Latest RTCP loss fraction 0..1, or null when unknown (always null on media-jpeg).</param>
/// <param name="Rung">The quality rung in use, or null when the session does not adapt (for example a viewer that only receives).</param>
/// <param name="Health">The coarse state for the indicator.</param>
public sealed record LinkQualitySnapshot(string Transport, MediaPath Path, double? RttMs, double? LossFraction, QualityRung? Rung, LinkHealth Health)
{
    public static LinkQualitySnapshot Unknown(string transport) => new(transport, MediaPath.None, null, null, null, LinkHealth.Good);
}
