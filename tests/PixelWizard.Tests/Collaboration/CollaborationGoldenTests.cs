using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.Tests.Collaboration;

/// <summary>
/// Hand-derived byte vectors from docs/PROTOCOL.md. The literals below are the source of truth and are
/// also asserted equal to tests/fixtures/collab/*.hex, which the browser JS tests share.
/// </summary>
public class CollaborationGoldenTests
{
    private static readonly Guid Id = new("00112233-4455-6677-8899-aabbccddeeff");
    private const string IdHex = "00112233445566778899aabbccddeeff";
    private const long Ticks = 638000000000000000;

    private static byte[] Hex(string h) => Convert.FromHexString(h);

    private static float[] IdentityPose() => new float[]
    {
        1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 1f, 2f, 0.5f, 0.5f
    };

    private static readonly (string Name, string Hex, Func<byte[]> Build)[] Cases =
    {
        ("annotation-add-arrow-viewer",
            "01" + IdHex + "02" + "00012a000000" + "02030400" + "0200" + "00000000" + "0000003f" + "0000803f" + "0000803e" + "0000",
            () => new AnnotationOpMessage
            {
                Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Viewer,
                Frame = new WireFrameRef(0, 1, 42), Shape = 2, ColorIndex = 3, WidthPx = 4,
                Points = new[] { (0f, 0.5f), (1f, 0.25f) }
            }.Serialize()),
        ("annotation-add-text-host-pose",
            "01" + IdHex + "01" + "010290" + "5f0100" + "05000201" +
            "0000803f000000000000000000000000" + "000000000000803f0000000000000000" +
            "00000000000000000000803f00000000" + "0000000000000000000000000000803f" +
            "0000803f000000400000003f0000003f" + "0100" + "0000003f0000003f" + "0200" + "4869",
            () => new AnnotationOpMessage
            {
                Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host,
                Frame = new WireFrameRef(1, 2, 90000), Shape = 5, ColorIndex = 0, WidthPx = 2,
                Pose = IdentityPose(), Points = new[] { (0.5f, 0.5f) }, Text = "Hi"
            }.Serialize()),
        ("annotation-add-laser-viewer",
            "0100112233445566778899aabbccddeeff020001070000000605060201000000803e0000403f0000",
            // Ephemeral left false: a laser is always ephemeral on the wire, so bit1 is still set.
            () => new AnnotationOpMessage
            {
                Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Viewer,
                Frame = new WireFrameRef(0, 1, 7), Shape = 6, ColorIndex = 5, WidthPx = 6,
                Points = new[] { (0.25f, 0.75f) }
            }.Serialize()),
        ("annotation-update-stroke-host",
            "02" + IdHex + "01" + "00012a000000" + "01010300" + "0300" +
            "0000000000000000" + "0000003f0000003f" + "0000803f0000803f" + "0000",
            () => new AnnotationOpMessage
            {
                Op = AnnotationOpKind.Update, Id = Id, AuthorRole = CollabRole.Host,
                Frame = new WireFrameRef(0, 1, 42), Shape = 1, ColorIndex = 1, WidthPx = 3,
                Points = new[] { (0f, 0f), (0.5f, 0.5f), (1f, 1f) }
            }.Serialize()),
        ("annotation-remove", "03" + IdHex, () => AnnotationOpMessage.Remove(Id).Serialize()),
        ("annotation-clear-all", "04", () => AnnotationOpMessage.ClearAll().Serialize()),
        ("freeze-on-host", "01" + "00012a000000" + "01",
            () => new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(0, 1, 42), InitiatorRole = CollabRole.Host }.Serialize()),
        ("freeze-off-viewer", "00" + "000000000000" + "02",
            // The frame is ignored for "off": a non-zero one is still written zero-filled.
            () => new FreezeFrameMessage { IsOn = false, Frame = new WireFrameRef(9, 9, 9), InitiatorRole = CollabRole.Viewer }.Serialize()),
        ("bookmark-add-viewer",
            "01" + IdHex + "000107000000" + "02" + "0000b3a69ea1da08" + "0300" + "427567" + "0200" + "6f6b",
            () => new BookmarkOpMessage
            {
                Op = BookmarkOpKind.Add, Id = Id, Frame = new WireFrameRef(0, 1, 7), AuthorRole = CollabRole.Viewer,
                UtcTicks = Ticks, Label = "Bug", Note = "ok"
            }.Serialize()),
        ("bookmark-update-unicode",
            "02" + IdHex + "000107000000" + "02" + "0000b3a69ea1da08" + "0500" + "636166c3a9" + "0000",
            () => new BookmarkOpMessage
            {
                Op = BookmarkOpKind.Update, Id = Id, Frame = new WireFrameRef(0, 1, 7), AuthorRole = CollabRole.Viewer,
                UtcTicks = Ticks, Label = "café", Note = ""
            }.Serialize()),
        ("bookmark-remove", "03" + IdHex, () => BookmarkOpMessage.Remove(Id).Serialize()),
        ("marker-add-host", IdHex + "0000b3a69ea1da08" + "0500" + "526570726f",
            () => new TimelineMarkerMessage { Id = Id, UtcTicks = Ticks, Text = "Repro" }.Serialize()),
        ("marker-unicode-viewer", IdHex + "0000b3a69ea1da08" + "0500" + "636166c3a9",
            () => new TimelineMarkerMessage { Id = Id, UtcTicks = Ticks, Text = "café" }.Serialize()),
        ("ai-consent-request-local-timeline", "0101" + "0600" + "4f6c6c616d61",
            () => new AiConsentRequestMessage { Scopes = 1, ProviderKind = 1, ProviderName = "Ollama" }.Serialize()),
        ("ai-consent-request-cloud-both", "0302" + "0f00" + "6170692e6578616d706c652e636f6d",
            () => new AiConsentRequestMessage { Scopes = 3, ProviderKind = 2, ProviderName = "api.example.com" }.Serialize()),
        ("ai-consent-decision-granted", "0101",
            () => new AiConsentDecisionMessage { Granted = true, ScopesGranted = 1 }.Serialize()),
        ("ai-consent-decision-denied", "0000",
            () => new AiConsentDecisionMessage { Granted = false, ScopesGranted = 0 }.Serialize()),
        ("ai-consent-revoked", "", () => AiConsentRevokedMessage.Serialize()),
        ("ai-context-timeline",
            "01" + "07000000" + "0200" + "38000000" +
            "31303a31353a303020417070726f7665643a2056696577657220617070726f7665640a31303a31353a303220446973636f6e6e6563746564",
            () => new AiContextMessage
            {
                Scope = 1, Seq = 7, RedactionCount = 2,
                Text = "10:15:00 Approved: Viewer approved\n10:15:02 Disconnected"
            }.Serialize()),
        ("ai-summary-offer", IdHex + "18000000" + "466978656420746865207072696e7465722071756575652e",
            () => new AiSummaryOfferMessage { Id = Id, Text = "Fixed the printer queue." }.Serialize()),
        ("hello-4byte-no-features", "02010301",
            () => new HelloMessage { ProtocolVersion = 2, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg | SupportedCodecs.H264, MaxConcurrentStreams = 1 }.Serialize()),
        ("hello-5byte-features", "0201030105",
            () => new HelloMessage
            {
                ProtocolVersion = 2, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg | SupportedCodecs.H264, MaxConcurrentStreams = 1,
                Features = PeerFeatures.Annotations | PeerFeatures.Bookmarks
            }.Serialize()),
    };

    public static IEnumerable<object[]> CaseNames() => Cases.Select(c => new object[] { c.Name });

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Serialize_MatchesHandWrittenBytes(string name)
    {
        var c = Cases.Single(x => x.Name == name);
        Assert.Equal(c.Hex, Convert.ToHexString(c.Build()).ToLowerInvariant());
    }

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Fixture_FileMatchesGolden(string name)
    {
        var c = Cases.Single(x => x.Name == name);
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Collab", name + ".hex");
        Assert.Equal(c.Hex, File.ReadAllText(path).Trim());
    }

    [Fact]
    public void Annotation_GoldenBytes_Deserialize_ToExpectedFields()
    {
        var m = AnnotationOpMessage.Deserialize(Hex(Cases.Single(c => c.Name == "annotation-add-text-host-pose").Hex));
        Assert.Equal(AnnotationOpKind.Add, m.Op);
        Assert.Equal(Id, m.Id);
        Assert.Equal(CollabRole.Host, m.AuthorRole);
        Assert.Equal(new WireFrameRef(1, 2, 90000), m.Frame);
        Assert.Equal(5, m.Shape);
        Assert.Equal(IdentityPose(), m.Pose);
        Assert.Equal(new[] { (0.5f, 0.5f) }, m.Points);
        Assert.Equal("Hi", m.Text);

        var laser = AnnotationOpMessage.Deserialize(Hex(Cases.Single(c => c.Name == "annotation-add-laser-viewer").Hex));
        Assert.True(laser.Ephemeral);
        Assert.Equal(CollabRole.Viewer, laser.AuthorRole);
    }

    [Fact]
    public void Bookmark_GoldenBytes_Deserialize_ToExpectedFields()
    {
        var m = BookmarkOpMessage.Deserialize(Hex(Cases.Single(c => c.Name == "bookmark-update-unicode").Hex));
        Assert.Equal(BookmarkOpKind.Update, m.Op);
        Assert.Equal("café", m.Label);
        Assert.Equal("", m.Note);
        Assert.Equal(Ticks, m.UtcTicks);
    }

    [Fact]
    public void Freeze_GoldenBytes_Deserialize()
    {
        var on = FreezeFrameMessage.Deserialize(Hex("0100012a00000001"));
        Assert.True(on.IsOn);
        Assert.Equal(new WireFrameRef(0, 1, 42), on.Frame);
        Assert.Equal(CollabRole.Host, on.InitiatorRole);
        // Off ignores the frame, even a junk one.
        var off = FreezeFrameMessage.Deserialize(Hex("0009090900000002"));
        Assert.False(off.IsOn);
        Assert.Equal(default, off.Frame);
    }

    [Fact]
    public void MessageTypes_HaveSpecValues_AndAreControlPlane()
    {
        Assert.Equal(90, (byte)MessageType.AnnotationOp);
        Assert.Equal(91, (byte)MessageType.FreezeFrame);
        Assert.Equal(100, (byte)MessageType.BookmarkOp);
        Assert.Equal(MessagePlane.Control, MessageType.AnnotationOp.GetPlane());
        Assert.Equal(MessagePlane.Control, MessageType.FreezeFrame.GetPlane());
        Assert.Equal(MessagePlane.Control, MessageType.BookmarkOp.GetPlane());
        Assert.Equal(101, (byte)MessageType.TimelineMarker);
        Assert.Equal(110, (byte)MessageType.AiConsentRequest);
        Assert.Equal(111, (byte)MessageType.AiConsentDecision);
        Assert.Equal(112, (byte)MessageType.AiConsentRevoked);
        Assert.Equal(113, (byte)MessageType.AiContext);
        Assert.Equal(114, (byte)MessageType.AiSummaryOffer);
        foreach (var t in new[] { MessageType.TimelineMarker, MessageType.AiConsentRequest, MessageType.AiConsentDecision,
                     MessageType.AiConsentRevoked, MessageType.AiContext, MessageType.AiSummaryOffer })
            Assert.Equal(MessagePlane.Control, t.GetPlane());
        Assert.False(Enum.IsDefined((MessageType)115));
    }

    [Fact]
    public void Classify_CollaborationTypes_AndExistingClassifiersStillIgnoreThem()
    {
        Assert.Equal(CollaborationDispatchAction.Annotation, MessageDispatch.ClassifyCollaboration(MessageType.AnnotationOp));
        Assert.Equal(CollaborationDispatchAction.Freeze, MessageDispatch.ClassifyCollaboration(MessageType.FreezeFrame));
        Assert.Equal(CollaborationDispatchAction.Bookmark, MessageDispatch.ClassifyCollaboration(MessageType.BookmarkOp));
        Assert.Equal(CollaborationDispatchAction.None, MessageDispatch.ClassifyCollaboration(MessageType.MouseMove));
        Assert.Equal(HostDispatchAction.Ignored, MessageDispatch.ClassifyForHost(MessageType.AnnotationOp));
        Assert.Equal(PeerFeatures.Bookmarks, MessageDispatch.RequiredFeature(CollaborationDispatchAction.Bookmark));
    }
}
