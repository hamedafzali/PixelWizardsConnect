using System;
using System.Linq;
using PixelWizard.Core.Collaboration;
using Xunit;

namespace PixelWizard.Tests.Collaboration;

public class AnnotationGestureTests
{
    private static readonly FrameRef Frame = new(1, FrameRefKind.SequenceNumber, 42);
    private static readonly ScreenRect Rect = new(100, 50, 400, 200);

    private static AnnotationGesture G(AnnotationShape s) => new(s, 2, 4, Frame);

    [Fact]
    public void Normalize_MapsIntoTheImageRectAndClampsToZeroOne()
    {
        Assert.Equal((0.5f, 0.5f), AnnotationGesture.Normalize(300, 150, Rect));
        Assert.Equal((0f, 0f), AnnotationGesture.Normalize(-50, 0, Rect));
        Assert.Equal((1f, 1f), AnnotationGesture.Normalize(9999, 9999, Rect));
    }

    [Theory]
    [InlineData(AnnotationShape.Arrow)]
    [InlineData(AnnotationShape.Rectangle)]
    [InlineData(AnnotationShape.Ellipse)]
    public void TwoPointShapes_UseStartAndEnd(AnnotationShape shape)
    {
        var g = G(shape);
        Assert.True(g.Begin(100, 50, Rect));
        g.Move(200, 100);
        g.Move(500, 250);
        var a = g.End(500, 250)!;
        Assert.Equal(shape, a.Shape);
        Assert.Equal(new[] { (0f, 0f), (1f, 1f) }, a.Points);
        Assert.Equal(ParticipantRole.Viewer, a.Author);
        Assert.Equal(Frame, a.Frame);
        Assert.Equal((byte)2, a.ColorIndex);
        Assert.Equal((byte)4, a.WidthPx);
        Assert.Null(a.Validate());
    }

    [Fact]
    public void TwoPointShape_WithNoMovement_IsAClickAndProducesNothing()
    {
        var g = G(AnnotationShape.Arrow);
        g.Begin(150, 80, Rect);
        Assert.Null(g.End(150, 80));
    }

    [Fact]
    public void Stroke_CollectsPointsAndDropsRepeats()
    {
        var g = G(AnnotationShape.Stroke);
        g.Begin(100, 50, Rect);
        g.Move(100, 50);
        g.Move(200, 100);
        g.Move(300, 150);
        var a = g.End(300, 150)!;
        Assert.Equal(3, a.Points.Count);
        Assert.Null(a.Validate());
    }

    [Fact]
    public void Stroke_IsCappedAtMaxPoints()
    {
        var g = G(AnnotationShape.Stroke);
        g.Begin(100, 50, Rect);
        for (int i = 1; i < CollaborationLimits.MaxPoints + 500; i++) g.Move(100 + (i % 390), 50 + (i % 190) + (i / 400.0));
        var a = g.End(300, 150)!;
        Assert.Equal(CollaborationLimits.MaxPoints, a.Points.Count);
        Assert.Null(a.Validate());
    }

    [Fact]
    public void OutOfRectPointer_IsClampedSoTheMarkValidates()
    {
        var g = G(AnnotationShape.Rectangle);
        g.Begin(-1000, -1000, Rect);
        var a = g.End(10_000, 10_000)!;
        Assert.All(a.Points, p => Assert.InRange(p.X, 0f, 1f));
        Assert.Null(a.Validate());
    }

    [Fact]
    public void ZeroSizedImageRect_StartsNothing()
    {
        Assert.False(G(AnnotationShape.Stroke).Begin(1, 1, new ScreenRect(0, 0, 0, 0)));
    }

    [Fact]
    public void Text_PlacesAnAnchorThenCommitsTrimmedText()
    {
        var g = G(AnnotationShape.Text);
        g.Begin(300, 150, Rect);
        Assert.True(g.AwaitingText);
        Assert.Equal((0.5f, 0.5f), g.TextAnchor);
        Assert.Null(g.End(300, 150)); // releasing does not finish text
        var a = g.CommitText("  look here  ")!;
        Assert.Equal(AnnotationShape.Text, a.Shape);
        Assert.Equal("look here", a.Text);
        Assert.Single(a.Points);
        Assert.Null(a.Validate());
    }

    [Fact]
    public void Text_IsLimitedTo120CodePoints_NotUtf16Units()
    {
        var g = G(AnnotationShape.Text);
        g.Begin(300, 150, Rect);
        var a = g.CommitText(string.Concat(Enumerable.Repeat("\U0001F600", 200)))!;
        Assert.Equal(CollaborationLimits.MaxTextChars, CollaborationLimits.CharCount(a.Text));
        Assert.Null(a.Validate());
    }

    [Fact]
    public void Text_Empty_OrCancelled_ProducesNothing()
    {
        var g = G(AnnotationShape.Text);
        g.Begin(300, 150, Rect);
        Assert.Null(g.CommitText("   "));
        g.Begin(300, 150, Rect);
        g.Cancel();
        Assert.False(g.AwaitingText);
        Assert.Null(g.CommitText("x"));
    }

    [Fact]
    public void Laser_IsEphemeral()
    {
        var g = G(AnnotationShape.Laser);
        g.Begin(100, 50, Rect);
        g.Move(200, 100);
        var a = g.End(250, 120)!;
        Assert.True(a.IsEphemeral);
        Assert.Null(a.Validate());
    }

    [Fact]
    public void Preview_ShowsTheMarkInProgress()
    {
        var g = G(AnnotationShape.Arrow);
        Assert.Null(g.Preview);
        g.Begin(100, 50, Rect);
        g.Move(200, 100);
        Assert.Equal(2, g.Preview!.Points.Count);
        g.Cancel();
        Assert.Null(g.Preview);
    }
}
