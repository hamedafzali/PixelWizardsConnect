using PixelWizard.Protocol;

namespace PixelWizard.AvaloniaClient.Services;

/// <summary>Builds the Hello each role advertises. The host advertises the Phase 5 collaboration bits; the desktop viewer has no annotation UI yet, so it advertises none.</summary>
public static class HelloFactory
{
    public const PeerFeatures HostFeatures = PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks;

    // H.264 is advertised only when FFmpeg loaded and the encoder (host) / decoder (viewer) opened.
    // Whether it is used also needs the peer to advertise it and the transport to be WebRTC.
    public static HelloMessage Host(bool h264) => Build(h264, HostFeatures);

    public static HelloMessage Viewer(bool h264) => Build(h264, PeerFeatures.None);

    private static HelloMessage Build(bool h264, PeerFeatures features) => new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = h264 ? SupportedCodecs.Jpeg | SupportedCodecs.H264 : SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1,
        Features = features
    };
}
