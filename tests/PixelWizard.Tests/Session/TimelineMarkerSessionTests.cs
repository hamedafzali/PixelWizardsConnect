using System;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class TimelineMarkerSessionTests
{
    private const PeerFeatures All = PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks;
    private const string Typed = "customer-typed-text-QQ";

    private static SessionEvent Marker(ISessionTimeline t) => t.Snapshot().Single(e => e.Kind == SessionEventKind.TimelineMarker);

    [Fact]
    public async Task ViewerMarker_AppearsOnBothTimelines_WithSameId_AndTextOnlyInFields()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        Assert.Equal(ApplyResult.Applied, await p.Viewer.AddTimelineMarkerAsync(Typed));
        var v = Marker(p.Viewer.Timeline);
        var h = Marker(p.Host.Timeline);
        Assert.Equal(v.Fields["id"], h.Fields["id"]);
        Assert.Equal("Viewer", v.Fields["author"]);
        Assert.Equal("Viewer", h.Fields["author"]);
        Assert.Equal(v.Fields["utc"], h.Fields["utc"]);
        foreach (var e in new[] { v, h })
        {
            Assert.Equal(SessionEventSensitivity.Personal, e.Sensitivity);
            Assert.Equal(Typed, e.Fields["text"]);
            Assert.DoesNotContain(Typed, e.Message);
            Assert.Equal(SessionEventSeverity.Info, e.Severity);
        }
    }

    [Fact]
    public async Task HostMarker_AppearsOnBothTimelines_AuthorHost()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        Assert.Equal(ApplyResult.Applied, await p.Host.AddTimelineMarker("repro"));
        Assert.Equal("Host", Marker(p.Viewer.Timeline).Fields["author"]);
        Assert.Equal("Host", Marker(p.Host.Timeline).Fields["author"]);
        Assert.Equal(Marker(p.Viewer.Timeline).Fields["id"], Marker(p.Host.Timeline).Fields["id"]);
    }

    [Fact]
    public async Task Marker_AuthorComesFromTheSender_NotThePayload()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        // The wire has no author field at all; whoever sends it is the author.
        var m = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = DateTime.UtcNow.Ticks, Text = "x" };
        p.HostTransport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.TimelineMarker, Data = m.Serialize() });
        Assert.Equal("Viewer", Marker(p.Host.Timeline).Fields["author"]);
    }

    [Fact]
    public async Task DuplicateId_IsIgnored()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        var data = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = 1, Text = "x" }.Serialize();
        var msg = new NetworkMessage { Type = MessageType.TimelineMarker, Data = data };
        p.HostTransport.RaiseMessageReceived(msg);
        p.HostTransport.RaiseMessageReceived(msg);
        Assert.Single(p.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
        Assert.DoesNotContain(p.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.CollaborationMessageRejected);
    }

    [Fact]
    public async Task Malformed_IsDroppedWithWarning_ConnectionStaysUp()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        p.HostTransport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.TimelineMarker, Data = new byte[] { 1, 2, 3 } });
        var good = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = 1, Text = "x" }.Serialize();
        p.HostTransport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.TimelineMarker, Data = good.Concat(new byte[] { 0 }).ToArray() });
        p.HostTransport.RaiseMessageReceived(new NetworkMessage
        {
            Type = MessageType.TimelineMarker, Data = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = 1, Text = "  " }.Serialize()
        });
        Assert.DoesNotContain(p.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
        Assert.Equal(3, p.Host.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.CollaborationMessageRejected));
        Assert.Equal(0, p.HostTransport.DisconnectCallCount);
    }

    [Fact]
    public async Task Marker_TooLongOrBlank_IsNotSentOrLogged()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        Assert.Equal(ApplyResult.Rejected_Malformed, await p.Viewer.AddTimelineMarkerAsync(new string('a', 81)));
        Assert.Equal(ApplyResult.Rejected_Malformed, await p.Viewer.AddTimelineMarkerAsync(" "));
        Assert.DoesNotContain(p.Viewer.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
    }

    [Fact]
    public async Task Host_DropsMarker_BeforeApproval_AndAfterDisconnect_AndWithoutFeature()
    {
        var data = new TimelineMarkerMessage { Id = Guid.NewGuid(), UtcTicks = 1, Text = "x" }.Serialize();
        var msg = new NetworkMessage { Type = MessageType.TimelineMarker, Data = data };

        var pre = await LinkedSessionPair.CreateAsync(All, All, approve: false);
        pre.HostTransport.RaiseMessageReceived(msg);
        Assert.DoesNotContain(pre.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
        Assert.Equal(ApplyResult.Rejected_Unavailable, await pre.Host.AddTimelineMarker("x"));

        var post = await LinkedSessionPair.CreateAsync(All, All);
        post.HostTransport.IsConnected = false;
        post.HostTransport.RaiseMessageReceived(msg);
        Assert.DoesNotContain(post.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
        Assert.Equal(ApplyResult.Rejected_Unavailable, await post.Host.AddTimelineMarker("x"));

        var noBit = await LinkedSessionPair.CreateAsync(All, PeerFeatures.Annotations);
        noBit.HostTransport.RaiseMessageReceived(msg);
        Assert.DoesNotContain(noBit.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.TimelineMarker);
        Assert.Equal(ApplyResult.Rejected_Unavailable, await noBit.Viewer.AddTimelineMarkerAsync("x"));
    }

    // Phase 5 exit criterion: "a bookmark appears on both peers' timelines".
    [Fact]
    public async Task ViewerBookmark_AppearsOnBothTimelines()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        var b = new Bookmark(Guid.NewGuid(), new FrameRef(0, FrameRefKind.SequenceNumber, 5), ParticipantRole.Viewer, DateTime.UtcNow, "label", "note", Array.Empty<string>());
        Assert.Equal(ApplyResult.Applied, await p.Viewer.AddBookmarkAsync(b));
        var v = p.Viewer.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.BookmarkAdded);
        var h = p.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.BookmarkAdded);
        Assert.Equal(b.Id.ToString(), v.Fields["id"]);
        Assert.Equal(b.Id.ToString(), h.Fields["id"]);
        Assert.Equal("Viewer", h.Fields["author"]);
        Assert.Equal(1, p.Host.Bookmarks.Count);
    }

    [Fact]
    public async Task HostBookmark_AppearsOnBothTimelines()
    {
        var p = await LinkedSessionPair.CreateAsync(All, All);
        var b = new Bookmark(Guid.NewGuid(), new FrameRef(0, FrameRefKind.SequenceNumber, 5), ParticipantRole.Host, DateTime.UtcNow, "label", "note", Array.Empty<string>());
        Assert.Equal(ApplyResult.Applied, await p.Host.AddBookmark(b));
        Assert.Equal(b.Id.ToString(), p.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.BookmarkAdded).Fields["id"]);
        var v = p.Viewer.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.BookmarkAdded);
        Assert.Equal(b.Id.ToString(), v.Fields["id"]);
        Assert.Equal("Host", v.Fields["author"]);
    }
}
