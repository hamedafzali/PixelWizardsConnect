using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public sealed class HostDrawingControlsTests : IDisposable
{
    private sealed class Shell : IHostShell
    {
        public string Status { set { } }
        public bool TryWriteClipboard(string text) => true;
    }

    private sealed class Provider : IHostProvider
    {
        public bool IsAvailable => true;
        public IReadOnlyList<MonitorInfo> ListMonitors() => new List<MonitorInfo> { new(0, "Main", 800, 600, true) };
        public IScreenCapture CreateCapture(TimeSpan fullRefreshInterval, int monitorIndex = 0) => throw new NotSupportedException();
        public IInputInjector CreateInput() => throw new NotSupportedException();
    }

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-draw-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<IDisposable> _cleanup = new();

    private HostViewModel Vm()
    {
        var vm = new HostViewModel(new Shell(), new ChatViewModel(() => null, () => Task.FromResult<string?>(null)),
            AppSettings.Load(_settingsFile), new FakeRelayConnector(), HelloFactory.Host(false), new Provider());
        _cleanup.Add(vm);
        return vm;
    }

    public void Dispose()
    {
        foreach (var d in _cleanup) d.Dispose();
        File.Delete(_settingsFile);
    }

    private static Annotation Mark() =>
        new(Guid.NewGuid(), ParticipantRole.Viewer, new FrameRef(0, FrameRefKind.SequenceNumber, 1),
            AnnotationShape.Stroke, 1, 3, null, new[] { (0.1f, 0.1f), (0.3f, 0.3f) }, "");

    [AvaloniaFact]
    public void ControlsAreHiddenUntilASessionIsApproved()
    {
        var vm = Vm();
        Assert.False(vm.ShowDrawingControls);
        Assert.Equal("Hide drawings", vm.ToggleDrawingsLabel);
    }

    [AvaloniaFact]
    public async Task ToggleHidesLocallyAndLeavesTheBoardAlone()
    {
        var vm = Vm();
        var session = new HostOverlayModelTests.FakeSession();
        vm.Overlay.Attach(session);
        session.Annotations.Add(Mark(), ParticipantRole.Viewer);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.ShowDrawingControls);
        Assert.True(vm.HelperIsDrawing);

        await vm.ToggleDrawingsCommand.Execute();
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.DrawingsHidden);
        Assert.Equal("Show drawings", vm.ToggleDrawingsLabel);
        Assert.Equal(1, session.Annotations.Count);
        Assert.Equal(0, session.ClearCalls);

        await vm.ToggleDrawingsCommand.Execute();
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.DrawingsHidden);
        Assert.Equal("Hide drawings", vm.ToggleDrawingsLabel);
    }

    [AvaloniaFact]
    public async Task ClearDrawingsClearsTheSessionBoard()
    {
        var vm = Vm();
        var session = new HostOverlayModelTests.FakeSession();
        vm.Overlay.Attach(session);
        session.Annotations.Add(Mark(), ParticipantRole.Viewer);
        await vm.ClearDrawingsCommand.Execute();
        Assert.Equal(1, session.ClearCalls);
        Assert.Equal(0, session.Annotations.Count);
    }

    [AvaloniaFact]
    public async Task FreezeIndicatorShowsAndUnfreezeEndsIt()
    {
        var vm = Vm();
        var session = new HostOverlayModelTests.FakeSession();
        vm.Overlay.Attach(session);
        Assert.False(vm.ShowFreezeIndicator);

        session.Freeze = FreezeState.On(new FrameRef(0, FrameRefKind.SequenceNumber, 5), ParticipantRole.Viewer);
        session.RaiseFreeze();
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.ShowFreezeIndicator);
        Assert.Equal("Helper froze the picture", vm.FreezeIndicatorText);

        await vm.UnfreezeCommand.Execute();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, session.UnfreezeCalls);
        Assert.False(vm.ShowFreezeIndicator);
    }

    [AvaloniaFact]
    public void StopResetsTheOverlayAndRestoresDefaultVisibility()
    {
        var vm = Vm();
        var session = new HostOverlayModelTests.FakeSession();
        vm.Overlay.Attach(session);
        vm.Overlay.Hide();
        vm.Stop();
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.Overlay.IsActive);
        Assert.True(vm.Overlay.IsVisible);
        Assert.False(vm.ShowDrawingControls);
    }
}
