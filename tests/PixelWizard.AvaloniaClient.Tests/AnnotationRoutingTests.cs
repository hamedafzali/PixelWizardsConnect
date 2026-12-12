using System.Net;
using System.Net.Sockets;
using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Collaboration;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Transport.Tcp;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>Drawing never produces remote input; the pointer tool still does. Checked at the view model and over a real socket.</summary>
public sealed class AnnotationRoutingTests : IDisposable
{
    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1,
        Features = PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks,
    };

    private sealed class Shell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-route-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<ViewerViewModel> _created = new();

    private ViewerViewModel Vm()
    {
        var chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
        var vm = new ViewerViewModel(new Shell(), chat, AppSettings.Load(_settingsFile), new FakeRelayConnector(), Hello);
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
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > TimeSpan.FromSeconds(5)) throw new TimeoutException("Timed out waiting for: " + what);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    [Fact]
    public void PointerRoute_FollowsTheTool()
    {
        var vm = Vm();
        vm.Annotations.SetAvailability(true, true, true);
        Assert.Equal(PointerRoute.Remote, vm.PointerRoute);
        foreach (var tool in new[] { AnnotationTool.Stroke, AnnotationTool.Arrow, AnnotationTool.Rectangle,
                     AnnotationTool.Ellipse, AnnotationTool.Text, AnnotationTool.Laser })
        {
            vm.Annotations.SetTool(tool);
            Assert.Equal(PointerRoute.Draw, vm.PointerRoute);
        }
        vm.Annotations.Escape();
        Assert.Equal(PointerRoute.Remote, vm.PointerRoute);
    }

    [AvaloniaFact]
    public async Task OverARealSession_DrawingToolsSendNoMouseOrKeyInput_AndPointerModeStillDoes()
    {
        int port = GetFreePort();
        using var host = new HostSession(new TcpTransport(), Hello);
        bool verified = false;
        var moves = new List<(int, int)>();
        int downs = 0, ups = 0, wheels = 0, keys = 0;
        host.HandshakeVerified += () => verified = true;
        host.MouseMoveReceived += m => { lock (moves) moves.Add((m.X, m.Y)); };
        host.MouseButtonDownReceived += _ => Interlocked.Increment(ref downs);
        host.MouseButtonUpReceived += _ => Interlocked.Increment(ref ups);
        host.MouseWheelReceived += _ => Interlocked.Increment(ref wheels);
        host.KeyPressReceived += _ => Interlocked.Increment(ref keys);
        _ = host.StartServerAsync(port, useTls: false);
        await Task.Delay(50);

        var vm = Vm();
        vm.UseTls = false;
        vm.HostAddress = $"127.0.0.1:{port}";
        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer live");
        await WaitUntil(() => verified, "handshake");

        // Not approved yet: drawing is off, and says why.
        Assert.False(vm.Annotations.CanDraw);
        Assert.Equal(AnnotationToolbarViewModel.WaitingForApproval, vm.Annotations.DisabledReason);

        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.Annotations.CanDraw, "drawing to become available after approval");

        vm.Annotations.SetTool(AnnotationTool.Arrow);
        Assert.Equal(PointerRoute.Draw, vm.PointerRoute);
        vm.SendMouseMove(5, 5);
        vm.SendMouseDown(6, 6, leftButton: true);
        vm.SendMouseUp(7, 7, leftButton: true);
        vm.SendMouseClick(8, 8, leftButton: true);
        vm.SendMouseWheel(9, 9, 0, 120);
        vm.SendKey(0x41, isDown: true);

        // Back to the pointer: this one goes through, and TCP keeps order, so by the time it
        // arrives everything sent before it would have too.
        vm.Annotations.Escape();
        vm.SendMouseMove(12, 34);
        await WaitUntil(() => { lock (moves) return moves.Count >= 1; }, "pointer-mode move");
        await Task.Delay(100);

        lock (moves) Assert.Equal(new[] { (12, 34) }, moves);
        Assert.Equal(0, Volatile.Read(ref downs));
        Assert.Equal(0, Volatile.Read(ref ups));
        Assert.Equal(0, Volatile.Read(ref wheels));
        Assert.Equal(0, Volatile.Read(ref keys));
    }

    [AvaloniaFact]
    public async Task HostWithoutTheAnnotationFeature_CannotBeDrawnOn()
    {
        int port = GetFreePort();
        var plain = new HelloMessage
        {
            ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full,
            Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1, Features = PeerFeatures.None,
        };
        using var host = new HostSession(new TcpTransport(), plain);
        bool verified = false;
        host.HandshakeVerified += () => verified = true;
        _ = host.StartServerAsync(port, useTls: false);
        await Task.Delay(50);

        var vm = Vm();
        vm.UseTls = false;
        vm.HostAddress = $"127.0.0.1:{port}";
        await vm.ConnectDirectCommand.Execute();
        await WaitUntil(() => vm.IsConnected, "viewer live");
        await WaitUntil(() => verified, "handshake");
        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.IsApproved, "approval seen");

        Assert.False(vm.Annotations.CanDraw);
        Assert.Equal(AnnotationToolbarViewModel.NotSupported, vm.Annotations.DisabledReason);
        vm.Annotations.SetTool(AnnotationTool.Stroke);
        Assert.Equal(PointerRoute.Remote, vm.PointerRoute); // tool refused, still the pointer
    }
}
