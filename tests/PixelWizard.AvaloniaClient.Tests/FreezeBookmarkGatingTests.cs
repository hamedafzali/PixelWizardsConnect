using System.Net;
using System.Net.Sockets;
using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Transport.Tcp;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>Freeze and bookmark only work once the host approved and advertised the feature.</summary>
public sealed class FreezeBookmarkGatingTests : IDisposable
{
    private static HelloMessage HelloWith(PeerFeatures f) => new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1, Features = f,
    };

    private static readonly HelloMessage Ours = HelloWith(PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks);

    private sealed class Shell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-fb-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<ViewerViewModel> _created = new();

    private ViewerViewModel Vm()
    {
        var chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
        var vm = new ViewerViewModel(new Shell(), chat, AppSettings.Load(_settingsFile), new FakeRelayConnector(), Ours);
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

    private async Task<(HostSession host, ViewerViewModel vm)> Connect(PeerFeatures hostFeatures)
    {
        int port = GetFreePort();
        var host = new HostSession(new TcpTransport(), HelloWith(hostFeatures));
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
        return (host, vm);
    }

    [AvaloniaFact]
    public async Task BothAreOffUntilApproved_ThenOn_WhenTheHostAdvertisedThem()
    {
        var (host, vm) = await Connect(PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks);
        using var _ = host;
        Assert.False(vm.CanFreeze);
        Assert.False(vm.CanBookmark);
        Assert.False(((System.Windows.Input.ICommand)vm.ToggleFreezeCommand).CanExecute(null));
        Assert.False(((System.Windows.Input.ICommand)vm.AddBookmarkCommand).CanExecute(null));

        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.CanFreeze && vm.CanBookmark, "freeze and bookmark after approval");
        Assert.True(((System.Windows.Input.ICommand)vm.ToggleFreezeCommand).CanExecute(null));
        Assert.True(((System.Windows.Input.ICommand)vm.AddBookmarkCommand).CanExecute(null));
    }

    [AvaloniaFact]
    public async Task HostThatAdvertisedNeither_StaysOffEvenWhenApproved()
    {
        var (host, vm) = await Connect(PeerFeatures.None);
        using var _ = host;
        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.IsApproved, "approval seen");
        Assert.False(vm.CanFreeze);
        Assert.False(vm.CanBookmark);
        Assert.False(((System.Windows.Input.ICommand)vm.ToggleFreezeCommand).CanExecute(null));
        Assert.False(vm.Shortcuts.TryHandle(Key.F, KeyModifiers.None, false, false) && vm.IsFrozen);
    }

    [AvaloniaFact]
    public async Task OnlyTheAdvertisedFeatureTurnsOn()
    {
        var (host, vm) = await Connect(PeerFeatures.Bookmarks);
        using var _ = host;
        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.IsApproved, "approval seen");
        Assert.False(vm.CanFreeze);
        Assert.True(vm.CanBookmark);
    }

    [AvaloniaFact]
    public async Task Freeze_NamesWhatItDoes_AndFlipsToResume()
    {
        var (host, vm) = await Connect(PeerFeatures.FreezeFrame);
        using var _ = host;
        Assert.Equal("Freeze for both", vm.FreezeLabel);
        Assert.Equal("Freeze for both", vm.FreezeAccessibleName);
        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.CanFreeze, "freeze enabled");

        vm.NoteFrameDrawn(); // a frame to anchor the freeze to
        await vm.ToggleFreezeCommand.Execute();
        await WaitUntil(() => vm.IsFrozen, "frozen");
        Assert.Equal("Resume", vm.FreezeLabel);
        Assert.Contains("Resume", vm.FreezeAccessibleName);
    }

    [AvaloniaFact]
    public async Task Bookmark_TakesAnOptionalLabel_CappedAt80_AndClearsAfterSending()
    {
        var (host, vm) = await Connect(PeerFeatures.Bookmarks);
        using var _ = host;
        host.Approve();
        await host.SendChatAsync("hello");
        await WaitUntil(() => vm.CanBookmark, "bookmark enabled");

        vm.BookmarkLabel = new string('x', 200);
        Assert.Equal(80, vm.BookmarkLabel.Length);

        vm.BookmarkLabel = "login screen";
        await vm.AddBookmarkCommand.Execute();
        await WaitUntil(() => vm.BookmarkLabel == "", "label cleared after the bookmark was added");
    }
}
