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
        Assert.Equal(PeerFeatures.Annotations | PeerFeatures.FreezeFrame | PeerFeatures.Bookmarks, hello.Features);
        Assert.Equal(h264, (hello.Codecs & SupportedCodecs.H264) != 0);
    }

    [Fact]
    public void HostHelloNeverAdvertisesAiCopilot() =>
        Assert.Equal(PeerFeatures.None, HelloFactory.Host(false).Features & PeerFeatures.AiCopilot);

    [Fact]
    public void ViewerHelloAdvertisesNoFeatures() =>
        Assert.Equal(PeerFeatures.None, HelloFactory.Viewer(true).Features);

    [Fact]
    public void FeaturesSurviveTheWireRoundTrip()
    {
        var bytes = HelloFactory.Host(false).Serialize();
        var back = HelloMessage.Deserialize(bytes);
        Assert.Equal(HelloFactory.HostFeatures, back.Features);
    }
}
