using PixelWizard.AvaloniaClient.Overlay;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class HostOverlayModelTests
{
    internal sealed class FakeSession : IOverlaySession
    {
        public AnnotationBoard Annotations { get; } = new();
        public FreezeState Freeze { get; set; } = FreezeState.Off;
        public bool IsApproved { get; set; } = true;
        public ISessionTimeline Timeline { get; } = new SessionTimeline();
        public int ClearCalls, UnfreezeCalls;
        public event Action? AnnotationsChanged;
        public event Action<FreezeState>? FreezeChanged;
        public event Action? Disconnected;

        public FakeSession() { Annotations.Changed += () => AnnotationsChanged?.Invoke(); }

        public Task<ApplyResult> ClearAllAnnotations()
        {
            ClearCalls++;
            Annotations.ClearAll(ParticipantRole.Host);
            return Task.FromResult(ApplyResult.Applied);
        }

        public Task<ApplyResult> SetFreeze(bool on, FrameRef? frame = null)
        {
            if (!on) UnfreezeCalls++;
            Freeze = on ? FreezeState.On(frame ?? new FrameRef(0, FrameRefKind.SequenceNumber, 1), ParticipantRole.Host) : FreezeState.Off;
            FreezeChanged?.Invoke(Freeze);
            return Task.FromResult(ApplyResult.Applied);
        }

        public void RaiseFreeze() => FreezeChanged?.Invoke(Freeze);
        public void RaiseDisconnected() => Disconnected?.Invoke();
    }

    private static Annotation Rect(float x1, float y1, float x2, float y2, byte color = 0, byte width = 3) =>
        new(Guid.NewGuid(), ParticipantRole.Viewer, new FrameRef(0, FrameRefKind.SequenceNumber, 1),
            AnnotationShape.Rectangle, color, width, null, new[] { (x1, y1), (x2, y2) }, "");

    private static Annotation Laser(float x, float y) =>
        new(Guid.NewGuid(), ParticipantRole.Viewer, new FrameRef(0, FrameRefKind.SequenceNumber, 1),
            AnnotationShape.Laser, 0, 4, null, new[] { (x, y) }, "");

    private static (HostOverlayModel Model, FakeSession Session) Make(Func<DateTime>? clock = null)
    {
        var session = new FakeSession();
        var model = new HostOverlayModel(utcNow: clock);
        model.Attach(session);
        return (model, session);
    }

    private static readonly ScreenRect Primary = new(0, 0, 1000, 500);

    [Fact]
    public void MapsNormalizedPointsToTheScreenRect()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.2f, 0.5f, 1.0f), ParticipantRole.Viewer);
        var frame = Assert.Single(model.Build(new[] { Primary }));
        var mark = Assert.Single(frame.Marks);
        Assert.Equal(100, mark.Points[0].X, 3);
        Assert.Equal(100, mark.Points[0].Y, 3);
        Assert.Equal(500, mark.Points[1].X, 3);
        Assert.Equal(500, mark.Points[1].Y, 3);
    }

    [Fact]
    public void AppliesMonitorOffsetsPerScreen()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.5f, 0.5f, 1f, 1f), ParticipantRole.Viewer);
        var left = new ScreenRect(-1920, 0, 1920, 1080);
        var right = new ScreenRect(1000, 200, 2000, 1000);
        var frames = model.Build(new[] { left, right });
        Assert.Equal(2, frames.Count);
        Assert.Equal((-960.0, 540.0), frames[0].Marks[0].Points[0]);
        Assert.Equal((0.0, 1080.0), frames[0].Marks[0].Points[1]);
        Assert.Equal((2000.0, 700.0), frames[1].Marks[0].Points[0]);
        Assert.Equal(left, frames[0].Screen);
        Assert.Equal(right, frames[1].Screen);
    }

    [Fact]
    public void EveryFrameCarriesTheFixedHelperLabel()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        Assert.Equal("Drawn by your helper", model.Build(new[] { Primary })[0].Label);
        model.HelperName = "Sam";
        Assert.Equal("Drawn by Sam", model.Build(new[] { Primary })[0].Label);
        model.HelperName = "  ";
        Assert.Equal("Drawn by your helper", model.Build(new[] { Primary })[0].Label);
    }

    [Fact]
    public void NothingIsBuiltWithoutMarks() => Assert.Empty(Make().Model.Build(new[] { Primary }));

    [Fact]
    public void BadgeExclusionRectIsInflatedByEightPixels()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        model.BadgeBounds = new ScreenRect(770, 10, 220, 48);
        var frame = model.Build(new[] { Primary })[0];
        Assert.Equal(new ScreenRect(762, 2, 236, 64), frame.Exclusion);
    }

    [Fact]
    public void BadgeOnAnotherScreenGivesNoExclusion()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        model.BadgeBounds = new ScreenRect(5000, 10, 220, 48);
        Assert.Null(model.Build(new[] { Primary })[0].Exclusion);
    }

    [Fact]
    public void MarkEntirelyUnderTheBadgeIsNotRendered()
    {
        var (model, s) = Make();
        // Badge at 770..990 x 10..58; margin 8 -> 762..998 x 2..66. Mark points land at (800,25)-(900,40).
        s.Annotations.Add(Rect(0.8f, 0.05f, 0.9f, 0.08f), ParticipantRole.Viewer);
        var visible = Rect(0.1f, 0.5f, 0.3f, 0.9f);
        s.Annotations.Add(visible, ParticipantRole.Viewer);
        model.BadgeBounds = new ScreenRect(770, 10, 220, 48);
        var marks = model.Build(new[] { Primary })[0].Marks;
        Assert.Equal(visible.Id, Assert.Single(marks).Id);
    }

    [Fact]
    public void MarkWithinTheMarginButOutsideTheBadgeIsAlsoExcluded()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.763f, 0.01f, 0.764f, 0.02f), ParticipantRole.Viewer); // x 763..764 is inside the 8 px margin
        model.BadgeBounds = new ScreenRect(770, 10, 220, 48);
        Assert.Empty(model.Build(new[] { Primary })[0].Marks);
    }

    [Fact]
    public void HidingDoesNotChangeTheSharedBoard()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        var before = s.Annotations.Snapshot();
        model.Hide();
        Assert.False(model.IsVisible);
        Assert.Empty(model.Build(new[] { Primary }));
        Assert.Equal(before, s.Annotations.Snapshot());
        Assert.Equal(0, s.ClearCalls);
        Assert.True(model.HelperIsDrawing); // still on the board, just not drawn here
        model.Show();
        Assert.Single(model.Build(new[] { Primary }));
        Assert.Equal(before, s.Annotations.Snapshot());
    }

    [Fact]
    public void HideAndShowAreLoggedOnceEach()
    {
        var (model, s) = Make();
        model.Hide(); model.Hide(); model.Show(); model.Show();
        var events = s.Timeline.Snapshot().Where(e => e.Kind == SessionEventKind.OverlayVisibilityChanged).ToList();
        Assert.Equal(2, events.Count);
        Assert.All(events, e => Assert.Equal(SessionEventSource.Host, e.Source));
    }

    [Fact]
    public async Task ClearAllCallsTheSession()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        Assert.Equal(ApplyResult.Applied, await model.ClearAll());
        Assert.Equal(1, s.ClearCalls);
        Assert.Equal(0, s.Annotations.Count);
    }

    [Fact]
    public async Task ClearAllWithoutASessionIsRejected()
    {
        var model = new HostOverlayModel();
        Assert.Equal(ApplyResult.Rejected_Unavailable, await model.ClearAll());
    }

    [Fact]
    public void DisconnectResetsAndRestoresDefaultVisibility()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        model.Hide();
        int changed = 0;
        model.Changed += () => changed++;
        s.RaiseDisconnected();
        Assert.False(model.IsActive);
        Assert.True(model.IsVisible);
        Assert.False(model.HelperIsDrawing);
        Assert.Empty(model.Build(new[] { Primary }));
        Assert.True(changed > 0);
    }

    [Fact]
    public void ResetAndReattachStartVisibleWithNoStaleSession()
    {
        var (model, s) = Make();
        model.Hide();
        model.Reset();
        Assert.False(model.IsActive);
        var s2 = new FakeSession();
        model.Attach(s2);
        Assert.True(model.IsActive);
        Assert.True(model.IsVisible);
        // The first session no longer drives the model.
        int changed = 0;
        model.Changed += () => changed++;
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        Assert.Equal(0, changed);
    }

    [Fact]
    public void UnapprovedSessionDrawsNothing()
    {
        var (model, s) = Make();
        s.Annotations.Add(Rect(0.1f, 0.1f, 0.2f, 0.2f), ParticipantRole.Viewer);
        s.IsApproved = false;
        Assert.False(model.IsActive);
        Assert.Empty(model.Build(new[] { Primary }));
    }

    [Fact]
    public async Task FreezeIndicatorFollowsTheSharedState()
    {
        var (model, s) = Make();
        Assert.Null(model.FreezeIndicatorText);
        s.Freeze = FreezeState.On(new FrameRef(0, FrameRefKind.SequenceNumber, 9), ParticipantRole.Viewer);
        s.RaiseFreeze();
        Assert.True(model.IsFrozen);
        Assert.Equal("Helper froze the picture", model.FreezeIndicatorText);
        await model.Unfreeze();
        Assert.Equal(1, s.UnfreezeCalls);
        Assert.False(model.IsFrozen);
        Assert.Null(model.FreezeIndicatorText);
    }

    [Fact]
    public void FreezeIndicatorIsGoneAfterDisconnect()
    {
        var (model, s) = Make();
        s.Freeze = FreezeState.On(new FrameRef(0, FrameRefKind.SequenceNumber, 9), ParticipantRole.Viewer);
        s.RaiseDisconnected();
        Assert.Null(model.FreezeIndicatorText);
    }

    [Fact]
    public void LaserHoldsThenFadesThenIsDropped()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var (model, s) = Make(() => now);
        s.Annotations.Add(Laser(0.5f, 0.5f), ParticipantRole.Viewer);
        Assert.Equal(1.0, model.Build(new[] { Primary })[0].Marks[0].Opacity);
        now += HostOverlayModel.LaserHold + TimeSpan.FromMilliseconds(500);
        Assert.Equal(0.5, model.Build(new[] { Primary })[0].Marks[0].Opacity, 3);
        now += TimeSpan.FromMilliseconds(600);
        Assert.Empty(model.Build(new[] { Primary }));
    }

    [Fact]
    public void PaletteHasSixDistinctColorsAndNoneEqualsTheFrame()
    {
        Assert.Equal(CollaborationLimits.PaletteSize, AnnotationPalette.Colors.Length);
        Assert.Equal(AnnotationPalette.Colors.Length, AnnotationPalette.Colors.Distinct().Count());
        Assert.DoesNotContain(AnnotationPalette.Frame, AnnotationPalette.Colors);
    }
}
