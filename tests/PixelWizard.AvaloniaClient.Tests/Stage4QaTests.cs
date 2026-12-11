using System.Reactive.Linq;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Core.Models;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>
/// Stage 4 QA (P7.2, P7.3, P7.4): role views while the link is recovering, the consent dialog after a network change,
/// the viewer's quality indicator following the session, and the persistence default. New file; nothing here changes
/// an existing test.
/// </summary>
public sealed class Stage4QaTests : IDisposable
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    // ── Fakes ─────────────────────────────────────────────────────────────────

    /// <summary>A transport that can lose and rebuild its link, like the WebRTC one (IRecoverableTransport).</summary>
    private class RecoverableTransport : ISessionTransport, IRecoverableTransport
    {
        public bool IsConnected { get; private set; }
        public bool IsRecovering { get; private set; }
        public int DisconnectCalls;
        public event Action<NetworkMessage>? MessageReceived;
        public event Action? Connected;
        public event Action? Disconnected;
#pragma warning disable CS0067
        public event Action<Exception>? Error;
        public event Action<Exception>? HandlerError;
#pragma warning restore CS0067
        public event Action<int>? BytesReceived { add { } remove { } }
        public event Action<int>? BytesSent { add { } remove { } }
        public event Action<string>? LinkLost;
        public event Action<string>? RecoveryFailed { add { } remove { } }

        public Task EstablishAsync() { IsConnected = true; Connected?.Invoke(); return Task.CompletedTask; }
        public Task SendMessageAsync(NetworkMessage message) => Task.CompletedTask;
        public void Disconnect() { DisconnectCalls++; if (!IsConnected) return; IsConnected = false; Disconnected?.Invoke(); }
        public void Dispose() { }
        public void Receive(MessageType type, byte[] data) => MessageReceived?.Invoke(new NetworkMessage { Type = type, Data = data });
        public void LoseLink() { IsRecovering = true; IsConnected = false; LinkLost?.Invoke("ICE failed"); }
        public void Reconnect() { IsRecovering = false; IsConnected = true; Connected?.Invoke(); }
        public void RaiseDisconnected() { IsConnected = false; Disconnected?.Invoke(); }
    }

    private sealed class VideoViewerTransport : RecoverableTransport, IVideoTrackTransport
    {
        public bool VideoTrackNegotiated => true;
        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits) { }
        public event Action<byte[], uint>? VideoAccessUnitReceived;
        public void RaiseAccessUnit() => VideoAccessUnitReceived?.Invoke(new byte[] { 0, 0, 0, 1 }, 0);
        public void RequestKeyframe() { }
        public event Action? KeyframeRequested { add { } remove { } }
    }

    private sealed class FakeCapture : IScreenCapture
    {
        public (int Width, int Height) Resolution => (4, 4);
        public List<ScreenDelta> Capture(bool forceFullFrame, long jpegQuality) =>
            new() { new() { X = 0, Y = 0, Width = 4, Height = 4, ImageData = new byte[] { 1, 2, 3 } } };
        public void Reset() { }
        public void Dispose() { }
    }

    private sealed class FakeInput : IInputInjector
    {
        public void MoveMouse(int x, int y) { }
        public void Click(int x, int y, bool leftButton) { }
        public void ButtonDown(int x, int y, bool leftButton) { }
        public void ButtonUp(int x, int y, bool leftButton) { }
        public void SendKey(int virtualKey, bool isKeyDown) { }
        public void Scroll(int x, int y, int deltaX, int deltaY) { }
    }

    private sealed class Provider : IHostProvider
    {
        public bool IsAvailable => true;
        public IReadOnlyList<MonitorInfo> ListMonitors() => new List<MonitorInfo> { new(0, "Main", 800, 600, true) };
        public IScreenCapture CreateCapture(TimeSpan fullRefreshInterval, int monitorIndex = 0) => new FakeCapture();
        public IInputInjector CreateInput() => new FakeInput();
    }

    private sealed class HostShell : IHostShell
    {
        public string Status { set { } }
        public bool TryWriteClipboard(string text) => true;
    }

    private sealed class ViewerShell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    private sealed class SingleLinkRelay : IRelayConnector
    {
        private readonly FakeRegistration _reg = new("ROOM01");
        public FakeRegistration Registration => _reg;
        public Task<IRelayHostRegistration> RegisterHostAsync(string routerHost, int routerPort, CancellationToken ct) =>
            Task.FromResult<IRelayHostRegistration>(_reg);
        public RelayLink? ViewerLink;
        public Task<RelayLink> JoinAsync(string routerHost, int routerPort, string code, CancellationToken ct) => Task.FromResult(ViewerLink!);
    }

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-s4qa-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<IDisposable> _cleanup = new();
    private readonly List<string> _consentAsked = new();

    public void Dispose()
    {
        foreach (var d in Enumerable.Reverse(_cleanup)) d.Dispose();
        try { File.Delete(_settingsFile); } catch { }
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException($"Timed out waiting for: {what}");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    private static List<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();

    private static string AllVisibleText(Control root) => string.Join("\n",
        root.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text));

    /// <summary>A router-mode host with an approved viewer over a recoverable transport.</summary>
    private async Task<(HostViewModel Vm, RecoverableTransport T)> ApprovedHost(Func<string, Task<bool>>? decider = null)
    {
        var relay = new SingleLinkRelay();
        var vm = new HostViewModel(new HostShell(), new ChatViewModel(() => null, () => Task.FromResult<string?>(null)),
            AppSettings.Load(_settingsFile), relay, Hello, new Provider());
        _cleanup.Add(vm);
        vm.ConsentCallback = decider ?? (who => { lock (_consentAsked) _consentAsked.Add(who); return Task.FromResult(true); });
        vm.UseRouterForHost = true;
        vm.HostRouterAddress = "router.example.org:9000";
        await vm.RegisterHostCommand.Execute();

        var t = new RecoverableTransport();
        relay.Registration.Pending.SetResult(new RelayLink(t, _ => t.EstablishAsync(), new NoSignaling()));
        await WaitUntil(() => t.IsConnected, "the link to open");
        Handshake(t);
        await WaitUntil(() => vm.HostStatus == "Client connected — sharing screen", "approval");
        return (vm, t);
    }

    private static void Handshake(RecoverableTransport t)
    {
        t.Receive(MessageType.Hello, Hello.Serialize());
        t.Receive(MessageType.Handshake, Array.Empty<byte>());
    }

    // ── Calm Helper while reconnecting ────────────────────────────────────────

    [AvaloniaFact]
    public async Task WhileReconnecting_TheBadgeSaysReconnectingAndStopSharingStaysPresentAndEnabled()
    {
        var (vm, t) = await ApprovedHost();
        var badge = new ViewingBadgeWindow { DataContext = vm };
        badge.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Screen is being shared", AllVisibleText(badge));
        Assert.DoesNotContain("Reconnecting…", AllVisibleText(badge));

        t.LoseLink();
        await WaitUntil(() => vm.IsReconnecting, "the host to notice the lost link");
        Dispatcher.UIThread.RunJobs();

        var text = AllVisibleText(badge);
        Assert.Contains("Reconnecting…", text);
        Assert.Contains("Sharing is paused", text);
        Assert.DoesNotContain("Screen is being shared", text); // it must not claim sharing while paused
        var stop = Buttons(badge).Single(b => Equals(b.Content, "Stop sharing"));
        Assert.True(stop.IsEnabled);
        Assert.True(stop.IsEffectivelyEnabled);
        Assert.True(stop.Command!.CanExecute(null));
        Assert.Same(stop, Buttons(badge).First()); // still first in the Tab order
        Assert.True(badge.Topmost);
        badge.Close();
    }

    [AvaloniaFact]
    public async Task WhileReconnecting_TheStopSharingTargetIsAtLeast44High()
    {
        var (vm, t) = await ApprovedHost();
        var badge = new ViewingBadgeWindow { DataContext = vm };
        badge.Show();
        t.LoseLink();
        await WaitUntil(() => vm.IsReconnecting, "the host to notice the lost link");
        Dispatcher.UIThread.RunJobs();

        var stop = Buttons(badge).Single(b => Equals(b.Content, "Stop sharing"));
        Assert.True(stop.Bounds.Height >= 44, $"Stop sharing is {stop.Bounds.Width}x{stop.Bounds.Height}");
        Assert.True(stop.Bounds.Width >= 44);
        foreach (var b in Buttons(badge)) Assert.True(b.Bounds.Height >= 44, $"'{b.Content}' is {b.Bounds.Height} high");
        badge.Close();
    }

    [AvaloniaFact]
    public async Task StopSharingWhileReconnecting_EndsTheSessionAtOnce()
    {
        var (vm, t) = await ApprovedHost();
        t.LoseLink();
        await WaitUntil(() => vm.IsReconnecting, "the host to notice the lost link");

        vm.StopHostCommand.Execute().Subscribe();
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsHostRunning);
        Assert.False(vm.IsReconnecting);
        Assert.Equal("Stopped", vm.HostStatus);
    }

    [AvaloniaFact]
    public async Task AfterTheLinkIsRebuilt_TheBadgeStopsClaimingSharing_AndConsentIsAskedAgainWithTheNetworkChangeLine()
    {
        var (vm, t) = await ApprovedHost();
        Assert.Single(_consentAsked);
        Assert.Equal("incoming viewer", _consentAsked[0]);

        t.LoseLink();
        await WaitUntil(() => vm.IsReconnecting, "the host to notice the lost link");
        t.Reconnect();
        Handshake(t);
        await WaitUntil(() => _consentAsked.Count == 2, "a second consent question");

        Assert.Contains("reconnected after a network change", _consentAsked[1]);
        Assert.False(vm.IsReconnecting);
    }

    // ── Consent dialog after a network change ─────────────────────────────────

    [AvaloniaFact]
    public void ConsentDialogAfterANetworkChange_ShowsTheLine_AndStillDefaultsToDeny()
    {
        var dialog = new ConsentDialog("incoming viewer\nYour helper reconnected after a network change");
        dialog.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("reconnected after a network change", AllVisibleText(dialog));
        var deny = dialog.FindControl<Button>("DenyButton")!;
        var allow = dialog.FindControl<Button>("AllowButton")!;
        Assert.True(deny.IsDefault);
        Assert.True(deny.IsFocused);
        Assert.False(allow.IsDefault);
        Assert.False(allow.IsFocused);
        Assert.True(deny.Bounds.Height >= 56);
        Assert.True(allow.Bounds.Height >= 56);
        Assert.True(dialog.Topmost);
        Assert.True(dialog.FindControl<Border>("ScamWarning")!.IsEffectivelyVisible); // the warning is not displaced
        Assert.Null(dialog.Result); // nothing decided on its own
        dialog.Close();
    }

    // ── Pro Workbench: the quality indicator follows the session ──────────────

    [AvaloniaFact]
    public async Task ViewerQualityIndicator_FollowsViewerSessionLinkQualityChanged()
    {
        var relay = new SingleLinkRelay();
        var vt = new VideoViewerTransport();
        relay.ViewerLink = new RelayLink(vt, _ => vt.EstablishAsync(), new NoSignaling());
        var chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
        var vm = new ViewerViewModel(new ViewerShell(), chat, AppSettings.Load(_settingsFile), relay, Hello);
        _cleanup.Add(vm);
        vm.ConnectionCode = "ABC234";

        await vm.ConnectViaCodeCommand.Execute();
        await WaitUntil(() => vt.IsConnected, "the viewer link to open"); // the host side is not simulated, so no handshake reply

        // Before any picture: the WebRTC transport is known, the path is not.
        Assert.Equal("WebRTC", vm.Quality.TransportText);
        Assert.Equal("No video yet", vm.Quality.PathText);

        var changes = new List<string>();
        vm.Quality.PropertyChanged += (_, e) => changes.Add(e.PropertyName ?? "");

        vt.RaiseAccessUnit(); // the session sees H.264 arriving and raises LinkQualityChanged
        await WaitUntil(() => vm.Quality.PathText == "H.264", "the indicator to show H.264");

        Assert.Equal(MediaPath.H264, vm.Quality.Snapshot.Path);
        Assert.Equal("Good", vm.Quality.HealthText);
        Assert.NotEmpty(changes); // the indicator raised change notifications for the view to render
        Assert.Contains("H.264", vm.Quality.Summary);
    }

    // ── Persistence default (P7.4) ────────────────────────────────────────────

    [Fact]
    public void PersistTimelineIsOffForFreshSettings()
    {
        Assert.False(new AppSettings().PersistTimeline);
        Assert.False(AppSettings.Load(_settingsFile).PersistTimeline); // no file yet
    }

    [Theory]
    [InlineData("{ \"OnboardingSeen\": true, \"RecentHosts\": [\"203.0.113.5\"], \"LastRouterAddress\": \"router.example.org\" }")]
    [InlineData("{}")]
    [InlineData("{ \"PersistTimeline\": null }")]      // not a bool: unreadable, so fresh defaults
    [InlineData("this is not json")]
    public void PersistTimelineIsOffForSettingsWrittenBeforeTheKeyExisted(string oldJson)
    {
        File.WriteAllText(_settingsFile, oldJson);

        var s = AppSettings.Load(_settingsFile);

        Assert.False(s.PersistTimeline);
    }

    [Fact]
    public void WithPersistenceOff_NothingIsWrittenEvenAfterASavedSettingsRoundTrip()
    {
        var root = Path.Combine(Path.GetTempPath(), "pw-s4qa-off-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(root, "settings.json");
            File.WriteAllText(Path.Combine(Directory.CreateDirectory(root).FullName, "settings.json"), "{ \"OnboardingSeen\": true }");
            var s = AppSettings.Load(file);
            s.Save();
            var reloaded = AppSettings.Load(file);
            Assert.False(reloaded.PersistTimeline);

            var t = new PixelWizard.Core.Timeline.SessionTimeline();
            Assert.Null(TimelinePersistence.AttachIfEnabled(reloaded, t));
            t.Append(PixelWizard.Core.Timeline.SessionEventSource.System, PixelWizard.Core.Timeline.SessionEventKind.Connected,
                PixelWizard.Core.Timeline.SessionEventSeverity.Info, PixelWizard.Core.Timeline.SessionEventSensitivity.Public, "x");

            Assert.False(Directory.Exists(reloaded.TimelineDirectory));
            Assert.Empty(Directory.GetFiles(root, "*.jsonl", SearchOption.AllDirectories));
            Assert.Equal(new[] { "settings.json" }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
