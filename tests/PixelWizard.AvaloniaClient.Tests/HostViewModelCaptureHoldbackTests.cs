using System.Net;
using System.Net.Sockets;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Transport.Tcp;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>P7.5: the host's "sharing is paused" notice. Informational only; it never touches consent.</summary>
public sealed class HostViewModelCaptureHoldbackTests : IDisposable
{
    private static readonly HelloMessage OurHello = new()
    {
        ProtocolVersion = ProtocolVersions.Current,
        Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg,
        MaxConcurrentStreams = 1
    };

    private sealed class Shell : IHostShell
    {
        public string Status { set { } }
        public bool TryWriteClipboard(string text) => true;
    }

    private sealed class HoldbackCapture : IScreenCapture, ICaptureHoldbackStatus
    {
        private readonly HoldbackTracker _t = new();
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public (int Width, int Height) Resolution => (4, 4);
        public List<ScreenDelta> Capture(bool forceFullFrame, long jpegQuality)
        {
            Interlocked.Increment(ref _calls);
            return new List<ScreenDelta>();
        }
        public void Reset() { }
        public void Dispose() { }
        public bool IsWithholdingFrames => _t.IsWithholdingFrames;
        public int UnresolvedExclusionCount => _t.UnresolvedExclusionCount;
        public event Action<bool>? WithholdingChanged
        {
            add => _t.WithholdingChanged += value;
            remove => _t.WithholdingChanged -= value;
        }
        public void Set(int unresolved) => _t.Update(unresolved);
    }

    private sealed class Input : IInputInjector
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
        public readonly HoldbackCapture Capture = new();
        public bool IsAvailable => true;
        public IReadOnlyList<MonitorInfo> ListMonitors() => new List<MonitorInfo> { new(0, "Main", 800, 600, true) };
        public IScreenCapture CreateCapture(TimeSpan fullRefreshInterval, int monitorIndex = 0) => Capture;
        public IInputInjector CreateInput() => new Input();
    }

    private readonly string _settingsFile =
        Path.Combine(Path.GetTempPath(), "pw-host-hb-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly Provider _provider = new();
    private readonly List<IDisposable> _cleanup = new();

    public void Dispose()
    {
        foreach (var d in Enumerable.Reverse(_cleanup)) d.Dispose();
        File.Delete(_settingsFile);
    }

    private HostViewModel Vm()
    {
        var chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
        var vm = new HostViewModel(new Shell(), chat, AppSettings.Load(_settingsFile), new FakeRelayConnector(),
            OurHello, _provider, webViewerPort: FreePort());
        _cleanup.Add(vm);
        return vm;
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static async Task WaitUntil(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline) throw new TimeoutException("Timed out waiting for: " + what);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    [Fact]
    public void Default_IsNotWithheld_AndTextIsEmpty()
    {
        var vm = Vm();
        Assert.False(vm.IsCaptureWithheld);
        Assert.Equal("", vm.CaptureWithheldText);
    }

    [Fact]
    public void WithheldText_IsPlainLanguage_AndMentionsTheStillScreen()
    {
        Assert.Contains("Sharing is paused", HostWording.CaptureWithheld);
        Assert.Contains("still screen", HostWording.CaptureWithheld);
        Assert.DoesNotContain("exclusion", HostWording.CaptureWithheld, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task HoldbackFromTheCapture_ShowsAndClearsTheNotice_WithoutApprovingAnything()
    {
        var vm = Vm();
        var consent = new TaskCompletionSource<bool>();
        int asked = 0;
        vm.ConsentCallback = _ => { Interlocked.Increment(ref asked); return consent.Task; };
        vm.HostPort = FreePort().ToString();
        vm.HostTlsEnabled = false;
        int port = int.Parse(vm.HostPort);
        vm.StartDirectHostCommand.Execute().Subscribe();
        await WaitUntil(() => vm.HostStatus.StartsWith("Listening"), "host to start");

        var viewer = new ViewerSession(() => new TcpTransport(), OurHello);
        _cleanup.Add(viewer);
        await viewer.ConnectAsync("127.0.0.1", port, useTls: false);
        await WaitUntil(() => Volatile.Read(ref asked) == 1, "consent to be requested");

        _provider.Capture.Set(1);
        await WaitUntil(() => vm.IsCaptureWithheld, "notice to show");
        Assert.Equal(HostWording.CaptureWithheld, vm.CaptureWithheldText);
        // The badge shows the pause notice instead of "Screen is being shared", never both.
        Assert.False(vm.ShowSharingLine);

        _provider.Capture.Set(0);
        await WaitUntil(() => !vm.IsCaptureWithheld, "notice to clear");
        Assert.Equal("", vm.CaptureWithheldText);
        Assert.True(vm.ShowSharingLine);

        // Consent is still pending: the notice neither approved the viewer nor started any capture.
        Assert.Equal(1, Volatile.Read(ref asked));
        Assert.Equal(0, _provider.Capture.Calls);
        consent.TrySetResult(false);
    }

    [AvaloniaFact]
    public async Task Stop_ClearsTheNotice()
    {
        var vm = Vm();
        var consent = new TaskCompletionSource<bool>();
        int asked = 0;
        vm.ConsentCallback = _ => { Interlocked.Increment(ref asked); return consent.Task; };
        vm.HostPort = FreePort().ToString();
        vm.HostTlsEnabled = false;
        int port = int.Parse(vm.HostPort);
        vm.StartDirectHostCommand.Execute().Subscribe();
        await WaitUntil(() => vm.HostStatus.StartsWith("Listening"), "host to start");
        var viewer = new ViewerSession(() => new TcpTransport(), OurHello);
        _cleanup.Add(viewer);
        await viewer.ConnectAsync("127.0.0.1", port, useTls: false);
        await WaitUntil(() => Volatile.Read(ref asked) == 1, "consent to be requested");
        _provider.Capture.Set(2);
        await WaitUntil(() => vm.IsCaptureWithheld, "notice to show");

        vm.Stop();

        Assert.False(vm.IsCaptureWithheld);
        consent.TrySetResult(false);
    }
}
