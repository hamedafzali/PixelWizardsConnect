using PixelWizard.Protocol;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>
/// Builds the Hello each role advertises. The host advertises the Phase 5 collaboration bits; the desktop viewer has no
/// annotation UI yet, so it advertises none of those. Both advertise AiCopilot (Phase 6): that only says the UI exists.
/// The host still sends nothing to an AI unless its user grants consent for the session, and the viewer sends nothing
/// until the expert enables the copilot.
/// </summary>
public static class HelloFactory
{
    public const PeerFeatures HostFeatures = PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
    public const PeerFeatures ViewerFeatures = PeerFeatures.AiCopilot;

    // H.264 is advertised only when FFmpeg loaded and the encoder (host) / decoder (viewer) opened.
    // Whether it is used also needs the peer to advertise it and the transport to be WebRTC.
    public static HelloMessage Host(bool h264) => Build(h264, HostFeatures);

    public static HelloMessage Viewer(bool h264) => Build(h264, ViewerFeatures);

    private static HelloMessage Build(bool h264, PeerFeatures features) => new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = h264 ? SupportedCodecs.Jpeg | SupportedCodecs.H264 : SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1,
        Features = features
    };
}
