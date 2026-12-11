using System;
using System.Collections.Generic;
using System.Linq;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Core.Models;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

/// <summary>
/// P7.1: the adaptive quality ladder driving a HostSession, with a scripted fake link, a fake video pipeline and a
/// manual clock: no network, no FFmpeg. The ladder's own rules are tested in QualityLadderTests; these tests are about
/// what the session does with its decisions, and what it must never do (adapt before approval or after disconnect,
/// end the session, ask for consent again).
/// </summary>
public class HostQualityAdaptationTests
{
    private static readonly HelloMessage H264Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg | SupportedCodecs.H264,
        MaxConcurrentStreams = 1
    };

    private static readonly LinkMeasurement Good = new(50, 0.0, false);
    private static readonly LinkMeasurement Lossy = new(50, 0.30, false); // severe: one sample steps down
    private static readonly LinkMeasurement Backed = new(null, null, true);

    private sealed class FakeLink : ILinkTelemetry
    {
        public string TransportName => "webrtc";
        public LinkMeasurement Next = Good;
        public int Takes;
        public LinkMeasurement TakeMeasurement() { Takes++; return Next; }
    }

    private sealed class FakeVideoTransport : FakeSessionTransport, IVideoTrackTransport
    {
        public bool VideoTrackNegotiated => true;
        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits) { }
        public event Action<byte[], uint>? VideoAccessUnitReceived { add { } remove { } }
        public void RequestKeyframe() { }
        public event Action? KeyframeRequested { add { } remove { } }
    }

    private sealed class FakePipeline : IHostVideoPipeline, IQualityAdaptable
    {
        public bool Running;
        public int Disposals;
        public readonly List<QualityRung> Applied = new();
        public bool TryStart(out string reason) { reason = ""; Running = true; return true; }
        public bool IsRunning => Running;
        public void Stop() => Running = false;
        public void Dispose() { Disposals++; Running = false; }
        public void Apply(QualityRung rung) => Applied.Add(rung);
    }

    private sealed class Rig
    {
        public FakeSessionTransport Transport = null!;
        public HostSession Session = null!;
        public FakeLink Link = new();
        public ManualTimeProvider Clock = new();
        public List<FakePipeline> Pipelines = new();
        public int FactoryCalls;
        public bool FailRestart;
        public List<SessionEvent> Changes => Session.Timeline.Snapshot().Where(e => e.Kind == SessionEventKind.QualityChanged).ToList();

        public void Tick(LinkMeasurement m, int seconds = 1)
        {
            Link.Next = m;
            for (int i = 0; i < seconds; i++) Clock.Advance(HostSession.QualitySampleInterval);
        }
    }

    private static Rig NewRig(bool h264, bool approve = true)
    {
        var r = new Rig();
        r.Transport = h264 ? new FakeVideoTransport { IsConnected = true } : new FakeSessionTransport { IsConnected = true };
        r.Session = new HostSession(r.Transport, H264Hello, timeProvider: r.Clock) { LinkTelemetry = r.Link };
        r.Session.VideoPipelineFactory = () =>
        {
            r.FactoryCalls++;
            if (r.FactoryCalls > 1 && r.FailRestart) return null;
            var p = new FakePipeline();
            r.Pipelines.Add(p);
            return p;
        };
        r.Transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = H264Hello.Serialize() });
        r.Transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Array.Empty<byte>() });
        if (approve) r.Session.Approve();
        return r;
    }

    private static int Count(HostSession s, SessionEventKind k) => s.Timeline.Snapshot().Count(e => e.Kind == k);

    [Fact]
    public void NothingIsMeasuredOrAdaptedBeforeApproval()
    {
        var r = NewRig(h264: true, approve: false);
        r.Tick(Lossy, 30);

        Assert.Equal(0, r.Link.Takes);
        Assert.Null(r.Session.CurrentRung);
        Assert.Empty(r.Changes);
        Assert.Equal(0, r.Clock.LiveTimerCount);
        Assert.Equal(0, r.FactoryCalls); // and no pipeline either
    }

    [Fact]
    public void TheLadderStartsAtTheBestRungWithTheDefaultLadderOnH264()
    {
        var r = NewRig(h264: true);

        Assert.True(r.Session.VideoActive);
        Assert.Equal("h264-full", r.Session.CurrentRung!.Name);
        Assert.Equal(1, r.Clock.LiveTimerCount);
        Assert.Equal(MediaPath.H264, r.Session.LinkQuality.Path);
        Assert.Equal(LinkHealth.Good, r.Session.LinkQuality.Health);
    }

    [Fact]
    public void GoodLink_ChangesNothing()
    {
        var r = NewRig(h264: true);
        r.Tick(Good, 60);

        Assert.Equal("h264-full", r.Session.CurrentRung!.Name);
        Assert.Empty(r.Changes);
        Assert.Empty(r.Pipelines[0].Applied);
    }

    [Fact]
    public void BadLink_StepsDownOneRungAndAppliesItToThePipeline_WithOneTimelineEvent()
    {
        var r = NewRig(h264: true);
        var raised = new List<(string From, string To, string Reason)>();
        r.Session.QualityRungChanged += (a, b, why) => raised.Add((a.Name, b.Name, why));

        r.Tick(new LinkMeasurement(600, 0.0, false), 2); // two bad samples

        Assert.Equal("h264-reduced", r.Session.CurrentRung!.Name);
        Assert.Equal(new[] { "h264-reduced" }, r.Pipelines[0].Applied.Select(x => x.Name));
        var e = Assert.Single(r.Changes);
        Assert.Equal("h264-full", e.Fields["from"]);
        Assert.Equal("h264-reduced", e.Fields["to"]);
        Assert.Equal("down", e.Fields["direction"]);
        Assert.Contains("rtt 600 ms", e.Fields["reason"]);
        Assert.Equal(SessionEventSensitivity.Public, e.Sensitivity);
        Assert.Single(raised);
        Assert.Equal(LinkHealth.Degraded, r.Session.LinkQuality.Health);
        Assert.Equal(600, r.Session.LinkQuality.RttMs);
        Assert.True(r.Session.IsApproved);
    }

    [Fact]
    public void Backpressure_AloneStepsDown()
    {
        var r = NewRig(h264: true);
        r.Tick(Backed, 2);
        Assert.Equal("h264-reduced", r.Session.CurrentRung!.Name);
        Assert.Contains("send queue backed up", r.Changes.Single().Fields["reason"]);
    }

    [Fact]
    public void SustainedLoss_FallsToJpegWithoutEndingTheSessionOrAskingForConsentAgain()
    {
        var r = NewRig(h264: true);
        int approvedBefore = Count(r.Session, SessionEventKind.Approved);
        int consentBefore = Count(r.Session, SessionEventKind.ConsentRequested) + Count(r.Session, SessionEventKind.ConsentGranted);
        int sentBefore = r.Transport.SentMessages.Count;
        int disconnectsBefore = r.Transport.DisconnectCallCount;

        r.Tick(Lossy, 4); // four severe samples: one rung each, 0 -> 4

        Assert.Equal("jpeg-fallback", r.Session.CurrentRung!.Name);
        Assert.True(r.Pipelines[0].Disposals >= 1);
        Assert.False(r.Session.VideoActive);
        Assert.True(r.Session.IsApproved);
        Assert.True(r.Session.IsConnected);
        Assert.Equal(disconnectsBefore, r.Transport.DisconnectCallCount);
        Assert.Equal(approvedBefore, Count(r.Session, SessionEventKind.Approved));
        Assert.Equal(consentBefore, Count(r.Session, SessionEventKind.ConsentRequested) + Count(r.Session, SessionEventKind.ConsentGranted));
        Assert.Equal(0, Count(r.Session, SessionEventKind.Disconnected));
        Assert.DoesNotContain(r.Transport.SentMessages.Skip(sentBefore), m => m.Type == MessageType.Disconnect);
        Assert.Equal(4, r.Changes.Count);
        Assert.Equal("jpeg", r.Changes.Last().Fields["path"]);
        Assert.Equal(MediaPath.Jpeg, r.Session.LinkQuality.Path);
        Assert.Equal(LinkHealth.Poor, r.Session.LinkQuality.Health);
        Assert.True(r.Session.TakeFullFrameRequest());   // the JPEG loop starts with a full frame
        Assert.False(r.Session.TakeFullFrameRequest());  // and only once
    }

    [Fact]
    public void WhileOnJpeg_TheCaptureSettingsAreLoweredNeverRaised()
    {
        var r = NewRig(h264: true);
        Assert.Equal(StreamingSettings.Balanced, r.Session.AdaptJpegSettings(StreamingSettings.Balanced)); // H.264: untouched
        r.Tick(Lossy, 4);

        var adapted = r.Session.AdaptJpegSettings(StreamingSettings.Balanced); // 12 fps / q65 preset, rung 5 fps / q50
        Assert.Equal(5, adapted.Fps);
        Assert.Equal(50, adapted.JpegQuality);
        var low = r.Session.AdaptJpegSettings(StreamingSettings.LowBandwidth); // 5 fps / q45 is already lower
        Assert.Equal(5, low.Fps);
        Assert.Equal(45, low.JpegQuality);
    }

    [Fact]
    public void WhenTheLinkRecovers_TheSessionWalksBackUpAndRestartsH264()
    {
        var r = NewRig(h264: true);
        r.Tick(Lossy, 4);
        Assert.False(r.Session.VideoActive);
        Assert.Equal(1, r.FactoryCalls);

        r.Tick(Good, 11); // the 10 s hold, then one step: jpeg-fallback -> h264-minimum

        Assert.Equal("h264-minimum", r.Session.CurrentRung!.Name);
        Assert.Equal(2, r.FactoryCalls);
        Assert.True(r.Session.VideoActive);
        Assert.Equal(new[] { "h264-minimum" }, r.Pipelines[1].Applied.Select(x => x.Name)); // new pipeline gets the rung first
        Assert.Equal("up", r.Changes.Last().Fields["direction"]);
        Assert.Equal("h264", r.Changes.Last().Fields["path"]);
        Assert.Equal(MediaPath.H264, r.Session.LinkQuality.Path);
        Assert.True(r.Session.IsApproved);

        r.Tick(Good, 40); // keeps climbing, one rung per hold
        Assert.Equal("h264-full", r.Session.CurrentRung!.Name);
        Assert.Equal(2, r.FactoryCalls); // never a third pipeline
    }

    [Fact]
    public void IfH264CannotRestart_TheSessionStaysOnJpegAndKeepsRunning()
    {
        var r = NewRig(h264: true);
        r.Tick(Lossy, 4);
        r.FailRestart = true;

        r.Tick(Good, 40);

        Assert.False(r.Session.VideoActive);
        Assert.True(r.Session.IsApproved);
        Assert.Equal("jpeg-fallback", r.Session.CurrentRung!.Name);
        Assert.Contains(r.Session.Timeline.Snapshot(), e => e.Kind == SessionEventKind.QualityChanged && e.Severity == SessionEventSeverity.Warning);
        Assert.Equal(0, r.Transport.DisconnectCallCount);
    }

    [Fact]
    public void FlappingLink_NeverEndsTheSession()
    {
        var r = NewRig(h264: true);
        for (int i = 0; i < 20; i++) { r.Tick(Lossy, 3); r.Tick(Good, 12); }

        Assert.True(r.Session.IsApproved);
        Assert.Equal(0, r.Transport.DisconnectCallCount);
        Assert.Equal(1, Count(r.Session, SessionEventKind.Approved));
        Assert.Equal(0, Count(r.Session, SessionEventKind.Disconnected));
    }

    [Fact]
    public void Disconnect_StopsAdaptationAndClearsTheSnapshot()
    {
        var r = NewRig(h264: true);
        r.Tick(Lossy, 1);
        int takes = r.Link.Takes;
        var snapshots = new List<LinkQualitySnapshot>();
        r.Session.LinkQualityChanged += snapshots.Add;

        r.Transport.IsConnected = false;
        r.Transport.RaiseDisconnected();
        r.Tick(Lossy, 30);

        Assert.Equal(takes, r.Link.Takes);
        Assert.Equal(0, r.Clock.LiveTimerCount);
        Assert.Null(r.Session.CurrentRung);
        Assert.Equal(MediaPath.None, r.Session.LinkQuality.Path);
        Assert.Contains(snapshots, s => s.Path == MediaPath.None);
    }

    [Fact]
    public void ATickQueuedBeforeDisconnect_DoesNothing()
    {
        var r = NewRig(h264: true);
        r.Transport.IsConnected = false;
        r.Transport.RaiseDisconnected();
        r.Link.Next = Lossy;

        r.Clock.FireEvenIfDisposed();

        Assert.Equal(0, r.Link.Takes);
        Assert.Empty(r.Changes);
    }

    [Fact]
    public void ANewConnection_StartsUnapprovedWithNoLadder()
    {
        var r = NewRig(h264: true);
        r.Tick(Lossy, 2);
        Assert.NotNull(r.Session.CurrentRung);

        r.Transport.RaiseConnected();
        int takes = r.Link.Takes;
        r.Tick(Lossy, 10);

        Assert.False(r.Session.IsApproved);
        Assert.Null(r.Session.CurrentRung);
        Assert.Equal(takes, r.Link.Takes);
    }

    [Fact]
    public void JpegFromTheStart_UsesTheJpegLadderAndLowersTheCaptureSettings()
    {
        var r = NewRig(h264: false);
        Assert.False(r.Session.VideoActive);
        Assert.Equal("jpeg-full", r.Session.CurrentRung!.Name);

        r.Tick(Backed, 2);

        Assert.Equal("jpeg-reduced", r.Session.CurrentRung!.Name);
        Assert.Equal(0, r.FactoryCalls); // never builds a video pipeline
        var s = r.Session.AdaptJpegSettings(StreamingSettings.HighQuality); // 8 fps / q85 preset, rung 8 fps / q60
        Assert.Equal(8, s.Fps);
        Assert.Equal(60, s.JpegQuality);
        Assert.True(r.Session.IsApproved);

        r.Tick(Backed, 200); // bottom of the JPEG ladder: it just stays there
        Assert.Equal("jpeg-minimum", r.Session.CurrentRung!.Name);
        Assert.True(r.Session.IsApproved);
        Assert.False(r.Session.TakeFullFrameRequest()); // no H.264 to JPEG switch happened
    }

    [Fact]
    public void ATransportWithoutTelemetry_NeverAdapts()
    {
        var transport = new FakeSessionTransport { IsConnected = true };
        var clock = new ManualTimeProvider();
        var session = new HostSession(transport, H264Hello, timeProvider: clock);
        transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = H264Hello.Serialize() });
        transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Array.Empty<byte>() });
        session.Approve();

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Null(session.CurrentRung);
        Assert.Equal(0, clock.LiveTimerCount);
        Assert.Equal("tcp", session.LinkQuality.Transport);
    }

    [Fact]
    public void MouseInputIsMappedBackToScreenPixelsWhileTheVideoIsScaledDown()
    {
        var r = NewRig(h264: true);
        var moves = new List<MouseMoveMessage>();
        var clicks = new List<MouseClickMessage>();
        r.Session.MouseMoveReceived += moves.Add;
        r.Session.MouseClickReceived += clicks.Add;
        void Send(MessageType t, byte[] d) => r.Transport.RaiseMessageReceived(new NetworkMessage { Type = t, Data = d });

        Send(MessageType.MouseMove, new MouseMoveMessage { X = 100, Y = 50 }.Serialize());
        Assert.Equal((100, 50), (moves[0].X, moves[0].Y)); // full scale: unchanged

        r.Tick(Lossy, 3); // h264-minimum: half size
        Assert.Equal(0.5, r.Session.CurrentRung!.Scale);
        Send(MessageType.MouseMove, new MouseMoveMessage { X = 100, Y = 50 }.Serialize());
        Send(MessageType.MouseClick, new MouseClickMessage { X = 10, Y = 20, LeftButton = true }.Serialize());
        Assert.Equal((200, 100), (moves[1].X, moves[1].Y));
        Assert.Equal((20, 40), (clicks[0].X, clicks[0].Y));

        r.Tick(Lossy, 1); // on JPEG: the picture is full size again
        Send(MessageType.MouseMove, new MouseMoveMessage { X = 100, Y = 50 }.Serialize());
        Assert.Equal((100, 50), (moves[2].X, moves[2].Y));
    }
}
