using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.Tests.Collaboration;

public class CollaborationMessageTests
{
    private static readonly Guid Id = new("00112233-4455-6677-8899-aabbccddeeff");

    private static AnnotationOpMessage Stroke(int points = 2) => new()
    {
        Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Viewer, Frame = new WireFrameRef(0, 1, 1),
        Shape = 1, ColorIndex = 0, WidthPx = 2,
        Points = Enumerable.Range(0, points).Select(_ => (0.5f, 0.5f)).ToArray()
    };

    private static void Malformed(Action a) => Assert.ThrowsAny<Exception>(a);

    // Offsets in an add/update with no pose: op0 id1-16 role17 frame18-23 shape24 color25 width26 flags27 count28-29.
    private static byte[] Patched(Action<byte[]> patch, AnnotationOpMessage? m = null)
    {
        var b = (m ?? Stroke()).Serialize();
        patch(b);
        return b;
    }

    [Fact]
    public void Annotation_RoundTrips_AllOps()
    {
        var m = Stroke(5);
        m.Pose = Enumerable.Range(0, 20).Select(i => (float)i).ToArray();
        var r = AnnotationOpMessage.Deserialize(m.Serialize());
        Assert.Equal(m.Id, r.Id);
        Assert.Equal(m.Points, r.Points);
        Assert.Equal(m.Pose, r.Pose);
        Assert.Equal(AnnotationOpKind.Remove, AnnotationOpMessage.Deserialize(AnnotationOpMessage.Remove(Id).Serialize()).Op);
        Assert.Equal(AnnotationOpKind.ClearAll, AnnotationOpMessage.Deserialize(AnnotationOpMessage.ClearAll().Serialize()).Op);
    }

    [Fact]
    public void Annotation_Bounds_PointCount()
    {
        var max = Stroke(4096);
        Assert.Equal(4096, AnnotationOpMessage.Deserialize(max.Serialize()).Points.Length);
        Malformed(() => Stroke(4097).Serialize());
        // Forge pointCount 4097 on the wire with enough bytes following.
        var b = Stroke(4097 > 0 ? 4096 : 0).Serialize().ToList();
        b[28] = 0x01; b[29] = 0x10; // 4097
        b.InsertRange(30, new byte[8]);
        Malformed(() => AnnotationOpMessage.Deserialize(b.ToArray()));
    }

    [Fact]
    public void Annotation_PointCount_BeyondBuffer_Throws()
    {
        var b = Patched(x => { x[28] = 0xff; x[29] = 0x0f; }); // 4095 points declared, 2 present
        Malformed(() => AnnotationOpMessage.Deserialize(b));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(255)]
    public void Annotation_Role_MustBe1Or2(byte role)
    {
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[17] = role)));
    }

    [Fact]
    public void Annotation_BadFrameKind_ShapeColorFlags_Throw()
    {
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[19] = 0)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[19] = 3)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[24] = 0)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[24] = 7)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[25] = 6)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[27] = 4)));
        Malformed(() => AnnotationOpMessage.Deserialize(Patched(b => b[27] = 0x80)));
        // Palette edge is fine.
        AnnotationOpMessage.Deserialize(Patched(b => b[25] = 5));
        Malformed(() => { var m = Stroke(); m.ColorIndex = 6; m.Serialize(); });
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(-0.001f)]
    [InlineData(1.001f)]
    public void Annotation_Coordinates_MustBeFiniteAndInUnitRange(float bad)
    {
        var m = Stroke();
        m.Points = new[] { (bad, 0.5f) };
        Malformed(() => m.Serialize());
        var ok = Stroke(1).Serialize();
        BitConverter.GetBytes(bad).CopyTo(ok, 30);
        Malformed(() => AnnotationOpMessage.Deserialize(ok));
    }

    [Fact]
    public void Annotation_Coordinates_EdgesAllowed()
    {
        var m = Stroke();
        m.Points = new[] { (0f, 1f), (1f, 0f) };
        Assert.Equal(m.Points, AnnotationOpMessage.Deserialize(m.Serialize()).Points);
    }

    [Fact]
    public void Annotation_Text_Bounds()
    {
        AnnotationOpMessage Text(string t) => new()
        {
            Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host, Frame = new WireFrameRef(0, 1, 1),
            Shape = 5, Points = new[] { (0.5f, 0.5f) }, Text = t
        };
        Assert.Equal(new string('a', 120), AnnotationOpMessage.Deserialize(Text(new string('a', 120)).Serialize()).Text);
        Malformed(() => Text(new string('a', 121)).Serialize());
        // 120 four-byte characters = 480 bytes is the exact limit; 121 is over both.
        string emoji120 = string.Concat(Enumerable.Repeat("\U0001F600", 120));
        Assert.Equal(emoji120, AnnotationOpMessage.Deserialize(Text(emoji120).Serialize()).Text);
        Malformed(() => Text(emoji120 + "\U0001F600").Serialize());
        // 3-byte characters: 120 chars = 360 bytes OK.
        Assert.Equal(120, AnnotationOpMessage.Deserialize(Text(new string('€', 120)).Serialize()).Text.Length);

        // Forged wire: textLen 481 with bytes present, and a textLen that overruns the buffer.
        var wire = Text("a").Serialize().ToList();
        int lenAt = wire.Count - 3;
        wire[lenAt] = 0xe1; wire[lenAt + 1] = 0x01; // 481
        wire.AddRange(new byte[480]);
        Malformed(() => AnnotationOpMessage.Deserialize(wire.ToArray()));
        var overrun = Text("a").Serialize();
        overrun[overrun.Length - 3] = 50;
        Malformed(() => AnnotationOpMessage.Deserialize(overrun));
    }

    [Fact]
    public void Annotation_Text_Rules_ByShape()
    {
        var stroke = Stroke();
        stroke.Text = "x";
        Malformed(() => stroke.Serialize());
        var text2pts = new AnnotationOpMessage
        {
            Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host, Frame = new WireFrameRef(0, 1, 1),
            Shape = 5, Points = new[] { (0f, 0f), (1f, 1f) }
        };
        Malformed(() => text2pts.Serialize());
        var laserEmpty = new AnnotationOpMessage
        {
            Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host, Frame = new WireFrameRef(0, 1, 1), Shape = 6
        };
        Malformed(() => laserEmpty.Serialize());
    }

    [Fact]
    public void Annotation_InvalidUtf8_Throws()
    {
        var m = new AnnotationOpMessage
        {
            Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host, Frame = new WireFrameRef(0, 1, 1),
            Shape = 5, Points = new[] { (0.5f, 0.5f) }, Text = "ab"
        };
        var b = m.Serialize();
        b[^1] = 0xff;
        Malformed(() => AnnotationOpMessage.Deserialize(b));
    }

    [Fact]
    public void Annotation_Truncated_AtEveryLength_Throws()
    {
        var full = Stroke(3).Serialize();
        for (int n = 0; n < full.Length; n++)
        {
            var cut = full.Take(n).ToArray();
            Malformed(() => AnnotationOpMessage.Deserialize(cut));
        }
        var rem = AnnotationOpMessage.Remove(Id).Serialize();
        for (int n = 0; n < rem.Length; n++)
        {
            var cut = rem.Take(n).ToArray();
            Malformed(() => AnnotationOpMessage.Deserialize(cut));
        }
    }

    [Fact]
    public void Annotation_TrailingBytes_AndUnknownOp_Throw()
    {
        Malformed(() => AnnotationOpMessage.Deserialize(Stroke().Serialize().Append((byte)0).ToArray()));
        Malformed(() => AnnotationOpMessage.Deserialize(new byte[] { 4, 0 }));
        Malformed(() => AnnotationOpMessage.Deserialize(AnnotationOpMessage.Remove(Id).Serialize().Append((byte)0).ToArray()));
        Malformed(() => AnnotationOpMessage.Deserialize(new byte[] { 0 }));
        Malformed(() => AnnotationOpMessage.Deserialize(new byte[] { 5 }));
        Malformed(() => AnnotationOpMessage.Deserialize(Array.Empty<byte>()));
    }

    [Fact]
    public void Annotation_Laser_IsEphemeralOnWire_EvenWhenFlagClear()
    {
        var m = new AnnotationOpMessage
        {
            Op = AnnotationOpKind.Add, Id = Id, AuthorRole = CollabRole.Host, Frame = new WireFrameRef(0, 1, 1),
            Shape = 6, Points = new[] { (0.1f, 0.1f) }
        };
        var b = m.Serialize();
        Assert.Equal(2, b[27]);
        b[27] = 0; // a peer that forgot the flag
        Assert.True(AnnotationOpMessage.Deserialize(b).Ephemeral);
        // And bit1 on a non-laser shape is accepted and carried (ignored by receivers in this revision).
        var s = Stroke(); s.Ephemeral = true;
        Assert.True(AnnotationOpMessage.Deserialize(s.Serialize()).Ephemeral);
    }

    // ---- FreezeFrame ----

    [Fact]
    public void Freeze_RoundTrips_AndIsFixed8Bytes()
    {
        var m = new FreezeFrameMessage { IsOn = true, Frame = new WireFrameRef(2, 2, 123456), InitiatorRole = CollabRole.Viewer };
        var b = m.Serialize();
        Assert.Equal(8, b.Length);
        var r = FreezeFrameMessage.Deserialize(b);
        Assert.True(r.IsOn);
        Assert.Equal(m.Frame, r.Frame);
        Assert.Equal(CollabRole.Viewer, r.InitiatorRole);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0100012a000000")]
    [InlineData("0100012a0000000100")]
    [InlineData("0200012a00000001")]
    [InlineData("0100012a00000000")]
    [InlineData("0100012a00000003")]
    [InlineData("0100002a00000001")]
    [InlineData("0100032a00000001")]
    public void Freeze_Malformed_Throws(string hex)
    {
        Malformed(() => FreezeFrameMessage.Deserialize(Convert.FromHexString(hex)));
    }

    // ---- BookmarkOp ----

    private static BookmarkOpMessage Bm(string label = "l", string note = "n") => new()
    {
        Op = BookmarkOpKind.Add, Id = Id, Frame = new WireFrameRef(0, 1, 9), AuthorRole = CollabRole.Host,
        UtcTicks = DateTime.UtcNow.Ticks, Label = label, Note = note
    };

    [Fact]
    public void Bookmark_RoundTrips()
    {
        var m = Bm("café", "note \U0001F600");
        var r = BookmarkOpMessage.Deserialize(m.Serialize());
        Assert.Equal(m.Label, r.Label);
        Assert.Equal(m.Note, r.Note);
        Assert.Equal(m.UtcTicks, r.UtcTicks);
        Assert.Equal(m.Frame, r.Frame);
        Assert.Equal(CollabRole.Host, r.AuthorRole);
    }

    [Fact]
    public void Bookmark_Bounds_LabelAndNote()
    {
        Assert.Equal(80, BookmarkOpMessage.Deserialize(Bm(new string('a', 80)).Serialize()).Label.Length);
        Malformed(() => Bm(new string('a', 81)).Serialize());
        string label4 = string.Concat(Enumerable.Repeat("\U0001F600", 80)); // 320 bytes exactly
        Assert.Equal(label4, BookmarkOpMessage.Deserialize(Bm(label4).Serialize()).Label);
        Assert.Equal(2000, BookmarkOpMessage.Deserialize(Bm("l", new string('b', 2000)).Serialize()).Note.Length);
        Malformed(() => Bm("l", new string('b', 2001)).Serialize());
        string note4 = string.Concat(Enumerable.Repeat("\U0001F600", 2000)); // 8000 bytes exactly
        Assert.Equal(note4, BookmarkOpMessage.Deserialize(Bm("l", note4).Serialize()).Note);

        // Forged declared lengths above the stated maxima, with bytes present.
        var wire = Bm("a", "").Serialize().ToList();
        int labelLenAt = 1 + 16 + 6 + 1 + 8;
        wire[labelLenAt] = 0x41; wire[labelLenAt + 1] = 0x01; // 321
        wire.InsertRange(labelLenAt + 2, new byte[320]);
        Malformed(() => BookmarkOpMessage.Deserialize(wire.ToArray()));
    }

    [Fact]
    public void Bookmark_Truncated_TrailingAndBadFields_Throw()
    {
        var full = Bm("abc", "def").Serialize();
        for (int n = 0; n < full.Length; n++)
        {
            var cut = full.Take(n).ToArray();
            Malformed(() => BookmarkOpMessage.Deserialize(cut));
        }
        Malformed(() => BookmarkOpMessage.Deserialize(full.Append((byte)0).ToArray()));
        var role = (byte[])full.Clone(); role[1 + 16 + 6] = 0;
        Malformed(() => BookmarkOpMessage.Deserialize(role));
        var kind = (byte[])full.Clone(); kind[1 + 16 + 1] = 0;
        Malformed(() => BookmarkOpMessage.Deserialize(kind));
        var op = (byte[])full.Clone(); op[0] = 4;
        Malformed(() => BookmarkOpMessage.Deserialize(op));
        var ticks = (byte[])full.Clone();
        BitConverter.GetBytes(-1L).CopyTo(ticks, 1 + 16 + 6 + 1);
        Malformed(() => BookmarkOpMessage.Deserialize(ticks));
        Malformed(() => BookmarkOpMessage.Deserialize(BookmarkOpMessage.Remove(Id).Serialize().Append((byte)0).ToArray()));
    }

    // ---- Hello Features ----

    [Fact]
    public void Hello_FourBytes_MeansNoFeatures_AndStaysFourBytes()
    {
        var h = HelloMessage.Deserialize(new byte[] { 2, 1, 3, 1 });
        Assert.Equal(PeerFeatures.None, h.Features);
        Assert.Equal(4, h.Serialize().Length);
    }

    [Fact]
    public void Hello_FiveBytes_ParsesFeatures_AndMasksReservedBits()
    {
        Assert.Equal(PeerFeatures.Annotations | PeerFeatures.Bookmarks, HelloMessage.Deserialize(new byte[] { 2, 1, 3, 1, 5 }).Features);
        Assert.Equal(PeerFeatures.None, HelloMessage.Deserialize(new byte[] { 2, 1, 3, 1, 0xF0 }).Features);
        Assert.Equal(PeerFeatures.AiCopilot | PeerFeatures.FreezeFrame, HelloMessage.Deserialize(new byte[] { 2, 1, 3, 1, 0xFA }).Features);
        // Reserved bits are never sent, and a reserved-only value serializes as the 4-byte form.
        var h = new HelloMessage { ProtocolVersion = 2, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1, Features = (PeerFeatures)0xF3 };
        Assert.Equal(new byte[] { 2, 1, 1, 1, 3 }, h.Serialize());
        h.Features = (PeerFeatures)0xF0;
        Assert.Equal(4, h.Serialize().Length);
    }

    [Fact]
    public void Hello_BothSupport_NeedsBothSides()
    {
        var a = new HelloMessage { Features = PeerFeatures.Annotations };
        var b = new HelloMessage { Features = PeerFeatures.Annotations | PeerFeatures.Bookmarks };
        Assert.True(HelloMessage.BothSupport(a, b, PeerFeatures.Annotations));
        Assert.False(HelloMessage.BothSupport(a, b, PeerFeatures.Bookmarks));
        Assert.False(HelloMessage.BothSupport(a, null, PeerFeatures.Annotations));
    }
}
