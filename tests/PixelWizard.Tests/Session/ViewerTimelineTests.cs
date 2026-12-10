using System;
using System.Linq;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class ViewerTimelineTests
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    [Fact]
    public void RecordsConnectHelloAckAndDisconnect_WithoutSecret()
    {
        var t = new FakeSessionTransport { IsConnected = true };
        var v = new ViewerSession(() => t, Hello, "VIEWER-SECRET-77");
        t.RaiseConnected();
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.HelloAck, Data = Hello.Serialize() });
        t.RaiseHandlerError(new InvalidOperationException("oops"));
        t.RaiseDisconnected();

        var events = v.Timeline.Snapshot();
        Assert.Equal(new[]
        {
            SessionEventKind.Connected, SessionEventKind.HelloAccepted,
            SessionEventKind.HandlerError, SessionEventKind.Disconnected
        }, events.Select(e => e.Kind).ToArray());
        Assert.DoesNotContain(events, e => e.Message.Contains("VIEWER-SECRET-77")
            || e.Fields.Values.Any(x => x.Contains("VIEWER-SECRET-77")));
    }
}
