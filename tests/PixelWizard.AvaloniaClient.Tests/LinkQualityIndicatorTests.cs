using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Media;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public sealed class LinkQualityIndicatorTests
{
    private sealed class Shell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    [Fact]
    public void ShowsTransportPathRttAndHealthAsIconPlusText()
    {
        var q = new LinkQualityIndicatorViewModel();
        q.Apply(new LinkQualitySnapshot("webrtc", MediaPath.H264, 42, null, null, LinkHealth.Good));
        Assert.Equal("WebRTC", q.TransportText);
        Assert.Equal("H.264", q.PathText);
        Assert.Equal("42 ms", q.RttText);
        Assert.Equal("Good", q.HealthText);
        Assert.NotEmpty(q.HealthIcon);
        Assert.Contains("round trip 42 milliseconds", q.Summary);
    }

    [Theory]
    [InlineData(LinkHealth.Good, "Good")]
    [InlineData(LinkHealth.Degraded, "Degraded")]
    [InlineData(LinkHealth.Poor, "Poor")]
    [InlineData(LinkHealth.Reconnecting, "Reconnecting")]
    public void EveryHealthHasItsOwnWordAndIcon(LinkHealth h, string word)
    {
        var q = new LinkQualityIndicatorViewModel();
        q.Apply(new LinkQualitySnapshot("tcp", MediaPath.Jpeg, null, null, null, h));
        Assert.Equal(word, q.HealthText);
        Assert.NotEmpty(q.HealthIcon);
        Assert.Equal("RTT —", q.RttText);
    }

    [Fact]
    public void ViewerStateIsDerivedFromWhatTheViewerKnows()
    {
        var q = new LinkQualityIndicatorViewModel();
        q.ApplyViewerState(viaRouter: false, h264Active: false, framesArriving: true, rttMs: 20);
        Assert.Equal(("TCP", "JPEG", "Good"), (q.TransportText, q.PathText, q.HealthText));
        q.ApplyViewerState(true, true, true, 250);
        Assert.Equal(("WebRTC", "H.264", "Degraded"), (q.TransportText, q.PathText, q.HealthText));
        q.ApplyViewerState(true, true, false, 20);
        Assert.Equal("Poor", q.HealthText);
    }

    [AvaloniaFact]
    public void TheToolbarRendersTheIndicator()
    {
        var settings = Path.Combine(Path.GetTempPath(), "pw-lq-" + Guid.NewGuid().ToString("N") + ".json");
        var chat = new ChatViewModel(() => null, () => Task.FromResult<string?>(null));
        var hello = new HelloMessage { ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full, Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1 };
        using var vm = new ViewerViewModel(new Shell(), chat, AppSettings.Load(settings), new FakeRelayConnector(), hello);
        vm.Quality.Apply(new LinkQualitySnapshot("webrtc", MediaPath.H264, 30, null, null, LinkHealth.Degraded));
        var view = new LiveScreenView { Chat = chat, DataContext = vm };
        var w = new Window { Content = view, Width = 1100, Height = 600 };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var panel = w.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "LinkQuality");
        var text = string.Join(" ", panel.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.Contains("Degraded", text);
        Assert.Contains("H.264", text);
        Assert.Contains("WebRTC", text);
        Assert.Contains("30 ms", text);
        w.Close();
        File.Delete(settings);
    }
}
