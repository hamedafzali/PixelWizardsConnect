using System;
using PixelWizard.Core.Media;
using ReactiveUI;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// The Pro Workbench link quality indicator: transport, media path (H.264 or JPEG), round-trip time and a health
/// word, each with an icon, so state never relies on colour alone. Read only; it never affects consent or safety.
/// </summary>
public sealed class LinkQualityIndicatorViewModel : ReactiveObject
{
    private LinkQualitySnapshot _snapshot = LinkQualitySnapshot.Unknown("tcp");

    public LinkQualitySnapshot Snapshot => _snapshot;

    public string TransportText { get; private set; } = "";
    public string PathText { get; private set; } = "";
    public string RttText { get; private set; } = "";
    public string HealthText { get; private set; } = "";
    public string HealthIcon { get; private set; } = "";
    /// <summary>One sentence for screen readers and the tooltip.</summary>
    public string Summary { get; private set; } = "";
    public bool IsDegraded => _snapshot.Health != LinkHealth.Good;

    public LinkQualityIndicatorViewModel() => Render();

    /// <summary>Shows a snapshot. This is the single entry point for the session's own quality event.</summary>
    public void Apply(LinkQualitySnapshot snapshot)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        Render();
        this.RaisePropertyChanged(string.Empty);
    }

    /// <summary>
    /// Builds a snapshot from what the viewer knows today: how it connected, whether H.264 is decoding, the last
    /// ping time, and whether frames have stopped arriving.
    /// </summary>
    public void ApplyViewerState(bool viaRouter, bool h264Active, bool framesArriving, int rttMs)
    {
        double? rtt = rttMs >= 0 ? rttMs : null;
        var health = !framesArriving ? LinkHealth.Poor
                   : rtt is null ? LinkHealth.Good
                   : rtt < 150 ? LinkHealth.Good
                   : rtt < 400 ? LinkHealth.Degraded
                   : LinkHealth.Poor;
        Apply(new LinkQualitySnapshot(viaRouter ? "webrtc" : "tcp", h264Active ? MediaPath.H264 : MediaPath.Jpeg,
                                      rtt, null, null, health));
    }

    private void Render()
    {
        var s = _snapshot;
        TransportText = s.Transport switch { "webrtc" => "WebRTC", "websocket" => "WebSocket", "tcp" => "TCP", var t => t.ToUpperInvariant() };
        PathText = s.Path switch { MediaPath.H264 => "H.264", MediaPath.Jpeg => "JPEG", _ => "No video yet" };
        RttText = s.RttMs is { } r ? $"{r:0} ms" : "RTT —";
        (HealthIcon, HealthText) = s.Health switch
        {
            LinkHealth.Good => ("●", "Good"),
            LinkHealth.Degraded => ("▲", "Degraded"),
            LinkHealth.Poor => ("✕", "Poor"),
            _ => ("↻", "Reconnecting"),
        };
        Summary = $"Link {HealthText}: {TransportText}, {PathText}, {(s.RttMs is { } v ? $"round trip {v:0} milliseconds" : "round trip not measured")}";
    }
}
