using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class CollaborationSessionTests
{
    private const PeerFeatures All = PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks;
    private static readonly FrameRef Frame = new(0, FrameRefKind.SequenceNumber, 42);
    private const string Secret = "SECRET-TEXT-XYZ";

    private static HelloMessage Hello(PeerFeatures f) => new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1, Features = f
    };

    private static NetworkMessage Wire(MessageType t, byte[] data) => new() { Type = t, Data = data };

    private static (HostSession s, FakeSessionTransport t) VerifiedHost(PeerFeatures ours = All, PeerFeatures theirs = All)
    {
        var t = new FakeSessionTransport { IsConnected = true };
        var s = new HostSession(t, Hello(ours));
        t.RaiseConnected();
        t.RaiseMessageReceived(Wire(MessageType.Hello, Hello(theirs).Serialize()));
        t.RaiseMessageReceived(Wire(MessageType.Handshake, Array.Empty<byte>()));
        return (s, t);
    }

    private static async Task<(HostSession s, FakeSessionTransport t)> ApprovedHost(PeerFeatures ours = All, PeerFeatures theirs = All)
    {
        var (s, t) = VerifiedHost(ours, theirs);
        Assert.True(await s.ResolveConsentAsync(_ => Task.FromResult(true), "v"));
        return (s, t);
    }

    private static SessionEventKind[] Kinds(ISessionTimeline tl) => tl.Snapshot().Select(e => e.Kind).ToArray();

    private static AnnotationOpMessage AddOp(CollabRole role, Guid? id = null, byte shape = 1, string text = "") => new()
    {
        Op = AnnotationOpKind.Add, Id = id ?? Guid.NewGuid(), AuthorRole = role, Frame = new WireFrameRef(0, 1, 42),
        Shape = shape, ColorIndex = 1, WidthPx = 3,
        Points = shape == 5 ? new[] { (0.5f, 0.5f) } : new[] { (0.1f, 0.1f), (0.2f, 0.2f) }, Text = text
    };

    private static NetworkMessage Ann(AnnotationOpMessage m) => Wire(MessageType.AnnotationOp, m.Serialize());

    private static Annotation HostAnn(AnnotationShape shape = AnnotationShape.Stroke, string text = "") =>
        new(Guid.NewGuid(), ParticipantRole.Host, Frame, shape, 0, 2, null,
            shape == AnnotationShape.Text ? new[] { (0.5f, 0.5f) } : new[] { (0.1f, 0.1f), (0.9f, 0.9f) }, text);

    // ---- host: gating ----

    [Fact]
    public void Host_BeforeApproval_CollaborationDropped_NoStateNoEventsNoTimeline()
    {
        var (s, t) = VerifiedHost();
        int changes = 0;
        s.AnnotationsChanged += () => changes++;
        s.BookmarksChanged += () => changes++;
        s.FreezeChanged += _ => changes++;
        var before = Kinds(s.Timeline);

        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        t.RaiseMessageReceived(Wire(MessageType.FreezeFrame, new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(0, 1, 1), InitiatorRole = CollabRole.Viewer }.Serialize()));
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, new BookmarkOpMessage
        {
            Op = BookmarkOpKind.Add, Id = Guid.NewGuid(), Frame = new WireFrameRef(0, 1, 1), AuthorRole = CollabRole.Viewer, UtcTicks = 1
        }.Serialize()));
        t.RaiseMessageReceived(Wire(MessageType.AnnotationOp, new byte[] { 9, 9, 9 })); // malformed is dropped too, no warning

        Assert.Equal(0, s.Annotations.Count);
        Assert.Equal(0, s.Bookmarks.Count);
        Assert.False(s.Freeze.IsFrozen);
        Assert.Equal(0, changes);
        Assert.Equal(before, Kinds(s.Timeline));
        Assert.Equal(0, t.DisconnectCallCount);
    }

    [Fact]
    public async Task Host_AfterApproval_WithFeatures_Applies()
    {
        var (s, t) = await ApprovedHost();
        int changes = 0;
        s.AnnotationsChanged += () => changes++;
        var op = AddOp(CollabRole.Viewer);
        t.RaiseMessageReceived(Ann(op));
        Assert.Equal(1, s.Annotations.Count);
        Assert.Equal(ParticipantRole.Viewer, s.Annotations.Get(op.Id)!.Author);
        Assert.Equal(1, changes);
        var e = s.Timeline.Snapshot().Single(x => x.Kind == SessionEventKind.AnnotationAdded);
        Assert.Equal(op.Id.ToString(), e.Fields["id"]);
        Assert.Equal("Stroke", e.Fields["shape"]);
        Assert.Equal("Viewer", e.Fields["author"]);
        Assert.Equal("0/1/42", e.Fields["frame"]);
    }

    [Theory]
    [InlineData(PeerFeatures.None, All)]
    [InlineData(All, PeerFeatures.None)]
    [InlineData(PeerFeatures.Bookmarks | PeerFeatures.FreezeFrame, PeerFeatures.Annotations)]
    public async Task Host_WithoutNegotiatedFeature_AnnotationsIgnored(PeerFeatures ours, PeerFeatures theirs)
    {
        var (s, t) = await ApprovedHost(ours, theirs);
        var before = Kinds(s.Timeline);
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        Assert.Equal(0, s.Annotations.Count);
        Assert.Equal(before, Kinds(s.Timeline));
        Assert.Equal(ApplyResult.Rejected_Unavailable, await s.ClearAllAnnotations());
        Assert.Equal(ApplyResult.Rejected_Unavailable, await s.AddAnnotation(HostAnn()));
    }

    [Fact]
    public async Task Host_FeatureBitsAreIndependent()
    {
        var (s, t) = await ApprovedHost(All, PeerFeatures.Bookmarks);
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        t.RaiseMessageReceived(Wire(MessageType.FreezeFrame, new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(0, 1, 1), InitiatorRole = CollabRole.Viewer }.Serialize()));
        Assert.Equal(0, s.Annotations.Count);
        Assert.False(s.Freeze.IsFrozen);
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, new BookmarkOpMessage
        {
            Op = BookmarkOpKind.Add, Id = Guid.NewGuid(), Frame = new WireFrameRef(0, 1, 1), AuthorRole = CollabRole.Viewer, UtcTicks = 1
        }.Serialize()));
        Assert.Equal(1, s.Bookmarks.Count);
    }

    [Fact]
    public async Task Host_AfterDisconnect_Dropped()
    {
        var (s, t) = await ApprovedHost();
        t.IsConnected = false;
        t.RaiseDisconnected();
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        Assert.Equal(0, s.Annotations.Count);
        Assert.Equal(ApplyResult.Rejected_Unavailable, await s.ClearAllAnnotations());
    }

    [Fact]
    public async Task Host_NewConnection_ResetsCollaborationState()
    {
        var (s, t) = await ApprovedHost();
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        Assert.Equal(1, s.Annotations.Count);
        t.RaiseConnected();
        Assert.Equal(0, s.Annotations.Count);
    }

    // ---- host: author derivation, malformed ----

    [Fact]
    public async Task Host_AuthorRoleSpoof_Rejected_WithWarning_NoDisconnect()
    {
        var (s, t) = await ApprovedHost();
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Host))); // viewer claims to be the host
        Assert.Equal(0, s.Annotations.Count);
        var w = s.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.CollaborationMessageRejected);
        Assert.Equal(SessionEventSeverity.Warning, w.Severity);
        Assert.Equal("AnnotationOp", w.Fields["type"]);
        Assert.Equal(0, t.DisconnectCallCount);

        t.RaiseMessageReceived(Wire(MessageType.FreezeFrame, new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(0, 1, 1), InitiatorRole = CollabRole.Host }.Serialize()));
        Assert.False(s.Freeze.IsFrozen);
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, new BookmarkOpMessage
        {
            Op = BookmarkOpKind.Add, Id = Guid.NewGuid(), Frame = new WireFrameRef(0, 1, 1), AuthorRole = CollabRole.Host, UtcTicks = 1
        }.Serialize()));
        Assert.Equal(0, s.Bookmarks.Count);
        Assert.Equal(3, s.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.CollaborationMessageRejected));
        Assert.Equal(0, t.DisconnectCallCount);
    }

    [Fact]
    public async Task Host_MalformedBytes_Rejected_WithWarning_NoDisconnect()
    {
        var (s, t) = await ApprovedHost();
        t.RaiseMessageReceived(Wire(MessageType.AnnotationOp, new byte[] { 1, 2, 3 }));
        t.RaiseMessageReceived(Wire(MessageType.FreezeFrame, new byte[] { 1 }));
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, Array.Empty<byte>()));
        Assert.Equal(3, s.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.CollaborationMessageRejected && e.Severity == SessionEventSeverity.Warning));
        Assert.Equal(0, t.DisconnectCallCount);
        Assert.Equal(0, s.Annotations.Count);
    }

    // ---- host: ownership through the wire ----

    [Fact]
    public async Task Host_ViewerCannotUpdateOrRemoveHostAnnotation_HostCanRemoveViewers()
    {
        var (s, t) = await ApprovedHost();
        var mine = HostAnn();
        Assert.Equal(ApplyResult.Applied, await s.AddAnnotation(mine));
        var viewerOp = AddOp(CollabRole.Viewer);
        t.RaiseMessageReceived(Ann(viewerOp));
        Assert.Equal(2, s.Annotations.Count);

        t.RaiseMessageReceived(Ann(AnnotationOpMessage.Remove(mine.Id)));
        Assert.NotNull(s.Annotations.Get(mine.Id));
        var upd = AddOp(CollabRole.Viewer, mine.Id); upd.Op = AnnotationOpKind.Update;
        t.RaiseMessageReceived(Ann(upd));
        Assert.Equal(ParticipantRole.Host, s.Annotations.Get(mine.Id)!.Author);
        Assert.Equal(2, s.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.CollaborationMessageRejected));

        t.SentMessages.Clear();
        Assert.Equal(ApplyResult.Applied, await s.RemoveAnnotation(viewerOp.Id));
        Assert.Null(s.Annotations.Get(viewerOp.Id));
        Assert.Equal(AnnotationOpMessage.Remove(viewerOp.Id).Serialize(), t.SentMessages.Single().Data);
    }

    [Fact]
    public async Task Host_DuplicateAdd_Rejected()
    {
        var (s, t) = await ApprovedHost();
        var op = AddOp(CollabRole.Viewer);
        t.RaiseMessageReceived(Ann(op));
        t.RaiseMessageReceived(Ann(op));
        Assert.Equal(1, s.Annotations.Count);
        Assert.Single(s.Timeline.Snapshot(), e => e.Kind == SessionEventKind.CollaborationMessageRejected);
    }

    [Fact]
    public async Task Host_ViewerClearAll_ClearsHostAnnotationsToo()
    {
        var (s, t) = await ApprovedHost();
        await s.AddAnnotation(HostAnn());
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        t.RaiseMessageReceived(Ann(AnnotationOpMessage.ClearAll()));
        Assert.Equal(0, s.Annotations.Count);
        var e = s.Timeline.Snapshot().Single(x => x.Kind == SessionEventKind.AnnotationsCleared);
        Assert.Equal("2", e.Fields["count"]);
    }

    [Fact]
    public async Task Host_ClearAllAnnotations_AppliesLocally_AndSendsClearAll()
    {
        var (s, t) = await ApprovedHost();
        await s.AddAnnotation(HostAnn());
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer)));
        t.SentMessages.Clear();

        Assert.Equal(ApplyResult.Applied, await s.ClearAllAnnotations());

        Assert.Equal(0, s.Annotations.Count);
        var sent = t.SentMessages.Single();
        Assert.Equal(MessageType.AnnotationOp, sent.Type);
        Assert.Equal(new byte[] { 4 }, sent.Data);
        Assert.Contains(SessionEventKind.AnnotationsCleared, Kinds(s.Timeline));
    }

    [Fact]
    public async Task Host_AddAnnotation_SendsAddWithHostAuthor()
    {
        var (s, t) = await ApprovedHost();
        t.SentMessages.Clear();
        var a = HostAnn() with { Author = ParticipantRole.Viewer }; // author is forced to the local role
        Assert.Equal(ApplyResult.Applied, await s.AddAnnotation(a));
        var m = AnnotationOpMessage.Deserialize(t.SentMessages.Single().Data);
        Assert.Equal(CollabRole.Host, m.AuthorRole);
        Assert.Equal(AnnotationOpKind.Add, m.Op);
        Assert.Equal(ParticipantRole.Host, s.Annotations.Get(a.Id)!.Author);
    }

    // ---- host: timeline hygiene ----

    [Fact]
    public async Task Host_LaserAddRemoveLogged_UpdatesNeverLogged()
    {
        var (s, t) = await ApprovedHost();
        var laser = AddOp(CollabRole.Viewer, shape: 6);
        t.RaiseMessageReceived(Ann(laser));
        var upd = AddOp(CollabRole.Viewer, laser.Id, shape: 6); upd.Op = AnnotationOpKind.Update;
        for (int i = 0; i < 5; i++) t.RaiseMessageReceived(Ann(upd));
        var stroke = AddOp(CollabRole.Viewer);
        t.RaiseMessageReceived(Ann(stroke));
        var supd = AddOp(CollabRole.Viewer, stroke.Id); supd.Op = AnnotationOpKind.Update;
        t.RaiseMessageReceived(Ann(supd));
        t.RaiseMessageReceived(Ann(AnnotationOpMessage.Remove(laser.Id)));

        var collab = s.Timeline.Snapshot().Where(e => e.Kind is SessionEventKind.AnnotationAdded or SessionEventKind.AnnotationRemoved).ToList();
        Assert.Equal(3, collab.Count); // laser add, stroke add, laser remove
        Assert.Equal("Laser", collab[0].Fields["shape"]);
        Assert.Equal("Laser", collab[2].Fields["shape"]);
        Assert.Equal(3 + s.Timeline.Snapshot().Count(e => e.Kind != SessionEventKind.AnnotationAdded && e.Kind != SessionEventKind.AnnotationRemoved),
            s.Timeline.Snapshot().Count);
        Assert.DoesNotContain(s.Timeline.Snapshot(), e => e.Kind == SessionEventKind.CollaborationMessageRejected);
        // The laser stays out of anything persistable.
        Assert.Single(s.Annotations.SnapshotPersistent());
    }

    [Fact]
    public async Task Host_Timeline_NeverContainsAnnotationTextOrBookmarkContent()
    {
        var (s, t) = await ApprovedHost();
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer, shape: 5, text: Secret)));
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, new BookmarkOpMessage
        {
            Op = BookmarkOpKind.Add, Id = Guid.NewGuid(), Frame = new WireFrameRef(0, 1, 1), AuthorRole = CollabRole.Viewer,
            UtcTicks = 5, Label = Secret + "-label", Note = Secret + "-note"
        }.Serialize()));
        await s.AddAnnotation(HostAnn(AnnotationShape.Text, Secret + "-host"));
        await s.AddBookmark(new Bookmark(Guid.NewGuid(), Frame, ParticipantRole.Host, DateTime.UtcNow, Secret, Secret, new[] { Secret }));
        Assert.Equal(2, s.Annotations.Count);
        Assert.Equal(2, s.Bookmarks.Count);
        foreach (var e in s.Timeline.Snapshot())
        {
            Assert.DoesNotContain(Secret, e.Message);
            Assert.All(e.Fields, kv => { Assert.DoesNotContain(Secret, kv.Key); Assert.DoesNotContain(Secret, kv.Value); });
        }
        var bm = s.Timeline.Snapshot().Where(e => e.Kind == SessionEventKind.BookmarkAdded).ToList();
        Assert.Equal(2, bm.Count);
        Assert.All(bm, e => Assert.Equal(SessionEventSensitivity.Personal, e.Sensitivity));
    }

    [Fact]
    public async Task Host_Freeze_AppliesAndLogs_AndHostSetFreezeSends()
    {
        var (s, t) = await ApprovedHost();
        FreezeState? seen = null;
        s.FreezeChanged += f => seen = f;
        t.RaiseMessageReceived(Wire(MessageType.FreezeFrame, new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(1, 2, 9), InitiatorRole = CollabRole.Viewer }.Serialize()));
        Assert.True(s.Freeze.IsFrozen);
        Assert.Equal(new FrameRef(1, FrameRefKind.RtpTimestamp, 9), s.Freeze.Frame);
        Assert.Equal(ParticipantRole.Viewer, s.Freeze.Initiator);
        Assert.True(seen!.Value.IsFrozen);

        t.SentMessages.Clear();
        Assert.Equal(ApplyResult.Applied, await s.SetFreeze(false));
        Assert.False(s.Freeze.IsFrozen);
        Assert.Equal(MessageType.FreezeFrame, t.SentMessages.Single().Type);
        Assert.Equal("0000000000000001", Convert.ToHexString(t.SentMessages.Single().Data).ToLowerInvariant());
        Assert.Equal(2, s.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.FreezeChanged));
        Assert.Equal(ApplyResult.Rejected_Malformed, await s.SetFreeze(true, null));
    }

    [Fact]
    public async Task Host_Bookmarks_AuthorOnly_NoHostException()
    {
        var (s, t) = await ApprovedHost();
        var id = Guid.NewGuid();
        BookmarkOpMessage Op(BookmarkOpKind k, CollabRole role = CollabRole.Viewer) => new()
        {
            Op = k, Id = id, Frame = new WireFrameRef(0, 1, 1), AuthorRole = role, UtcTicks = 5, Label = "l", Note = "n"
        };
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, Op(BookmarkOpKind.Add).Serialize()));
        Assert.Equal(1, s.Bookmarks.Count);
        Assert.Equal(ApplyResult.Rejected_NotAuthor, await s.RemoveBookmark(id));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, await s.UpdateBookmark(new Bookmark(id, Frame, ParticipantRole.Host, DateTime.UtcNow, "x", "", Array.Empty<string>())));
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, Op(BookmarkOpKind.Update).Serialize()));
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, Op(BookmarkOpKind.Remove).Serialize()));
        Assert.Equal(0, s.Bookmarks.Count);
        var kinds = Kinds(s.Timeline);
        Assert.Contains(SessionEventKind.BookmarkAdded, kinds);
        Assert.Contains(SessionEventKind.BookmarkUpdated, kinds);
        Assert.Contains(SessionEventKind.BookmarkRemoved, kinds);
    }

    // ---- viewer ----

    private static (ViewerSession v, FakeSessionTransport t) AckedViewer(PeerFeatures ours = All, PeerFeatures hosts = All)
    {
        var t = new FakeSessionTransport { IsConnected = true };
        var v = new ViewerSession(() => t, Hello(ours));
        t.RaiseConnected();
        t.RaiseMessageReceived(Wire(MessageType.HelloAck, Hello(hosts).Serialize()));
        t.SentMessages.Clear();
        return (v, t);
    }

    private static Annotation ViewerAnn() =>
        new(Guid.NewGuid(), ParticipantRole.Viewer, Frame, AnnotationShape.Arrow, 2, 3, null, new[] { (0.1f, 0.1f), (0.9f, 0.9f) }, "");

    [Fact]
    public async Task Viewer_Add_AppliesOptimistically_AndSends()
    {
        var (v, t) = AckedViewer();
        var a = ViewerAnn();
        Assert.Equal(ApplyResult.Applied, await v.AddAnnotationAsync(a));
        Assert.Equal(1, v.Annotations.Count);
        var sent = t.SentMessages.Single();
        Assert.Equal(MessageType.AnnotationOp, sent.Type);
        var m = AnnotationOpMessage.Deserialize(sent.Data);
        Assert.Equal(CollabRole.Viewer, m.AuthorRole);
        Assert.Equal(a.Id, m.Id);
        Assert.Contains(SessionEventKind.AnnotationAdded, Kinds(v.Timeline));
    }

    [Fact]
    public async Task Viewer_Unavailable_WhenNotNegotiated_NothingAppliedOrSent()
    {
        var (v, t) = AckedViewer(All, PeerFeatures.None);
        Assert.Equal(ApplyResult.Rejected_Unavailable, await v.AddAnnotationAsync(ViewerAnn()));
        Assert.Equal(0, v.Annotations.Count);
        Assert.Empty(t.SentMessages);
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Host)));
        Assert.Equal(0, v.Annotations.Count);

        var t2 = new FakeSessionTransport { IsConnected = true };
        var v2 = new ViewerSession(() => t2, Hello(All));
        Assert.Equal(ApplyResult.Rejected_Unavailable, await v2.AddAnnotationAsync(ViewerAnn())); // before HelloAck
    }

    [Fact]
    public async Task Viewer_HostRemoveAndClear_Reconcile()
    {
        var (v, t) = AckedViewer();
        var a = ViewerAnn();
        await v.AddAnnotationAsync(a);
        var b = ViewerAnn();
        await v.AddAnnotationAsync(b);
        t.RaiseMessageReceived(Ann(AnnotationOpMessage.Remove(a.Id))); // host may remove any
        Assert.Null(v.Annotations.Get(a.Id));
        Assert.NotNull(v.Annotations.Get(b.Id));
        t.RaiseMessageReceived(Ann(AnnotationOpMessage.ClearAll()));
        Assert.Equal(0, v.Annotations.Count);
    }

    [Fact]
    public async Task Viewer_CannotTouchHostAnnotation_AndSpoofRejected()
    {
        var (v, t) = AckedViewer();
        var host = AddOp(CollabRole.Host);
        t.RaiseMessageReceived(Ann(host));
        Assert.Equal(ParticipantRole.Host, v.Annotations.Get(host.Id)!.Author);
        Assert.Equal(ApplyResult.Rejected_NotAuthor, await v.RemoveAnnotationAsync(host.Id));
        Assert.Empty(t.SentMessages);
        t.RaiseMessageReceived(Ann(AddOp(CollabRole.Viewer))); // host claiming viewer role
        Assert.Equal(1, v.Annotations.Count);
        Assert.Single(v.Timeline.Snapshot(), e => e.Kind == SessionEventKind.CollaborationMessageRejected);
    }

    [Fact]
    public async Task Viewer_Freeze_Bookmarks()
    {
        var (v, t) = AckedViewer();
        Assert.Equal(ApplyResult.Applied, await v.SetFreezeAsync(true, Frame));
        Assert.Equal(ParticipantRole.Viewer, v.Freeze.Initiator);
        var f = FreezeFrameMessage.Deserialize(t.SentMessages.Single().Data);
        Assert.True(f.IsOn);
        Assert.Equal(CollabRole.Viewer, f.InitiatorRole);

        var b = new Bookmark(Guid.NewGuid(), Frame, ParticipantRole.Viewer, DateTime.UtcNow, "lab", "note", new[] { "tag" });
        Assert.Equal(ApplyResult.Applied, await v.AddBookmarkAsync(b));
        Assert.Equal(new[] { "tag" }, v.Bookmarks.Get(b.Id)!.Tags);
        // Peer update keeps local-only tags and is author-checked (host cannot edit the viewer's).
        t.RaiseMessageReceived(Wire(MessageType.BookmarkOp, new BookmarkOpMessage
        {
            Op = BookmarkOpKind.Update, Id = b.Id, Frame = new WireFrameRef(0, 1, 42), AuthorRole = CollabRole.Host, UtcTicks = 1
        }.Serialize()));
        Assert.Equal("lab", v.Bookmarks.Get(b.Id)!.Label);
        Assert.Equal(ApplyResult.Applied, await v.RemoveBookmarkAsync(b.Id));
    }
}
