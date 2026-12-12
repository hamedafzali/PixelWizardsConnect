using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Collaboration;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class AnnotationToolbarViewModelTests
{
    private sealed class FakeSink : IAnnotationSink
    {
        public readonly List<Annotation> Added = new();
        public readonly List<Guid> Removed = new();
        public int Cleared;
        public ApplyResult AddResult = ApplyResult.Applied;
        public readonly HashSet<Guid> Gone = new(); // ids the other side already removed

        public Task<ApplyResult> AddAsync(Annotation a)
        {
            if (AddResult == ApplyResult.Applied) Added.Add(a);
            return Task.FromResult(AddResult);
        }
        public Task<ApplyResult> RemoveAsync(Guid id)
        {
            if (Gone.Contains(id)) return Task.FromResult(ApplyResult.Rejected_Unknown);
            Removed.Add(id);
            return Task.FromResult(ApplyResult.Applied);
        }
        public Task<ApplyResult> ClearAllAsync() { Cleared++; return Task.FromResult(ApplyResult.Applied); }
    }

    private static readonly ScreenRect Rect = new(0, 0, 1000, 500);
    private readonly FakeSink _sink = new();
    private FrameRef? _frame = new FrameRef(0, FrameRefKind.SequenceNumber, 7);

    private AnnotationToolbarViewModel Vm(bool ready = true)
    {
        var vm = new AnnotationToolbarViewModel(_sink, () => _frame, _ => Task.CompletedTask);
        if (ready) vm.SetAvailability(true, true, true);
        return vm;
    }

    private static async Task Draw(AnnotationToolbarViewModel vm, double x1 = 100, double y1 = 100, double x2 = 400, double y2 = 300)
    {
        Assert.True(vm.BeginGesture(x1, y1, Rect));
        vm.MoveGesture((x1 + x2) / 2, (y1 + y2) / 2);
        await vm.EndGestureAsync(x2, y2);
    }

    // ── Availability ──────────────────────────────────────────────────────────

    [Fact]
    public void CanDraw_AndReason_ForEachState()
    {
        var vm = Vm(ready: false);
        Assert.False(vm.CanDraw);
        Assert.Equal(AnnotationToolbarViewModel.NotConnected, vm.DisabledReason);

        vm.SetAvailability(true, false, true);
        Assert.False(vm.CanDraw);
        Assert.Equal("Waiting for the other person to approve", vm.DisabledReason);

        vm.SetAvailability(true, true, false);
        Assert.False(vm.CanDraw);
        Assert.Equal("The other side does not support drawing", vm.DisabledReason);

        vm.SetAvailability(true, true, true);
        Assert.True(vm.CanDraw);
        Assert.Null(vm.DisabledReason);
    }

    [Fact]
    public void ToolCannotBeChosenWhileDisabled_AndResetsWhenDrawingBecomesUnavailable()
    {
        var vm = Vm(ready: false);
        vm.SetTool(AnnotationTool.Arrow);
        Assert.Equal(AnnotationTool.Pointer, vm.Tool);

        vm.SetAvailability(true, true, true);
        vm.SetTool(AnnotationTool.Arrow);
        Assert.Equal(AnnotationTool.Arrow, vm.Tool);
        vm.SetAvailability(false, false, true);
        Assert.Equal(AnnotationTool.Pointer, vm.Tool);
    }

    // ── Routing ───────────────────────────────────────────────────────────────

    [Fact]
    public void Route_IsRemoteForPointer_AndDrawForTools()
    {
        var vm = Vm();
        Assert.Equal(PointerRoute.Remote, vm.Route);
        vm.SetTool(AnnotationTool.Stroke);
        Assert.Equal(PointerRoute.Draw, vm.Route);
        vm.Escape();
        Assert.Equal(PointerRoute.Remote, vm.Route);
    }

    [Fact]
    public void BeginGesture_IsRefusedInPointerMode()
    {
        var vm = Vm();
        Assert.False(vm.BeginGesture(10, 10, Rect));
    }

    // ── Sending ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(AnnotationTool.Stroke, AnnotationShape.Stroke)]
    [InlineData(AnnotationTool.Arrow, AnnotationShape.Arrow)]
    [InlineData(AnnotationTool.Rectangle, AnnotationShape.Rectangle)]
    [InlineData(AnnotationTool.Ellipse, AnnotationShape.Ellipse)]
    public async Task Drawing_SendsAViewerAuthoredNormalizedAnnotation(AnnotationTool tool, AnnotationShape shape)
    {
        var vm = Vm();
        vm.SetTool(tool);
        vm.SelectColor(3);
        vm.StepWidth(+1);
        await Draw(vm);
        var a = Assert.Single(_sink.Added);
        Assert.Equal(shape, a.Shape);
        Assert.Equal(ParticipantRole.Viewer, a.Author);
        Assert.Equal((byte)3, a.ColorIndex);
        Assert.Equal((byte)8, a.WidthPx);
        Assert.Equal(_frame, a.Frame);
        Assert.Equal((0.1f, 0.2f), a.Points[0]);
        Assert.Equal(1, vm.UndoDepth);
    }

    [Fact]
    public async Task Text_OpensAnInlineBoxAndSendsOnCommit_WithTheLimit()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Text);
        Assert.True(vm.BeginGesture(500, 250, Rect));
        Assert.True(vm.IsTextEntry);
        Assert.Equal((0.5f, 0.5f), vm.TextAnchor);
        await vm.EndGestureAsync(500, 250);
        Assert.True(vm.IsTextEntry);

        vm.PendingText = new string('a', 99);
        Assert.False(vm.TextCounterVisible);
        vm.PendingText = new string('a', 100);
        Assert.True(vm.TextCounterVisible);
        Assert.False(vm.TextCounterWarning);
        vm.PendingText = new string('a', 500);
        Assert.Equal(120, vm.TextLength);
        Assert.Equal("120/120", vm.TextCounter);
        Assert.True(vm.TextCounterWarning);

        await vm.CommitTextAsync();
        Assert.False(vm.IsTextEntry);
        Assert.Equal(120, _sink.Added.Single().Text.Length);
    }

    [Fact]
    public void Text_EscCancelsTheBoxWithoutSending_ThenPointer()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Text);
        vm.BeginGesture(500, 250, Rect);
        vm.PendingText = "hi";
        vm.Escape();
        Assert.False(vm.IsTextEntry);
        Assert.Equal(AnnotationTool.Text, vm.Tool);
        Assert.Empty(_sink.Added);
        vm.Escape();
        Assert.Equal(AnnotationTool.Pointer, vm.Tool);
    }

    [Fact]
    public async Task Laser_IsSentButNotUndoable_AndFades()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Laser);
        await Draw(vm);
        Assert.True(_sink.Added.Single().IsEphemeral);
        Assert.Equal(0, vm.UndoDepth);
        await Task.Delay(100);
        Assert.Equal(_sink.Added.Single().Id, Assert.Single(_sink.Removed));
    }

    [Fact]
    public async Task FailedSend_ShowsAnInlineErrorAndCanBeRetried()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Arrow);
        _sink.AddResult = ApplyResult.Rejected_Unavailable;
        await Draw(vm);
        Assert.True(vm.HasNotice);
        Assert.True(vm.HasUndelivered);
        Assert.Equal(0, vm.UndoDepth);

        _sink.AddResult = ApplyResult.Applied;
        await vm.RetryAsync();
        Assert.Single(_sink.Added);
        Assert.False(vm.HasNotice);
        Assert.Equal(1, vm.UndoDepth);
    }

    [Fact]
    public void NoFrameYet_StartsNoMark()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Arrow);
        _frame = null;
        Assert.False(vm.BeginGesture(10, 10, Rect));
        Assert.True(vm.HasNotice);
    }

    // ── Undo, clear, Esc ──────────────────────────────────────────────────────

    [Fact]
    public async Task Undo_RemovesOnlyThisViewersLastMark_SkippingOnesAlreadyGone()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Rectangle);
        await Draw(vm);
        await Draw(vm);
        await Draw(vm);
        var ids = _sink.Added.Select(a => a.Id).ToList();
        _sink.Gone.Add(ids[2]); // the host removed the newest one

        await vm.UndoAsync();
        Assert.Equal(new[] { ids[1] }, _sink.Removed);
        await vm.UndoAsync();
        await vm.UndoAsync(); // nothing left: no call
        Assert.Equal(new[] { ids[1], ids[0] }, _sink.Removed);
    }

    [Fact]
    public async Task Reconcile_ForgetsMarksTheBoardNoLongerHas()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Arrow);
        await Draw(vm);
        await Draw(vm);
        vm.Reconcile(new[] { _sink.Added[0].Id });
        Assert.Equal(1, vm.UndoDepth);
    }

    [Fact]
    public async Task ClearAll_NeedsAConfirm()
    {
        var vm = Vm();
        vm.RequestClearAll();
        Assert.True(vm.ClearAllConfirmPending);
        Assert.Equal(0, _sink.Cleared);
        vm.CancelClearAll();
        await vm.ConfirmClearAllAsync(); // not pending: nothing
        Assert.Equal(0, _sink.Cleared);

        vm.RequestClearAll();
        await vm.ConfirmClearAllAsync();
        Assert.Equal(1, _sink.Cleared);
        Assert.False(vm.ClearAllConfirmPending);
    }

    [Fact]
    public void ClearAll_CannotBeRequestedWhenDrawingIsOff()
    {
        var vm = Vm(ready: false);
        vm.RequestClearAll();
        Assert.False(vm.ClearAllConfirmPending);
    }

    [Fact]
    public void Esc_ClosesAPendingConfirmFirst_ThenReturnsToPointer()
    {
        var vm = Vm();
        vm.SetTool(AnnotationTool.Arrow);
        vm.RequestClearAll();
        vm.Escape();
        Assert.False(vm.ClearAllConfirmPending);
        Assert.Equal(AnnotationTool.Arrow, vm.Tool);
        vm.Escape();
        Assert.Equal(AnnotationTool.Pointer, vm.Tool);
    }

    [Fact]
    public void Colour_And_Width_AreBounded()
    {
        var vm = Vm();
        vm.SelectColor(9);
        Assert.Equal(0, vm.ColorIndex);
        vm.SelectColor(5);
        Assert.Equal(5, vm.ColorIndex);
        vm.StepWidth(-5);
        Assert.Equal(0, vm.WidthIndex);
        vm.StepWidth(+5);
        Assert.Equal(2, vm.WidthIndex);
    }
}
