using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class HostTimelineTests
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    private static (HostSession s, FakeSessionTransport t) Verified(string secret = "")
    {
        var t = new FakeSessionTransport { IsConnected = true };
        var s = new HostSession(t, Hello, secret);
        t.RaiseConnected();
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = Hello.Serialize() });
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Encoding.UTF8.GetBytes(secret) });
        return (s, t);
    }

    private static SessionEventKind[] Kinds(HostSession s) => s.Timeline.Snapshot().Select(e => e.Kind).ToArray();

    [Fact]
    public async Task ConsentGranted_RecordsFullSequence()
    {
        var (s, _) = Verified();
        Assert.True(await s.ResolveConsentAsync(_ => Task.FromResult(true), "viewer-1"));

        Assert.Equal(new[]
        {
            SessionEventKind.Connected, SessionEventKind.HelloAccepted, SessionEventKind.HandshakeVerified,
            SessionEventKind.ConsentRequested, SessionEventKind.ConsentGranted,
            SessionEventKind.Approved, SessionEventKind.MediaPathSelected
        }, Kinds(s));
        var events = s.Timeline.Snapshot();
        var req = events.Single(e => e.Kind == SessionEventKind.ConsentRequested);
        Assert.Equal(SessionEventSensitivity.Personal, req.Sensitivity);
        Assert.Equal("viewer-1", req.Fields["viewer"]);
        Assert.Equal("jpeg", events.Single(e => e.Kind == SessionEventKind.MediaPathSelected).Fields["path"]);
    }

    [Fact]
    public async Task ConsentDenied_NoApprovedEvent_AndNotApproved()
    {
        var (s, t) = Verified();
        Assert.False(await s.ResolveConsentAsync(_ => Task.FromResult(false), "v"));

        var kinds = Kinds(s);
        Assert.Contains(SessionEventKind.ConsentRequested, kinds);
        Assert.Contains(SessionEventKind.ConsentDenied, kinds);
        Assert.DoesNotContain(SessionEventKind.Approved, kinds);
        Assert.DoesNotContain(SessionEventKind.ConsentGranted, kinds);
        Assert.DoesNotContain(SessionEventKind.MediaPathSelected, kinds);
        Assert.False(s.IsApproved);
        Assert.Equal(1, t.DisconnectCallCount);
    }

    [Fact]
    public void HandlerAndTransportErrors_RecordTypeAndMessageButNoStack()
    {
        var t = new FakeSessionTransport();
        var s = new HostSession(t, Hello);
        Exception ex;
        try { throw new InvalidOperationException("kaboom"); } catch (Exception e) { ex = e; }
        t.RaiseHandlerError(ex);
        t.RaiseError(ex);

        var events = s.Timeline.Snapshot();
        var h = events.Single(e => e.Kind == SessionEventKind.HandlerError);
        Assert.Equal(SessionEventSeverity.Error, h.Severity);
        Assert.Equal(SessionEventSensitivity.Personal, h.Sensitivity);
        Assert.Equal("System.InvalidOperationException", h.Fields["type"]);
        Assert.Equal("kaboom", h.Fields["message"]);
        Assert.Equal(2, h.Fields.Count);
        Assert.Single(events, e => e.Kind == SessionEventKind.TransportError);
        foreach (var e in events)
        {
            Assert.DoesNotContain("   at ", e.Message);
            Assert.All(e.Fields.Values, v => Assert.DoesNotContain("   at ", v));
        }
    }

    [Fact]
    public void BadSecret_RecordsRejection_NeverTheSecret()
    {
        const string expected = "EXPECTED-SECRET-123";
        const string supplied = "SUPPLIED-SECRET-456";
        var t = new FakeSessionTransport { IsConnected = true };
        var s = new HostSession(t, Hello, expected);
        t.RaiseConnected();
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = Hello.Serialize() });
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Encoding.UTF8.GetBytes(supplied) });
        Assert.Contains(SessionEventKind.HandshakeRejected, Kinds(s));
        AssertNoText(s, expected, supplied);
    }

    [Fact]
    public async Task GoodSecret_NeverAppearsInAnyEvent()
    {
        const string secret = "TOP-SECRET-XYZ";
        var (s, _) = Verified(secret);
        await s.ResolveConsentAsync(_ => Task.FromResult(true), "viewer");
        Assert.Contains(SessionEventKind.HandshakeVerified, Kinds(s));
        AssertNoText(s, secret);
    }

    private static void AssertNoText(HostSession s, params string[] needles)
    {
        foreach (var e in s.Timeline.Snapshot())
            foreach (var n in needles)
            {
                Assert.DoesNotContain(n, e.Message);
                Assert.All(e.Fields, kv => { Assert.DoesNotContain(n, kv.Key); Assert.DoesNotContain(n, kv.Value); });
            }
    }

    [Fact]
    public void InjectedTimeline_IsUsed()
    {
        var tl = new SessionTimeline();
        var t = new FakeSessionTransport();
        var s = new HostSession(t, Hello, "", tl);
        t.RaiseConnected();
        Assert.Same(tl, s.Timeline);
        Assert.Single(tl.Snapshot());
    }
}
