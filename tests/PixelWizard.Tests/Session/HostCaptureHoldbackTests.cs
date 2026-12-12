using System;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class HostCaptureHoldbackTests
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    private sealed class FakeCapture : ICaptureHoldbackStatus
    {
        private readonly HoldbackTracker _t = new();
        public bool IsWithholdingFrames => _t.IsWithholdingFrames;
        public int UnresolvedExclusionCount => _t.UnresolvedExclusionCount;
        public event Action<bool>? WithholdingChanged
        {
            add => _t.WithholdingChanged += value;
            remove => _t.WithholdingChanged -= value;
        }
        public void Set(int unresolved) => _t.Update(unresolved);
    }

    private static (HostSession S, FakeSessionTransport T) Verified()
    {
        var t = new FakeSessionTransport { IsConnected = true };
        var s = new HostSession(t, Hello, "");
        t.RaiseConnected();
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = Hello.Serialize() });
        t.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Encoding.UTF8.GetBytes("") });
        return (s, t);
    }

    private static int Count(HostSession s, SessionEventKind k) => s.Timeline.Snapshot().Count(e => e.Kind == k);

    [Fact]
    public void OneWithheldAndOneResumed_AreLogged_WithCountOnly()
    {
        var (s, _) = Verified();
        var cap = new FakeCapture();
        s.AttachCapture(cap);
        var seen = new System.Collections.Generic.List<bool>();
        s.CaptureWithheldChanged += seen.Add;

        cap.Set(2); cap.Set(2); cap.Set(1);
        Assert.True(s.IsCaptureWithheld);
        cap.Set(0); cap.Set(0);
        Assert.False(s.IsCaptureWithheld);

        Assert.Equal(1, Count(s, SessionEventKind.CaptureWithheld));
        Assert.Equal(1, Count(s, SessionEventKind.CaptureResumed));
        Assert.Equal(new[] { true, false }, seen);

        var w = s.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.CaptureWithheld);
        Assert.Equal(SessionEventSeverity.Warning, w.Severity);
        Assert.Equal(SessionEventSource.Host, w.Source);
        Assert.Equal(new[] { "unresolved" }, w.Fields.Keys.ToArray());
        Assert.Equal("2", w.Fields["unresolved"]);
        var r = s.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.CaptureResumed);
        Assert.Equal(SessionEventSeverity.Info, r.Severity);
    }

    [Fact]
    public void Holdback_DoesNotChangeApproval_OrSendAnythingToTheViewer()
    {
        var (s, t) = Verified();
        var cap = new FakeCapture();
        s.AttachCapture(cap);
        int sentBefore = t.SentMessages.Count;
        int disconnectsBefore = t.DisconnectCallCount;
        Assert.False(s.IsApproved);

        cap.Set(1);
        Assert.False(s.IsApproved);
        cap.Set(0);
        Assert.False(s.IsApproved);

        Assert.Equal(sentBefore, t.SentMessages.Count);
        Assert.Equal(disconnectsBefore, t.DisconnectCallCount);
    }

    [Fact]
    public async Task Holdback_DoesNotRevokeAnExistingApproval()
    {
        var (s, t) = Verified();
        Assert.True(await s.ResolveConsentAsync(_ => Task.FromResult(true), "v"));
        var cap = new FakeCapture();
        s.AttachCapture(cap);
        int sentBefore = t.SentMessages.Count;

        cap.Set(1);
        Assert.True(s.IsApproved);
        cap.Set(0);
        Assert.True(s.IsApproved);
        Assert.Equal(sentBefore, t.SentMessages.Count);
    }

    [Fact]
    public void AfterDispose_HandlerIsUnsubscribed_AndLateEventsChangeNothing()
    {
        var (s, _) = Verified();
        var cap = new FakeCapture();
        s.AttachCapture(cap);
        cap.Set(1);
        s.Dispose();
        int before = s.Timeline.Snapshot().Count;

        cap.Set(0); cap.Set(3);
        Assert.Equal(before, s.Timeline.Snapshot().Count);
        Assert.False(s.IsCaptureWithheld);
    }

    [Fact]
    public void AfterDisconnect_HandlerIsUnsubscribed()
    {
        var (s, t) = Verified();
        var cap = new FakeCapture();
        s.AttachCapture(cap);
        t.RaiseDisconnected();
        cap.Set(1);
        Assert.Equal(0, Count(s, SessionEventKind.CaptureWithheld));
    }

    [Fact]
    public void AttachingWhileAlreadyWithheld_ReportsOnce_AndNonHoldbackCapturesAreIgnored()
    {
        var (s, _) = Verified();
        var cap = new FakeCapture();
        cap.Set(1);
        s.AttachCapture(cap);
        Assert.True(s.IsCaptureWithheld);
        Assert.Equal(1, Count(s, SessionEventKind.CaptureWithheld));

        var (s2, _) = Verified();
        s2.AttachCapture(new object());
        s2.AttachCapture(null);
        Assert.False(s2.IsCaptureWithheld);
    }

    [Fact]
    public void NewKinds_AreAppendedAtTheEndOfTheEnum()
    {
        var all = Enum.GetValues<SessionEventKind>();
        Assert.Equal(SessionEventKind.CaptureWithheld, all[^2]);
        Assert.Equal(SessionEventKind.CaptureResumed, all[^1]);
        Assert.Equal(SessionEventKind.RecoveryFailed, all[^3]);
    }
}
