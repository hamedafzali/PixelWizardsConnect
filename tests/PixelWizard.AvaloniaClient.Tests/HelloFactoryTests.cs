using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class HelloFactoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostHelloAdvertisesCollaborationFeatures(bool h264)
    {
        var hello = HelloFactory.Host(h264);
        Assert.Equal(PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot, hello.Features);
        Assert.Equal(h264, (hello.Codecs & SupportedCodecs.H264) != 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostHelloAdvertisesAiCopilot(bool h264) =>
        Assert.Equal(PeerFeatures.AiCopilot, HelloFactory.Host(h264).Features & PeerFeatures.AiCopilot);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ViewerHelloAdvertisesOnlyAiCopilot(bool h264) =>
        Assert.Equal(PeerFeatures.AiCopilot, HelloFactory.Viewer(h264).Features);

    [Fact]
    public void FeaturesSurviveTheWireRoundTrip()
    {
        var bytes = HelloFactory.Host(false).Serialize();
        var back = HelloMessage.Deserialize(bytes);
        Assert.Equal(HelloFactory.HostFeatures, back.Features);
        var viewerBack = HelloMessage.Deserialize(HelloFactory.Viewer(false).Serialize());
        Assert.Equal(HelloFactory.ViewerFeatures, viewerBack.Features);
    }
}
