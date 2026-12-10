using System;
using System.Collections.Generic;
using System.Linq;
using PixelWizard.Core.Collaboration;
using Xunit;

namespace PixelWizard.Tests.Collaboration;

public class CollaborationModelTests
{
    internal static readonly FrameRef Frame = new(0, FrameRefKind.SequenceNumber, 42);

    internal static Annotation Ann(ParticipantRole author, Guid? id = null, AnnotationShape shape = AnnotationShape.Stroke,
        byte color = 0, string text = "", IReadOnlyList<(float X, float Y)>? points = null) =>
        new(id ?? Guid.NewGuid(), author, Frame, shape, color, 3, null,
            points ?? (shape == AnnotationShape.Text ? new[] { (0.5f, 0.5f) } : new[] { (0.1f, 0.2f), (0.3f, 0.4f) }), text);

    [Fact]
    public void Add_DuplicateId_IsRejected()
    {
        var board = new AnnotationBoard();
        var a = Ann(ParticipantRole.Viewer);
        Assert.Equal(ApplyResult.Applied, board.Add(a, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_Duplicate, board.Add(a, ParticipantRole.Viewer));
        Assert.Equal(1, board.Count);
    }

    [Fact]
    public void Add_ActorMustBeAuthor()
    {
        var board = new AnnotationBoard();
        Assert.Equal(ApplyResult.Rejected_NotAuthor, board.Add(Ann(ParticipantRole.Host), ParticipantRole.Viewer));
        Assert.Equal(0, board.Count);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(255)]
    public void Add_ColorIndexOutOfRange_IsMalformed(byte color)
    {
        var board = new AnnotationBoard();
        Assert.Equal(ApplyResult.Rejected_Malformed, board.Add(Ann(ParticipantRole.Viewer, color: color), ParticipantRole.Viewer));
    }

    [Fact]
    public void Add_BadCoordinate_IsMalformed()
    {
        var board = new AnnotationBoard();
        var a = Ann(ParticipantRole.Viewer, points: new[] { (1.5f, 0f) });
        Assert.Equal(ApplyResult.Rejected_Malformed, board.Add(a, ParticipantRole.Viewer));
    }

    [Fact]
    public void Ownership_Matrix()
    {
        var board = new AnnotationBoard();
        var host = Ann(ParticipantRole.Host);
        var viewer = Ann(ParticipantRole.Viewer);
        board.Add(host, ParticipantRole.Host);
        board.Add(viewer, ParticipantRole.Viewer);

        // Viewer can't update or remove the host's.
        Assert.Equal(ApplyResult.Rejected_NotAuthor, board.Update(host with { ColorIndex = 1 }, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, board.Update(host with { Author = ParticipantRole.Viewer, ColorIndex = 1 }, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, board.Remove(host.Id, ParticipantRole.Viewer));
        // Host can't update the viewer's, but can remove it.
        Assert.Equal(ApplyResult.Rejected_NotAuthor, board.Update(viewer with { ColorIndex = 1 }, ParticipantRole.Host));
        // Authors can update their own.
        Assert.Equal(ApplyResult.Applied, board.Update(viewer with { ColorIndex = 2 }, ParticipantRole.Viewer));
        Assert.Equal(2, board.Get(viewer.Id)!.ColorIndex);
        Assert.Equal(ApplyResult.Applied, board.Remove(viewer.Id, ParticipantRole.Host));
        Assert.Null(board.Get(viewer.Id));
        Assert.NotNull(board.Get(host.Id));
        Assert.Equal(ApplyResult.Rejected_Unknown, board.Remove(viewer.Id, ParticipantRole.Host));
        Assert.Equal(ApplyResult.Rejected_Unknown, board.Update(viewer, ParticipantRole.Viewer));
    }

    [Theory]
    [InlineData(ParticipantRole.Host)]
    [InlineData(ParticipantRole.Viewer)]
    public void ClearAll_ByEitherRole_RemovesEverything(ParticipantRole actor)
    {
        var board = new AnnotationBoard();
        board.Add(Ann(ParticipantRole.Host), ParticipantRole.Host);
        board.Add(Ann(ParticipantRole.Viewer), ParticipantRole.Viewer);
        int changed = 0;
        board.Changed += () => changed++;
        Assert.Equal(ApplyResult.Applied, board.ClearAll(actor));
        Assert.Equal(0, board.Count);
        Assert.Equal(1, changed);
    }

    [Fact]
    public void Changed_RaisedOnApply_NotOnReject()
    {
        var board = new AnnotationBoard();
        int changed = 0;
        board.Changed += () => changed++;
        var a = Ann(ParticipantRole.Viewer);
        board.Add(a, ParticipantRole.Viewer);
        board.Add(a, ParticipantRole.Viewer);
        board.Remove(a.Id, ParticipantRole.Host);
        Assert.Equal(2, changed);
    }

    [Fact]
    public void Laser_IsEphemeral_AndNeverPersisted()
    {
        var board = new AnnotationBoard();
        var laser = Ann(ParticipantRole.Viewer, shape: AnnotationShape.Laser);
        var stroke = Ann(ParticipantRole.Viewer);
        board.Add(laser, ParticipantRole.Viewer);
        board.Add(stroke, ParticipantRole.Viewer);
        Assert.True(laser.IsEphemeral);
        Assert.False(stroke.IsEphemeral);
        Assert.Equal(2, board.Snapshot().Count);
        Assert.Equal(new[] { stroke.Id }, board.SnapshotPersistent().Select(a => a.Id));
    }

    [Fact]
    public void Text_TooLong_IsMalformed_AndTextOnNonTextShape_IsMalformed()
    {
        var board = new AnnotationBoard();
        Assert.Equal(ApplyResult.Applied, board.Add(Ann(ParticipantRole.Viewer, shape: AnnotationShape.Text, text: new string('a', 120)), ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_Malformed, board.Add(Ann(ParticipantRole.Viewer, shape: AnnotationShape.Text, text: new string('a', 121)), ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_Malformed, board.Add(Ann(ParticipantRole.Viewer, text: "x"), ParticipantRole.Viewer));
    }

    [Fact]
    public void ScreenSpaceResolver_MapsIntoRect_IgnoringPose()
    {
        var r = new ScreenSpaceResolver();
        var rect = new ScreenRect(100, 50, 200, 100);
        var pose = Pose.Create(new float[16], new float[4]);
        var a = Ann(ParticipantRole.Host) with { Pose = pose };
        Assert.Equal((100d, 50d), r.Resolve(a, (0f, 0f), rect));
        Assert.Equal((300d, 150d), r.Resolve(a, (1f, 1f), rect));
        Assert.Equal((200d, 100d), r.Resolve(a, (0.5f, 0.5f), rect));
        Assert.Equal(r.Resolve(a, (0.25f, 0.75f), rect), r.Resolve(a with { Pose = null }, (0.25f, 0.75f), rect));
    }

    [Fact]
    public void Pose_HasValueSemantics()
    {
        var t = Enumerable.Range(0, 16).Select(i => (float)i).ToArray();
        var i4 = new float[] { 1, 2, 3, 4 };
        var a = Pose.Create(t, i4);
        t[0] = 99;
        var b = Pose.Create(Enumerable.Range(0, 16).Select(i => (float)i).ToArray(), new float[] { 1, 2, 3, 4 });
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, Pose.Create(new float[16], i4));
        Assert.Throws<ArgumentException>(() => Pose.Create(new float[15], i4));
    }

    [Fact]
    public void FreezeState_Off_And_On()
    {
        Assert.False(FreezeState.Off.IsFrozen);
        var on = FreezeState.On(Frame, ParticipantRole.Host);
        Assert.True(on.IsFrozen);
        Assert.Equal(Frame, on.Frame);
        Assert.Equal(ParticipantRole.Host, on.Initiator);
    }

    private static Bookmark Bm(ParticipantRole author, string label = "l", string note = "n") =>
        new(Guid.NewGuid(), Frame, author, DateTime.UtcNow, label, note, new[] { "t" });

    [Fact]
    public void BookmarkBook_AuthorOnly_NoHostException()
    {
        var book = new BookmarkBook();
        var b = Bm(ParticipantRole.Viewer);
        Assert.Equal(ApplyResult.Applied, book.Add(b, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_Duplicate, book.Add(b, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, book.Update(b with { Label = "x" }, ParticipantRole.Host));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, book.Remove(b.Id, ParticipantRole.Host));
        Assert.Equal(ApplyResult.Applied, book.Update(b with { Label = "x" }, ParticipantRole.Viewer));
        Assert.Equal("x", book.Get(b.Id)!.Label);
        Assert.Equal(ApplyResult.Applied, book.Remove(b.Id, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_Unknown, book.Remove(b.Id, ParticipantRole.Viewer));
        Assert.Equal(ApplyResult.Rejected_NotAuthor, book.Add(Bm(ParticipantRole.Host), ParticipantRole.Viewer));
    }

    [Fact]
    public void BookmarkBook_LengthLimits()
    {
        var book = new BookmarkBook();
        Assert.Equal(ApplyResult.Applied, book.Add(Bm(ParticipantRole.Host, new string('a', 80), new string('b', 2000)), ParticipantRole.Host));
        Assert.Equal(ApplyResult.Rejected_Malformed, book.Add(Bm(ParticipantRole.Host, new string('a', 81)), ParticipantRole.Host));
        Assert.Equal(ApplyResult.Rejected_Malformed, book.Add(Bm(ParticipantRole.Host, "a", new string('b', 2001)), ParticipantRole.Host));
    }
}
