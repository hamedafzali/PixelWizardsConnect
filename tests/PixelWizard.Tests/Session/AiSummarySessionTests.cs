using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class AiSummarySessionTests
{
    private const PeerFeatures WithAi = PeerFeatures.Annotations | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
    private const string Text = "SUMMARY-BODY-TEXT-ZQ";

    private static AiSummary Summary(string text = Text) => new(Guid.NewGuid(), DateTimeOffset.UtcNow, text);

    [Fact]
    public async Task Share_WithoutConsent_IsOffered_Logged_AndNeverAutoDisplayed()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        var offered = new List<AiSummary>();
        p.Host.AiSummaryOffered += offered.Add;
        var s = Summary();
        Assert.False(p.Viewer.Consent.IsGranted); // consent is not required
        Assert.True(await p.Viewer.ShareAiSummaryAsync(s));

        var o = Assert.Single(offered);
        Assert.Equal(s.Id, o.Id);
        Assert.Equal(Text, o.Text);

        foreach (var t in new[] { p.Host.Timeline, p.Viewer.Timeline })
        {
            var e = t.Snapshot().Single(x => x.Kind == SessionEventKind.AiSummaryShared);
            Assert.Equal(SessionEventSensitivity.Personal, e.Sensitivity);
            Assert.Equal(s.Id.ToString(), e.Fields["id"]);
            Assert.Equal(Text.Length.ToString(), e.Fields["bytes"]);
            Assert.DoesNotContain(Text, e.Message);
            Assert.DoesNotContain(t.Snapshot(), x => x.Message.Contains(Text) || x.Fields.Values.Any(v => v.Contains(Text)));
        }
    }

    [Fact]
    public async Task OfferWithNoSubscriber_IsLoggedButNothingIsShown()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        Assert.True(await p.Viewer.ShareAiSummaryAsync(Summary()));
        Assert.Single(p.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.AiSummaryShared);
    }

    [Fact]
    public async Task Share_ReturnsFalse_AndSendsNothing_WithoutNegotiationOrConnection()
    {
        var noBit = await LinkedSessionPair.CreateAsync(WithAi, PeerFeatures.Annotations);
        Assert.False(await noBit.Viewer.ShareAiSummaryAsync(Summary()));
        Assert.DoesNotContain(noBit.ViewerTransport.SentMessages, m => m.Type == MessageType.AiSummaryOffer);

        var hostNoBit = await LinkedSessionPair.CreateAsync(PeerFeatures.Annotations, WithAi);
        Assert.False(await hostNoBit.Viewer.ShareAiSummaryAsync(Summary()));
        Assert.DoesNotContain(hostNoBit.ViewerTransport.SentMessages, m => m.Type == MessageType.AiSummaryOffer);

        var gone = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        gone.ViewerTransport.IsConnected = false;
        Assert.False(await gone.Viewer.ShareAiSummaryAsync(Summary()));
        Assert.DoesNotContain(gone.ViewerTransport.SentMessages, m => m.Type == MessageType.AiSummaryOffer);
        Assert.DoesNotContain(gone.Viewer.Timeline.Snapshot(), e => e.Kind == SessionEventKind.AiSummaryShared);
    }

    [Fact]
    public async Task Share_TooLarge_ReturnsFalse_NothingSentOrLogged()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        Assert.False(await p.Viewer.ShareAiSummaryAsync(Summary(new string('x', AiSummaryOfferMessage.MaxTextBytes + 1))));
        Assert.DoesNotContain(p.ViewerTransport.SentMessages, m => m.Type == MessageType.AiSummaryOffer);
        Assert.DoesNotContain(p.Viewer.Timeline.Snapshot(), e => e.Kind == SessionEventKind.AiSummaryShared);
    }

    [Fact]
    public async Task Host_DropsAnOffer_BeforeApproval_AfterDisconnect_AndWithoutTheBit()
    {
        var msg = new NetworkMessage
        {
            Type = MessageType.AiSummaryOffer, Data = new AiSummaryOfferMessage { Id = Guid.NewGuid(), Text = Text }.Serialize()
        };
        var pre = await LinkedSessionPair.CreateAsync(WithAi, WithAi, approve: false);
        var post = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        post.HostTransport.IsConnected = false;
        var noBit = await LinkedSessionPair.CreateAsync(PeerFeatures.Annotations, WithAi);
        int offers = 0;
        foreach (var p in new[] { pre, post, noBit })
        {
            p.Host.AiSummaryOffered += _ => offers++;
            p.HostTransport.RaiseMessageReceived(msg);
            Assert.DoesNotContain(p.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.AiSummaryShared);
        }
        Assert.Equal(0, offers);
    }

    [Fact]
    public async Task Host_RejectsMalformedOffer_WithWarning_ConnectionStaysUp()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        int offers = 0;
        p.Host.AiSummaryOffered += _ => offers++;
        var good = new AiSummaryOfferMessage { Id = Guid.NewGuid(), Text = "s" }.Serialize();
        p.HostTransport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.AiSummaryOffer, Data = good.Concat(new byte[] { 0 }).ToArray() });
        p.HostTransport.RaiseMessageReceived(new NetworkMessage { Type = MessageType.AiSummaryOffer, Data = good.Take(10).ToArray() });
        Assert.Equal(0, offers);
        Assert.Equal(2, p.Host.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.AiMessageRejected && e.Severity == SessionEventSeverity.Warning));
        Assert.Equal(0, p.HostTransport.DisconnectCallCount);
    }

    [Fact]
    public async Task ThrowingSubscriber_DoesNotBreakTheSession()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        p.Host.AiSummaryOffered += _ => throw new InvalidOperationException("ui");
        Assert.True(await p.Viewer.ShareAiSummaryAsync(Summary()));
        Assert.Equal(0, p.HostTransport.DisconnectCallCount);
    }
}
