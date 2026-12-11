using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>
/// The host's surfaces are the Calm Helper (DESIGN-SYSTEM 6a): large targets, plain words, Stop sharing one click
/// away in the first Tab cycle, nothing technical, and the consent defaults unchanged.
/// </summary>
public sealed class CalmHelperTests : IDisposable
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

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-calm-" + Guid.NewGuid().ToString("N") + ".json");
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

    private static List<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>()
        .Where(b => b.IsEffectivelyVisible).ToList();

    private static Button Button(Control root, string content) =>
        Buttons(root).Single(b => Equals(b.Content, content));

    private static string AllVisibleText(Control root) => string.Join("\n",
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));

    private static Window Show(Control view, HostViewModel vm)
    {
        view.DataContext = vm;
        var window = new Window { Content = view, Width = 700, Height = 900 };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    // ── Host panel ────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public void SharingShowsAStopButton56HighWithPlainStatusAndNothingTechnical()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        vm.HostStatus = "Client connected — sharing screen";
        var window = Show(new HostView(), vm);

        var stop = Button(window, "Stop sharing");
        Assert.True(stop.Bounds.Height >= 56, $"Stop sharing is {stop.Bounds.Height} high");
        Assert.True(stop.IsEnabled);
        Assert.Equal("Stop sharing my screen", Avalonia.Automation.AutomationProperties.GetName(stop));

        var text = AllVisibleText(window);
        Assert.Contains("Your screen is being shared.", text);
        foreach (var technical in new[] { "Quality", "TLS", "bitrate", "codec", "H.264", "JPEG", "Port", "Router Address", "filter" })
            Assert.DoesNotContain(technical, text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(window.GetVisualDescendants().OfType<CopilotPanelView>());
        window.Close();
    }

    [AvaloniaFact]
    public void EveryButtonWhileSharingIsAtLeast44High()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var window = Show(new HostView(), vm);
        foreach (var b in Buttons(window))
            Assert.True(b.Bounds.Height >= 44 && b.Bounds.Width >= 44, $"'{b.Content}' is {b.Bounds.Width}x{b.Bounds.Height}");
        window.Close();
    }

    [AvaloniaFact]
    public void TextWhileSharingIsFontSizeMdOrLarger()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var window = Show(new HostView(), vm);
        var md = (double)Avalonia.Application.Current!.FindResource("FontSize.Md")!;
        foreach (var t in window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && !string.IsNullOrWhiteSpace(t.Text)))
            Assert.True(t.FontSize >= md, $"'{t.Text}' is {t.FontSize}");
        window.Close();
    }

    [AvaloniaFact]
    public void StopSharingIsReachedByTabFromTheFirstControl()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var window = Show(new HostView(), vm);
        var back = Button(window, "← Back");
        back.Focus();
        Assert.True(back.IsFocused);

        window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        Assert.Same(Button(window, "Stop sharing"), window.FocusManager!.GetFocusedElement());
        window.Close();
    }

    [AvaloniaFact]
    public void StopSharingStopsTheHost()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var window = Show(new HostView(), vm);
        Button(window, "Stop sharing").Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsHostRunning);
        window.Close();
    }

    [AvaloniaFact]
    public void HideAndClearDrawingsAreRealButtonsOnlyWhileASessionIsApproved()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var window = Show(new HostView(), vm);
        Assert.DoesNotContain(Buttons(window), b => Equals(b.Content, "Clear drawings"));

        vm.Overlay.Attach(new HostOverlayModelTests.FakeSession());
        Dispatcher.UIThread.RunJobs();
        var hide = Button(window, "Hide drawings");
        var clear = Button(window, "Clear drawings");
        Assert.True(hide.Bounds.Height >= 44);
        Assert.True(clear.Bounds.Height >= 44);
        Assert.False(string.IsNullOrEmpty(Avalonia.Automation.AutomationProperties.GetName(hide)));
        window.Close();
    }

    [AvaloniaFact]
    public void TurnOffAiIsOnlyOfferedWhileAiIsOn()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var ai = new FakeHostAiSession();
        vm.Ai.Attach(ai);
        var window = Show(new HostView(), vm);
        Assert.DoesNotContain(Buttons(window), b => Equals(b.Content, "Turn off AI assistant"));

        ai.Grant();
        Dispatcher.UIThread.RunJobs();
        var off = Button(window, "Turn off AI assistant");
        Assert.True(off.Bounds.Height >= 44);

        off.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, ai.RevokeCalls);
        window.Close();
    }

    [AvaloniaFact]
    public void BeforeSharingTheTechnicalOptionsAreCollapsedAway()
    {
        var vm = Vm();
        var window = Show(new HostView(), vm);
        var expander = window.GetVisualDescendants().OfType<Expander>().Single();
        Assert.False(expander.IsExpanded);
        Assert.DoesNotContain(Buttons(window), b => Equals(b.Content, "Stop sharing"));
        window.Close();
    }

    // ── Viewing badge ─────────────────────────────────────────────────────────

    [AvaloniaFact]
    public void TheBadgeIsAlwaysOnTopUndismissableAndHasStopSharingFirst()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var badge = new ViewingBadgeWindow { DataContext = vm };
        badge.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(badge.Topmost);
        Assert.Equal(SystemDecorations.None, badge.SystemDecorations);
        Assert.False(badge.ShowInTaskbar);
        Assert.False(badge.CanResize);
        Assert.Contains("Screen is being shared", AllVisibleText(badge));

        var stop = Button(badge, "Stop sharing");
        Assert.True(stop.Bounds.Height >= 56);
        Assert.Same(stop, Buttons(badge).First());
        foreach (var b in Buttons(badge)) Assert.True(b.Bounds.Height >= 44, $"'{b.Content}'");
        badge.Close();
    }

    [AvaloniaFact]
    public void TheBadgeShowsDrawingAndAiControlsOnlyWhenTheyApply()
    {
        var vm = Vm();
        vm.IsHostRunning = true;
        var ai = new FakeHostAiSession();
        vm.Ai.Attach(ai);
        var badge = new ViewingBadgeWindow { DataContext = vm };
        badge.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain(Buttons(badge), b => Equals(b.Content, "Turn off AI assistant"));
        Assert.DoesNotContain(Buttons(badge), b => Equals(b.Content, "Clear drawings"));

        ai.Grant();
        vm.Overlay.Attach(new HostOverlayModelTests.FakeSession());
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(Buttons(badge), b => Equals(b.Content, "Turn off AI assistant"));
        Assert.Contains(Buttons(badge), b => Equals(b.Content, "Hide drawings"));
        badge.Close();
    }

    // ── Consent dialogs: defaults untouched ───────────────────────────────────

    [AvaloniaFact]
    public void ConsentDialogFocusesDenyAndShowsAScamWarning()
    {
        var dialog = new ConsentDialog("10.0.0.5:8888");
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        var deny = dialog.FindControl<Button>("DenyButton")!;
        Assert.True(deny.IsDefault);
        Assert.True(deny.IsFocused);
        Assert.False(dialog.FindControl<Button>("AllowButton")!.IsDefault);
        Assert.True(deny.Bounds.Height >= 56);
        Assert.True(dialog.FindControl<Button>("AllowButton")!.Bounds.Height >= 56);
        Assert.True(dialog.Topmost);

        var warning = dialog.FindControl<Border>("ScamWarning")!;
        Assert.True(warning.IsEffectivelyVisible);
        var text = AllVisibleText(warning);
        Assert.Contains("scam", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Deny", text);
        Assert.Contains("10.0.0.5:8888", AllVisibleText(dialog));
        dialog.Close();
    }

    [AvaloniaFact]
    public void ConsentDialogEscapeDenies()
    {
        var dialog = new ConsentDialog("host");
        dialog.Show();
        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(false, dialog.Result);
    }

    [AvaloniaFact]
    public void ConsentDialogEnterDeniesBecauseDenyHasTheFocus()
    {
        var dialog = new ConsentDialog("host");
        dialog.Show();
        Dispatcher.UIThread.RunJobs();
        dialog.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Assert.NotEqual(true, dialog.Result);
    }

    [AvaloniaFact]
    public void ClosingTheConsentDialogIsNotAnAllow()
    {
        var dialog = new ConsentDialog("host");
        dialog.Show();
        dialog.Close();
        Assert.NotEqual(true, dialog.Result);
    }

    [AvaloniaFact]
    public void AiConsentDialogStillHasDontAllowAsTheLargeDefault()
    {
        var vm = new AiConsentDialogViewModel(new PixelWizard.Core.Ai.AiConsentRequest(
            PixelWizard.Core.Ai.AiScopes.Timeline, PixelWizard.Core.Ai.AiProviderKind.Local, "model"));
        var window = new AiConsentDialog { DataContext = vm };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var deny = window.FindControl<Button>("DenyButton")!;
        Assert.True(deny.IsDefault);
        Assert.True(deny.IsFocused);
        Assert.True(deny.Bounds.Height >= 56);
        window.Close();
    }
}
