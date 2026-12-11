using System;
using System.Collections.Generic;
using System.Linq;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

/// <summary>
/// Stage 4 QA (P7.1 + P7.2): the adaptive ladder under a scripted impairment profile, end to end at session level,
/// and its interaction with link-loss recovery and re-approval. Fake telemetry, fake pipeline, manual clock.
/// </summary>
public class Stage4QaQualityTests
{
    private static readonly HelloMessage H264Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg | SupportedCodecs.H264,
        MaxConcurrentStreams = 1
    };

    private static readonly LinkMeasurement Good = new(50, 0.0, false);
    private static readonly LinkMeasurement Burst = new(50, 0.30, false); // 30% loss: severe, one sample steps down

    private sealed class FakeLink : ILinkTelemetry
    {
        public string TransportName => "webrtc";
        public LinkMeasurement Next = Good;
        public int Takes;
        public LinkMeasurement TakeMeasurement() { Takes++; return Next; }
    }

    private sealed class RecoverableVideoTransport : FakeSessionTransport, IVideoTrackTransport, IRecoverableTransport
    {
        public bool VideoTrackNegotiated => true;
        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits) { }
        public event Action<byte[], uint>? VideoAccessUnitReceived { add { } remove { } }
        public void RequestKeyframe() { }
        public event Action? KeyframeRequested { add { } remove { } }

        public bool IsRecovering { get; private set; }
        public event Action<string>? LinkLost;
        public event Action<string>? RecoveryFailed { add { } remove { } }
        public void LoseLink() { IsRecovering = true; IsConnected = false; LinkLost?.Invoke("ICE failed"); }
        public void Reconnect() { IsRecovering = false; IsConnected = true; RaiseConnected(); }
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
        public RecoverableVideoTransport Transport = new() { IsConnected = true };
        public HostSession Session = null!;
        public FakeLink Link = new();
        public ManualTimeProvider Clock = new();
        public List<FakePipeline> Pipelines = new();
        public List<SessionEvent> Changes => Session.Timeline.Snapshot().Where(e => e.Kind == SessionEventKind.QualityChanged).ToList();

        public void Tick(LinkMeasurement m, int seconds = 1)
        {
            Link.Next = m;
            for (int i = 0; i < seconds; i++) Clock.Advance(HostSession.QualitySampleInterval);
        }

        public void Handshake()
        {
            Transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Hello, Data = H264Hello.Serialize() });
            Transport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.Handshake, Data = Array.Empty<byte>() });
        }
    }

    private static Rig NewRig(bool approve = true)
    {
        var r = new Rig();
        r.Session = new HostSession(r.Transport, H264Hello, timeProvider: r.Clock) { LinkTelemetry = r.Link };
        r.Session.VideoPipelineFactory = () => { var p = new FakePipeline(); r.Pipelines.Add(p); return p; };
        r.Handshake();
        if (approve) r.Session.Approve();
        return r;
    }

    [Fact]
    public void ScriptedProfile_GoodThenLossBurstThenGood_WalksDownAndFullyBackUp()
    {
        var r = NewRig();
        var raised = new List<string>();
        r.Session.QualityRungChanged += (from, to, _) => raised.Add($"{from.Name}>{to.Name}");

        r.Tick(Good, 20);                       // good: nothing happens
        Assert.Empty(r.Changes);
        r.Tick(Burst, 3);                       // 30% loss burst: one rung per severe sample
        Assert.Equal("h264-minimum", r.Session.CurrentRung!.Name);
        r.Tick(Good, 100);                      // link is good again: walks all the way back up

        var expected = new[]
        {
            "h264-full>h264-reduced", "h264-reduced>h264-low", "h264-low>h264-minimum",
            "h264-minimum>h264-low", "h264-low>h264-reduced", "h264-reduced>h264-full",
        };
        Assert.Equal(expected, raised);
        Assert.Equal("h264-full", r.Session.CurrentRung!.Name);

        var events = r.Changes;
        Assert.Equal(6, events.Count);
        Assert.Equal(new[] { "down", "down", "down", "up", "up", "up" }, events.Select(e => e.Fields["direction"]));
        Assert.Equal(expected, events.Select(e => $"{e.Fields["from"]}>{e.Fields["to"]}"));
        Assert.All(events, e => Assert.Equal("h264", e.Fields["path"]));
        Assert.Contains("loss 30%", events[0].Fields["reason"]);
        Assert.StartsWith("good link for", events[3].Fields["reason"]);

        // The pipeline saw the same rungs, in the same order, and was never rebuilt (H.264 never left).
        Assert.Single(r.Pipelines);
        Assert.Equal(new[] { "h264-reduced", "h264-low", "h264-minimum", "h264-low", "h264-reduced", "h264-full" },
            r.Pipelines[0].Applied.Select(x => x.Name));
        Assert.Equal(0, r.Pipelines[0].Disposals);

        // Impairment never ended or re-consented the session, and a settled good link stays put.
        Assert.True(r.Session.IsApproved);
        Assert.Equal(0, r.Transport.DisconnectCallCount);
        r.Tick(Good, 60);
        Assert.Equal(6, r.Changes.Count);
        Assert.Equal(LinkHealth.Good, r.Session.LinkQuality.Health);
    }

    [Fact]
    public void LinkLoss_StopsTheLadder_NothingIsSampledOrChangedWhileRecovering()
    {
        var r = NewRig();
        r.Tick(Burst, 2);
        int takes = r.Link.Takes;
        int changes = r.Changes.Count;
        Assert.Equal(2, changes);

        r.Transport.LoseLink();

        Assert.Null(r.Session.CurrentRung);
        Assert.Equal(0, r.Clock.LiveTimerCount);
        Assert.Equal(1, r.Pipelines[0].Disposals);
        Assert.Equal(MediaPath.None, r.Session.LinkQuality.Path);

        r.Tick(Burst, 60);   // a minute of terrible measurements while recovering
        r.Tick(Good, 60);
        r.Clock.FireEvenIfDisposed(); // and a tick that was already queued

        Assert.Equal(takes, r.Link.Takes);
        Assert.Equal(changes, r.Changes.Count);
        Assert.Null(r.Session.CurrentRung);
        Assert.Equal(0, r.Clock.LiveTimerCount);
        Assert.Single(r.Pipelines); // no pipeline was built either
    }

    [Fact]
    public void AfterRecovery_UntilTheHostApprovesAgain_TheLadderStillDoesNotRun()
    {
        var r = NewRig();
        r.Tick(Burst, 2);
        r.Transport.LoseLink();
        r.Transport.Reconnect();
        r.Handshake();          // the new link is verified but not approved
        int takes = r.Link.Takes;
        int changes = r.Changes.Count;

        r.Tick(Burst, 30);

        Assert.False(r.Session.IsApproved);
        Assert.True(r.Session.ReconnectedAfterLinkLoss);
        Assert.Null(r.Session.CurrentRung);
        Assert.Equal(takes, r.Link.Takes);
        Assert.Equal(changes, r.Changes.Count);
        Assert.Equal(0, r.Clock.LiveTimerCount);
        Assert.Single(r.Pipelines);
    }

    [Fact]
    public void AfterRecoveryAndReApproval_TheLadderStartsFreshAtRungZero()
    {
        var r = NewRig();
        r.Tick(Burst, 3);
        Assert.Equal("h264-minimum", r.Session.CurrentRung!.Name); // deep into the ladder before the loss
        r.Transport.LoseLink();
        r.Transport.Reconnect();
        r.Handshake();

        r.Session.Approve();

        Assert.True(r.Session.IsApproved);
        Assert.Equal("h264-full", r.Session.CurrentRung!.Name); // not h264-minimum: nothing carried over
        Assert.Equal(1, r.Clock.LiveTimerCount);
        Assert.Equal(2, r.Pipelines.Count);                     // a new pipeline for the new transport
        Assert.Empty(r.Pipelines[1].Applied);                   // started at the base rung, no stale rung applied
        Assert.Equal(MediaPath.H264, r.Session.LinkQuality.Path);

        // One severe sample from the fresh ladder is exactly one step from rung 0, not a continuation of the old walk.
        int before = r.Changes.Count;
        r.Tick(Burst, 1);
        Assert.Equal("h264-reduced", r.Session.CurrentRung!.Name);
        Assert.Equal(before + 1, r.Changes.Count);
        Assert.Equal("h264-full", r.Changes.Last().Fields["from"]);

        // And it climbs back normally.
        r.Tick(Good, 40);
        Assert.Equal("h264-full", r.Session.CurrentRung!.Name);
    }

    [Fact]
    public void WhileUnapproved_NothingIsSampledEvenAcrossAReconnectOfAnUnapprovedLink()
    {
        var r = NewRig(approve: false);
        r.Tick(Burst, 30);
        Assert.Equal(0, r.Link.Takes);
        Assert.Null(r.Session.CurrentRung);
        Assert.Empty(r.Changes);
        Assert.Equal(0, r.Clock.LiveTimerCount);

        // A brand-new unapproved transport connection: still nothing.
        r.Transport.RaiseConnected();
        r.Handshake();
        r.Tick(Burst, 30);
        Assert.Equal(0, r.Link.Takes);
        Assert.Null(r.Session.CurrentRung);
        Assert.Empty(r.Pipelines);
    }
}
