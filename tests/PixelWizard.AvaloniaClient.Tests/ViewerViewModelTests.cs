using System.Net;
using System.Net.Sockets;
using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Interfaces;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Signaling;
using PixelWizard.Transport.Tcp;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public sealed class ViewerViewModelTests : IDisposable
{
    private static readonly HelloMessage OurHello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    private sealed class FakeShell : IViewerShell
    {
        public readonly List<string> Statuses = new();
        public int LiveShown;
        public readonly List<bool> ConnectShown = new(); // onlyFromLive per call
        public readonly List<string> Clipboard = new();
        public string Status { set => Statuses.Add(value); }
        public void ShowLiveScreen() => LiveShown++;
        public void ShowConnectScreen(bool onlyFromLive) => ConnectShown.Add(onlyFromLive);
        public void WriteClipboard(string text) => Clipboard.Add(text);
    }

    private readonly string _settingsFile =
        Path.Combine(Path.GetTempPath(), "pw-viewer-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly FakeShell _shell = new();
    private readonly ChatViewModel _chat;
    private readonly List<ViewerViewModel> _created = new();

    public ViewerViewModelTests()
    {
        _chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
    }

    private ViewerViewModel Vm(AppSettings? settings = null, IRelayConnector? relay = null)
    {
        var vm = new ViewerViewModel(_shell, _chat, settings ?? AppSettings.Load(_settingsFile), relay ?? new FakeRelayConnector(), OurHello);
        _created.Add(vm);
        return vm;
    }

    public void Dispose()
    {
        foreach (var vm in _created) vm.Dispose();
        File.Delete(_settingsFile);
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // Posted UI work (every session event lands via Dispatcher.UIThread.Post) runs while
    // this waits on the headless UI thread.
    // Timed with a Stopwatch, not the wall clock, which can jump (sleep, clock sync).
    private static async Task WaitUntil(Func<bool> condition, string what, int seconds = 5)
    {
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (waited.Elapsed > TimeSpan.FromSeconds(seconds)) throw new TimeoutException($"Timed out waiting for: {what}");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    // ── Form and settings ─────────────────────────────────────────────────────

    [Fact]
    public void RestoresRouterAddressAndRecentHosts_FromSettings()
    {
        var settings = AppSettings.Load(_settingsFile);
        settings.LastRouterAddress = "https://router.example";
        AppSettings.PushRecent(settings.RecentHosts, "10.0.0.2");
        AppSettings.PushRecent(settings.RecentHosts, "10.0.0.3:9999");

        var vm = Vm(settings);

        Assert.Equal("https://router.example", vm.RouterAddress);
        Assert.Equal(new[] { "10.0.0.3:9999", "10.0.0.2" }, vm.RecentHosts);
        Assert.True(vm.HasRecentHosts);
    }

    [Fact]
    public void PickingARecentOrDiscoveredHost_FillsTheAddress()
    {
        var vm = Vm();
        vm.SelectedRecentHost = "10.0.0.7";
        Assert.Equal("10.0.0.7", vm.HostAddress);
        vm.SelectedDiscoveredHost = "10.0.0.8:9000";
        Assert.Equal("10.0.0.8:9000", vm.HostAddress);
    }

    [AvaloniaFact]
    public void TheAiPanelIsOffAndCopiesOnlyToTheViewersOwnClipboard()
    {
        var vm = Vm();
        Assert.Equal("Off", vm.Ai.ConsentText);
        Assert.False(vm.Ai.IsOpen);
        Assert.False(vm.Ai.HasProvider);

        var item = new CopilotItemViewModel(new PixelWizard.Core.Ai.AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "text"));
        vm.Ai.CopyCommand.Execute(item).Subscribe();
        Assert.Equal(new[] { "text" }, _shell.Clipboard);
    }

    [AvaloniaFact]
    public async Task ConnectDirect_InvalidAddress_OnlySetsStatus()
    {
        var vm = Vm();
        vm.HostAddress = "  ";

        await vm.ConnectDirectCommand.Execute();

        Assert.Equal("Enter the host's address, e.g. 192.168.1.10 or 192.168.1.10:8888", _shell.Statuses.Last());
        Assert.False(vm.IsConnecting);
        Assert.Null(vm.ActiveChatLink);
    }

    [AvaloniaFact]
    public async Task ConnectViaCode_EmptyCode_OnlySetsStatus()
    {
        var vm = Vm();
        vm.ConnectionCode = " ";

        await vm.ConnectViaCodeCommand.Execute();

        Assert.Equal("Enter a connection code", _shell.Statuses.Last());
        Assert.False(vm.IsConnecting);
    }

    [AvaloniaFact]
    public async Task ConnectViaCode_UnknownCode_SaysTheCodeIsWrong_NotTheRouter()
    {
        var vm = Vm(relay: new FakeRelayConnector { JoinFails = new SignalingErrorException("code-unknown", "unknown") });
        vm.ConnectionCode = "E10C93";

        await vm.ConnectViaCodeCommand.Execute();

        Assert.Equal("That code is not valid or has expired. Check the code, or ask the host for a new one.", _shell.Statuses.Last());
        Assert.False(vm.IsConnecting);
    }

    // The direct-IP box still holds whatever was typed there; a code's session is named by the
    // code, not by the typed address.
    [AvaloniaFact]
    public async Task ConnectViaCode_TitleNamesTheCode_NotTheDirectIpBox()
    {
        var relay = new FakeRelayConnector();
        using var main = new MainViewModel(AppSettings.Load(_settingsFile),
            PixelWizard.AvaloniaClient.Platform.HostProviderFactory.Create(), relay);
        main.GoViewerCommand.Execute().Subscribe();
        main.Viewer.HostAddress = "10.9.9.9";
        main.Viewer.ConnectionCode = "ABC234";
        HostSession? host = null;
        relay.OnHostTransport = t => host = new HostSession(t, OurHello, "");

        await main.Viewer.ConnectViaCodeCommand.Execute();
        await WaitUntil(() => main.Viewer.IsConnected, "viewer to go live");

        Assert.Equal("ABC234", relay.JoinedCode);
        Assert.Equal("ABC234", main.Viewer.ConnectedAddress);
        Assert.Equal("PixelWizard Connect — Viewing ABC234", main.WindowTitle);
        Assert.Empty(main.Viewer.RecentHosts); // recents are for the direct-IP box
        Assert.Equal("10.9.9.9", main.Viewer.HostAddress);
        host?.Dispose();
    }

    [AvaloniaFact]
    public async Task ConnectViaCode_HostDenies_ViewerSaysSo()
    {
        var relay = new FakeRelayConnector();
        HostSession? host = null;
        bool verified = false;
        relay.OnHostTransport = t => { host = new HostSession(t, OurHello, ""); host.HandshakeVerified += () => verified = true; };
        var vm = Vm(relay: relay);
        vm.ConnectionCode = "ABC234";

        await vm.ConnectViaCodeCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer to go live");
        await WaitUntil(() => verified, "host to verify the handshake");
        Assert.False(await host!.ResolveConsentAsync(_ => Task.FromResult(false), "viewer"));

        await WaitUntil(() => !vm.IsConnected, "viewer to see the refusal");
        Assert.Equal("The host didn't allow the connection", _shell.Statuses.Last());
        host.Dispose();
    }

    [AvaloniaFact]
    public async Task ConnectViaCode_HostApproves_ChatFlows()
    {
        var relay = new FakeRelayConnector();
        HostSession? host = null;
        bool verified = false;
        relay.OnHostTransport = t => { host = new HostSession(t, OurHello, ""); host.HandshakeVerified += () => verified = true; };
        var vm = Vm(relay: relay);
        vm.ConnectionCode = "ABC234";

        await vm.ConnectViaCodeCommand.Execute();
        await WaitUntil(() => verified, "host to verify the handshake");
        host!.Approve();
        await host.SendChatAsync("hi viewer");
        await WaitUntil(() => _chat.Messages.Count == 1, "chat from host");

        Assert.True(vm.IsConnected);
        Assert.Equal("ABC234", vm.ConnectedAddress);
        Assert.Equal(1, _shell.LiveShown);
        host.Dispose();
    }

    [AvaloniaFact]
    public async Task ConnectViaCode_EstablishFails_ReportsAndStopsConnecting()
    {
        var vm = Vm(relay: new FakeRelayConnector { EstablishFails = new InvalidOperationException("ice failed") });
        vm.ConnectionCode = "ABC234";

        await vm.ConnectViaCodeCommand.Execute();

        Assert.False(vm.IsConnecting);
        Assert.False(vm.IsConnected);
        Assert.NotEqual("Connecting to the host…", _shell.Statuses.Last());
    }

    [AvaloniaFact]
    public async Task ConnectDirect_NothingListening_ReportsFailure_AndStopsConnecting()
    {
        var vm = Vm();
        vm.UseTls = false;
        vm.HostAddress = $"127.0.0.1:{GetFreePort()}";

        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => !vm.IsConnecting, "connect attempt to finish");

        Assert.False(vm.IsConnected);
        Assert.Equal(0, _shell.LiveShown);
        Assert.Equal("No host is accepting connections at that address. Make sure the host has started sharing.",
                     _shell.Statuses.Last());
    }

    [AvaloniaFact]
    public async Task ConnectDirect_TlsToAHostThatNeverAnswers_TimesOut_AndSaysToMatchTls()
    {
        // What a host listening without TLS looks like to a TLS viewer: the connection is
        // accepted and the ClientHello is never answered.
        var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        var accepting = silent.AcceptTcpClientAsync();
        try
        {
            var vm = Vm();
            vm.UseTls = true;
            vm.HostAddress = $"127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}";

            vm.ConnectDirectCommand.Execute().Subscribe();
            // The transport's handshake timeout is 10 s.
            await WaitUntil(() => !vm.IsConnecting, "connect attempt to give up", seconds: 20);

            Assert.False(vm.IsConnected);
            Assert.Equal(0, _shell.LiveShown);
            Assert.Equal("The host answered but did not start a secure connection. Turn TLS on or off to match the host.",
                         _shell.Statuses.Last());
        }
        finally
        {
            silent.Stop();
            try { (await accepting).Dispose(); } catch { }
        }
    }

    // ── Zoom ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Zoom_PresetsAndStepping()
    {
        var vm = Vm();
        Assert.True(vm.IsFitMode);
        Assert.Equal("Fit", vm.ZoomLabel);

        await vm.ZoomInCommand.Execute();     // Fit -> 100%
        Assert.Equal(1.0, vm.ViewScale);
        await vm.ZoomInCommand.Execute();     // -> 150%
        Assert.Equal("150%", vm.ZoomLabel);
        await vm.Zoom50Command.Execute();
        Assert.Equal(0.5, vm.ViewScale);
        await vm.FitWindowCommand.Execute();
        Assert.True(vm.IsFitMode);
        await vm.ZoomOutCommand.Execute();    // nothing below Fit
        Assert.True(vm.IsFitMode);
    }

    // Zoom out steps down one preset at a time; 50% steps to Fit.
    [Theory]
    [InlineData(5, 4)] // 200% -> 150%
    [InlineData(4, 3)] // 150% -> 100%
    [InlineData(3, 2)] // 100% -> 75%
    [InlineData(2, 1)] // 75%  -> 50%
    [InlineData(1, 0)] // 50%  -> Fit
    public async Task ZoomOut_StepsDownOnePreset(int fromIndex, int toIndex)
    {
        var vm = Vm();
        vm.ZoomPresetIndex = fromIndex;
        await vm.ZoomOutCommand.Execute();
        Assert.Equal(toIndex, vm.ZoomPresetIndex);
    }

    // ── Disconnect ────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task Disconnect_ResetsViewAndChat_LeavesLiveScreenOnly()
    {
        var vm = Vm();
        vm.ViewScale = 1.0;
        vm.KeyboardActive = true;
        _chat.Receive(isFromHost: true, "old");

        await vm.DisconnectCommand.Execute();

        Assert.Equal(0, vm.ViewScale);
        Assert.False(vm.KeyboardActive);
        Assert.Null(vm.RemoteScreen);
        Assert.Empty(_chat.Messages);
        Assert.Equal(new[] { true }, _shell.ConnectShown);
    }

    // ── Over a real socket ────────────────────────────────────────────────────

    // A live, approved host recording the key-ups it receives.
    private async Task<(HostSession Host, List<int> KeyUps)> ConnectToNewHost(ViewerViewModel vm)
    {
        int port = GetFreePort();
        var host = new HostSession(new TcpTransport(), OurHello);
        bool verified = false;
        var keyUps = new List<int>();
        host.HandshakeVerified += () => verified = true;
        host.KeyReleaseReceived += k => { lock (keyUps) keyUps.Add(k.VirtualKey); };
        _ = host.StartServerAsync(port, useTls: false);
        await Task.Delay(50); // let the listener bind

        vm.UseTls = false;
        vm.HostAddress = $"127.0.0.1:{port}";
        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer to go live");
        await WaitUntil(() => verified, "host to verify the handshake");
        host.Approve();
        return (host, keyUps);
    }

    // A key held when the session ended was never pressed on the next host, so its release
    // is not sent there.
    [AvaloniaFact]
    public async Task AKeyHeldOverAReconnect_IsNotReleasedOnTheNewHost()
    {
        var vm = Vm();
        var (first, _) = await ConnectToNewHost(vm);
        using var _first = first;
        vm.SendKey(0x41, isDown: true);
        vm.Disconnect();

        var (second, keyUps) = await ConnectToNewHost(vm);
        using var _second = second;
        vm.SendKey(0x41, isDown: false);
        vm.SendKey(0x42, isDown: true);
        vm.SendKey(0x42, isDown: false);
        await WaitUntil(() => { lock (keyUps) return keyUps.Contains(0x42); }, "key up on the new host");
        lock (keyUps) Assert.Equal(new[] { 0x42 }, keyUps); // TCP keeps order
    }

    [AvaloniaFact]
    public async Task Connect_GoesLive_ChatAndInputFlow_HostDropReturnsToConnect()
    {
        int port = GetFreePort();
        using var host = new HostSession(new TcpTransport(), OurHello);
        bool verified = false;
        host.HandshakeVerified += () => verified = true;
        var chatFromViewer = new List<string>();
        var moves = new List<(int, int)>();
        host.ChatReceived += t => { lock (chatFromViewer) chatFromViewer.Add(t); };
        host.MouseMoveReceived += m => { lock (moves) moves.Add((m.X, m.Y)); };
        _ = host.StartServerAsync(port, useTls: false);
        await Task.Delay(50); // let the listener bind

        var vm = Vm();
        vm.UseTls = false;
        vm.HostAddress = $" 127.0.0.1:{port} ";

        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer to go live");

        Assert.Equal(1, _shell.LiveShown);
        Assert.Equal("Connected", _shell.Statuses.Last());
        Assert.False(vm.IsConnecting);
        Assert.Equal(new[] { $"127.0.0.1:{port}" }, vm.RecentHosts);
        Assert.Equal(new[] { $"127.0.0.1:{port}" }, AppSettings.Load(_settingsFile).RecentHosts);

        await WaitUntil(() => verified, "host to verify the handshake");
        host.Approve();

        await host.SendChatAsync("hi viewer");
        await WaitUntil(() => _chat.Messages.Count == 1, "chat from host");
        Assert.True(_chat.Messages[0].IsHost);

        await host.SendClipboardAsync("copied on host");
        await WaitUntil(() => _shell.Clipboard.Count == 1, "clipboard from host");
        Assert.Equal("copied on host", _shell.Clipboard[0]);

        var link = vm.ActiveChatLink;
        Assert.NotNull(link);
        Assert.False(link!.IsHost);
        await link.SendChat("hi host");
        vm.SendMouseMove(12, 34);
        await WaitUntil(() => { lock (moves) return moves.Count == 1; }, "mouse move on host");
        await WaitUntil(() => { lock (chatFromViewer) return chatFromViewer.Count == 1; }, "chat on host");
        Assert.Equal((12, 34), moves[0]);
        Assert.Equal("hi host", chatFromViewer[0]);

        host.Disconnect();
        await WaitUntil(() => !vm.IsConnected, "viewer to see the host drop");
        await WaitUntil(() => _shell.ConnectShown.Count > 0, "connect screen");

        Assert.Equal(new[] { false }, _shell.ConnectShown);
        Assert.Equal("Disconnected", _shell.Statuses.Last());
        Assert.Null(vm.ActiveChatLink);
    }

    // The host denied (Deny, Escape, closing the dialog) or went away before answering. The
    // viewer was never shown anything, so it says the host didn't allow it, not a bare
    // "Disconnected". The approved-then-dropped case above is the negative control.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HostNeverAllows_ViewerSaysSo(bool hostDenies)
    {
        int port = GetFreePort();
        using var host = new HostSession(new TcpTransport(), OurHello);
        bool verified = false;
        host.HandshakeVerified += () => verified = true;
        _ = host.StartServerAsync(port, useTls: false);
        await Task.Delay(50); // let the listener bind

        var vm = Vm();
        vm.UseTls = false;
        vm.HostAddress = $"127.0.0.1:{port}";

        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer to go live");
        await WaitUntil(() => verified, "host to verify the handshake");

        if (hostDenies)
            Assert.False(await host.ResolveConsentAsync(_ => Task.FromResult(false), "viewer"));
        else
            host.Disconnect();

        await WaitUntil(() => !vm.IsConnected, "viewer to see the host drop");
        await WaitUntil(() => _shell.ConnectShown.Count > 0, "connect screen");

        Assert.Equal(new[] { false }, _shell.ConnectShown);
        Assert.Equal("The host didn't allow the connection", _shell.Statuses.Last());
    }
}
