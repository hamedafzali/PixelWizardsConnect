using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>The expert's surfaces are the Pro Workbench (DESIGN-SYSTEM 6a): dense, keyboard driven, timeline at hand.</summary>
public sealed class ProWorkbenchTests : IDisposable
{
    private sealed class Shell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1,
    };

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-pro-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<ViewerViewModel> _created = new();
    private readonly ChatViewModel _chat = new(() => null, () => Task.FromResult<string?>(null));

    private ViewerViewModel Vm()
    {
        var vm = new ViewerViewModel(new Shell(), _chat, AppSettings.Load(_settingsFile), new FakeRelayConnector(), Hello);
        _created.Add(vm);
        return vm;
    }

    public void Dispose()
    {
        foreach (var v in _created) v.Dispose();
        File.Delete(_settingsFile);
    }

    private static Window Show(LiveScreenView view, ViewerViewModel vm)
    {
        view.DataContext = vm;
        var w = new Window { Content = view, Width = 1100, Height = 700 };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static List<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();

    // ── Shortcut mapping ──────────────────────────────────────────────────────

    [Theory]
    [InlineData(Key.F, ViewerShortcut.Freeze)]
    [InlineData(Key.B, ViewerShortcut.Bookmark)]
    [InlineData(Key.E, ViewerShortcut.ErrorsOnly)]
    [InlineData(Key.Q, ViewerShortcut.None)]
    public void LettersMapToExistingCommandsOnly(Key key, ViewerShortcut expected) =>
        Assert.Equal(expected, ViewerShortcuts.Map(key, KeyModifiers.None, false, false));

    [Fact]
    public void QuestionMarkOpensTheSheetAndModifiedLettersDoNot()
    {
        Assert.Equal(ViewerShortcut.ShortcutSheet, ViewerShortcuts.Map(Key.OemQuestion, KeyModifiers.Shift, false, false));
        Assert.Equal(ViewerShortcut.None, ViewerShortcuts.Map(Key.B, KeyModifiers.Control, false, false));
        Assert.Equal(ViewerShortcut.None, ViewerShortcuts.Map(Key.F, KeyModifiers.Alt, false, false));
    }

    [Fact]
    public void ShortcutsAreOffWhileTypingAndWhileKeysGoToTheHost()
    {
        foreach (var k in new[] { Key.F, Key.B, Key.E, Key.OemQuestion })
        {
            Assert.Equal(ViewerShortcut.None, ViewerShortcuts.Map(k, KeyModifiers.Shift & 0, textInputFocused: true, keysForwardedToHost: false));
            Assert.Equal(ViewerShortcut.None, ViewerShortcuts.Map(k, KeyModifiers.None, textInputFocused: false, keysForwardedToHost: true));
        }
    }

    [Fact]
    public void RouterRunsTheMatchingActionAndNothingElse()
    {
        var log = new List<string>();
        var r = new ViewerShortcutRouter(() => log.Add("freeze"), () => log.Add("bookmark"), () => log.Add("errors"), () => log.Add("sheet"));
        Assert.True(r.TryHandle(Key.F, KeyModifiers.None, false, false));
        Assert.True(r.TryHandle(Key.B, KeyModifiers.None, false, false));
        Assert.True(r.TryHandle(Key.E, KeyModifiers.None, false, false));
        Assert.True(r.TryHandle(Key.OemQuestion, KeyModifiers.Shift, false, false));
        Assert.False(r.TryHandle(Key.P, KeyModifiers.None, false, false));
        Assert.False(r.TryHandle(Key.F, KeyModifiers.None, true, false));
        Assert.Equal(new[] { "freeze", "bookmark", "errors", "sheet" }, log);
    }

    [Fact]
    public void EveryShortcutOnTheSheetIsMapped()
    {
        Assert.Equal(14, ViewerShortcuts.Sheet.Count);
        Assert.Contains(ViewerShortcuts.Sheet, r => r.Keys == "?");
    }

    // ── Timeline pane ─────────────────────────────────────────────────────────

    private static TimelinePaneViewModel Pane(out SessionTimeline timeline)
    {
        timeline = new SessionTimeline();
        var pane = new TimelinePaneViewModel(a => a());
        pane.Attach(timeline);
        return pane;
    }

    [Fact]
    public void TimelinePaneMirrorsEventsWithIconAndWordForSeverity()
    {
        var pane = Pane(out var t);
        t.Append(SessionEventSource.System, SessionEventKind.Connected, SessionEventSeverity.Info, SessionEventSensitivity.Public, "Connected");
        t.Append(SessionEventSource.System, SessionEventKind.TransportError, SessionEventSeverity.Error, SessionEventSensitivity.Public, "Link dropped");
        Assert.Equal(2, pane.Rows.Count);
        Assert.Equal("Error", pane.Rows[1].SeverityText);
        Assert.Equal("✕", pane.Rows[1].Icon);
        Assert.Contains("Error", pane.Rows[1].Automation);
    }

    [Fact]
    public void ErrorsOnlyFiltersAndSaysHowManyAreHidden()
    {
        var pane = Pane(out var t);
        for (var i = 0; i < 3; i++)
            t.Append(SessionEventSource.System, SessionEventKind.Connected, SessionEventSeverity.Info, SessionEventSensitivity.Public, "ok " + i);
        t.Append(SessionEventSource.System, SessionEventKind.TransportError, SessionEventSeverity.Error, SessionEventSensitivity.Public, "bad");
        pane.ToggleErrorsOnly();
        Assert.Single(pane.Rows);
        Assert.Equal("3 other events hidden", pane.HiddenText);
        pane.ToggleErrorsOnly();
        Assert.Equal(4, pane.Rows.Count);
        Assert.Equal("", pane.HiddenText);
    }

    [Fact]
    public void MarkersShowAsBookmarksAndThePaneIsBounded()
    {
        var pane = Pane(out var t);
        t.Append(SessionEventSource.Viewer, SessionEventKind.TimelineMarker, SessionEventSeverity.Info, SessionEventSensitivity.Public, "Bookmark 10:00:00");
        Assert.Equal("Bookmark", pane.Rows[0].SeverityText);
        for (var i = 0; i < TimelinePaneViewModel.MaxRows + 20; i++)
            t.Append(SessionEventSource.System, SessionEventKind.Connected, SessionEventSeverity.Info, SessionEventSensitivity.Public, "x");
        Assert.True(pane.Rows.Count <= TimelinePaneViewModel.MaxRows);
    }

    // ── Rendering: the viewer sees the workbench, never the host's calm panel ──

    [AvaloniaFact]
    public void ViewerSeesWorkbenchControlsAndDenseTargets()
    {
        var vm = Vm();
        var window = Show(new LiveScreenView { Chat = _chat }, vm);
        var names = Buttons(window).Select(b => Equals(b.Content, "Freeze") ? "Freeze" : b.Content?.ToString()).ToList();
        foreach (var expected in new[] { "Freeze for both", "Bookmark", "Timeline", "?", "Disconnect" })
            Assert.Contains(expected, names);
        foreach (var b in Buttons(window))
            Assert.True(b.Bounds.Height >= 32, $"'{b.Content}' is {b.Bounds.Height} high");
        Assert.Empty(window.GetVisualDescendants().OfType<HostView>());
        window.Close();
    }

    [AvaloniaFact]
    public void TimelineAndCopilotDrawersStartClosedSoTheScreenWins()
    {
        var vm = Vm();
        var window = Show(new LiveScreenView { Chat = _chat }, vm);
        Assert.False(window.GetVisualDescendants().OfType<TimelinePaneView>().Single().IsEffectivelyVisible);
        Assert.False(window.GetVisualDescendants().OfType<CopilotPanelView>().Single().IsEffectivelyVisible);

        vm.Timeline.Toggle();
        vm.Ai.TogglePanelCommand.Execute().Subscribe();
        Dispatcher.UIThread.RunJobs();
        Assert.True(window.GetVisualDescendants().OfType<TimelinePaneView>().Single().IsEffectivelyVisible);
        Assert.True(window.GetVisualDescendants().OfType<CopilotPanelView>().Single().IsEffectivelyVisible);
        window.Close();
    }

    // ── Keyboard ──────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public void PressingETogglesErrorsOnlyAndQuestionMarkTogglesTheSheet()
    {
        var vm = Vm();
        var window = Show(new LiveScreenView { Chat = _chat }, vm);
        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
        Assert.True(vm.Timeline.ErrorsOnly);

        window.KeyPress(Key.OemQuestion, RawInputModifiers.Shift, PhysicalKey.Slash, "?");
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.ShortcutSheetOpen);
        Assert.True(window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "ShortcutSheet").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public void ShortcutsAreSuppressedWhileATextBoxHasFocus()
    {
        var vm = Vm();
        _chat.ToggleCommand.Execute().Subscribe();
        var window = Show(new LiveScreenView { Chat = _chat }, vm);
        var box = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        box.Focus();
        Assert.True(box.IsFocused);

        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
        Assert.False(vm.Timeline.ErrorsOnly);
        window.Close();
    }

    [AvaloniaFact]
    public void ShortcutsAreSuppressedWhileKeysGoToTheHost()
    {
        var vm = Vm();
        var window = Show(new LiveScreenView { Chat = _chat }, vm);
        vm.KeyboardActive = true;
        window.KeyPressQwerty(PhysicalKey.E, RawInputModifiers.None);
        Assert.False(vm.Timeline.ErrorsOnly);
        window.Close();
    }
}
