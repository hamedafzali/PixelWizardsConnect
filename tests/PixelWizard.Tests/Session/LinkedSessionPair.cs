using System;
using System.Threading.Tasks;
using PixelWizard.Protocol;
using PixelWizard.Session;

namespace PixelWizard.Tests.Session;

/// <summary>
/// A real <see cref="HostSession"/> and <see cref="ViewerSession"/> joined by two in-memory transports, with the
/// full Hello / Handshake / approval sequence already played out. Messages sent by one side are delivered to the
/// other synchronously, so a test can assert both timelines straight after an action.
/// </summary>
public sealed class LinkedSessionPair
{
    public FakeSessionTransport HostTransport { get; } = new() { IsConnected = true };
    public FakeSessionTransport ViewerTransport { get; } = new() { IsConnected = true };
    public HostSession Host { get; private set; } = null!;
    public ViewerSession Viewer { get; private set; } = null!;

    public static HelloMessage Hello(PeerFeatures f) => new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1, Features = f
    };

    public static async Task<LinkedSessionPair> CreateAsync(PeerFeatures hostFeatures, PeerFeatures viewerFeatures, bool approve = true,
        Func<LinkedSessionPair, HostSession>? hostFactory = null)
    {
        var p = new LinkedSessionPair();
        p.Host = hostFactory?.Invoke(p) ?? new HostSession(p.HostTransport, Hello(hostFeatures));
        p.Viewer = new ViewerSession(() => p.ViewerTransport, Hello(viewerFeatures));
        p.HostTransport.OnSend = m => p.ViewerTransport.RaiseMessageReceived(m);
        p.ViewerTransport.OnSend = m => p.HostTransport.RaiseMessageReceived(m);
        p.HostTransport.RaiseConnected();
        p.ViewerTransport.RaiseConnected();
        if (approve) await p.Host.ResolveConsentAsync(_ => Task.FromResult(true), "viewer");
        return p;
    }
}
