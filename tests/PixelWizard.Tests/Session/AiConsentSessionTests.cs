using System;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class AiConsentSessionTests
{
    private const PeerFeatures WithAi = PeerFeatures.Annotations | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
    private static readonly AiConsentRequest Req = new(AiScopes.Timeline, AiProviderKind.Local, "ollama");

    private static int Count(ISessionTimeline t, SessionEventKind k) => t.Snapshot().Count(e => e.Kind == k);
    private static bool IsAi(NetworkMessage m) => m.Type is >= MessageType.AiConsentRequest and <= MessageType.AiSummaryOffer;

    // A decision that waits on a gate resumes on a pool thread; poll rather than assume it ran inline.
    private static async Task WaitUntil(Func<bool> cond)
    {
        for (int i = 0; i < 200 && !cond(); i++) await Task.Delay(10);
    }

    private static NetworkMessage Raw(MessageType t, byte[] d) => new() { Type = t, Data = d };
    private static byte[] Decision(bool g, byte s) => new AiConsentDecisionMessage { Granted = g, ScopesGranted = s }.Serialize();
    private static byte[] Request() => new AiConsentRequestMessage { Scopes = 1, ProviderKind = 1, ProviderName = "ollama" }.Serialize();

    private static async Task<LinkedSessionPair> PairWithHandler(Func<AiConsentRequest, Task<AiScopes>>? handler, PeerFeatures h = WithAi, PeerFeatures v = WithAi)
    {
        var p = await LinkedSessionPair.CreateAsync(h, v);
        if (handler != null) p.Host.AiConsentRequested += handler;
        return p;
    }

    [Fact]
    public async Task Grant_FlowsToBothSides_AndLogsOnBothTimelines()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        Assert.True(await p.Viewer.RequestAiConsentAsync(Req));
        Assert.True(p.Host.Consent.Allows(AiScopes.Timeline));
        Assert.True(p.Viewer.Consent.Allows(AiScopes.Timeline));
        foreach (var t in new[] { p.Host.Timeline, p.Viewer.Timeline })
        {
            Assert.Equal(1, Count(t, SessionEventKind.AiConsentRequested));
            Assert.Equal(1, Count(t, SessionEventKind.AiConsentGranted));
        }
        var req = p.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiConsentRequested);
        Assert.Equal(SessionEventSensitivity.Personal, req.Sensitivity);
        Assert.Equal("ollama", req.Fields["provider"]);
        Assert.Equal("Local", req.Fields["providerKind"]);
    }

    [Fact]
    public async Task Deny_NoHandler_ThrowingHandler_AndNone_AreAllDenied()
    {
        foreach (Func<AiConsentRequest, Task<AiScopes>>? h in new Func<AiConsentRequest, Task<AiScopes>>?[]
        {
            null,
            _ => throw new InvalidOperationException("ui crashed"),
            _ => Task.FromException<AiScopes>(new InvalidOperationException("ui crashed")),
            _ => Task.FromResult(AiScopes.None),
        })
        {
            var p = await PairWithHandler(h);
            Assert.True(await p.Viewer.RequestAiConsentAsync(Req));
            Assert.False(p.Host.Consent.IsGranted);
            Assert.False(p.Viewer.Consent.IsGranted);
            Assert.Equal(AiConsentPhase.Off, p.Host.Consent.Snapshot.Phase);
            Assert.Equal(AiConsentPhase.Off, p.Viewer.Consent.Snapshot.Phase);
            Assert.Equal(1, Count(p.Host.Timeline, SessionEventKind.AiConsentDenied));
            Assert.Equal(1, Count(p.Viewer.Timeline, SessionEventKind.AiConsentDenied));
            Assert.Equal(0, Count(p.Host.Timeline, SessionEventKind.AiConsentGranted));
        }
    }

    [Fact]
    public async Task ScreenText_IsClampedAway()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.ScreenText | AiScopes.Timeline));
        Assert.True(await p.Viewer.RequestAiConsentAsync(new AiConsentRequest(AiScopes.ScreenText | AiScopes.Timeline, AiProviderKind.Local, "x")));
        Assert.True(p.Host.Consent.Allows(AiScopes.Timeline));
        Assert.False(p.Host.Consent.Allows(AiScopes.ScreenText));
        Assert.False(p.Viewer.Consent.Allows(AiScopes.ScreenText));

        // Only ScreenText requested and "granted": nothing grantable remains, so it is a deny.
        var q = await PairWithHandler(r => Task.FromResult(AiScopes.ScreenText));
        Assert.True(await q.Viewer.RequestAiConsentAsync(new AiConsentRequest(AiScopes.ScreenText, AiProviderKind.Local, "x")));
        Assert.False(q.Host.Consent.IsGranted);
        Assert.Equal(1, Count(q.Host.Timeline, SessionEventKind.AiConsentDenied));
    }

    [Fact]
    public async Task HandlerCannotGrantMoreThanWasRequested()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline | AiScopes.ScreenText));
        Assert.True(await p.Viewer.RequestAiConsentAsync(new AiConsentRequest(AiScopes.ScreenText, AiProviderKind.Cloud, "c")));
        Assert.False(p.Host.Consent.IsGranted);
    }

    [Fact]
    public async Task SecondRequestWhilePending_IsRejected_NoSecondPrompt_NothingSent()
    {
        var gate = new TaskCompletionSource<AiScopes>();
        int prompts = 0;
        var p = await PairWithHandler(r => { prompts++; return gate.Task; });
        Assert.True(await p.Viewer.RequestAiConsentAsync(Req));
        Assert.False(await p.Viewer.RequestAiConsentAsync(Req)); // viewer-side state machine refuses it
        // A hostile viewer bypassing its own state machine: the host refuses and logs.
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiConsentRequest, Request()));
        Assert.Equal(1, prompts);
        Assert.Equal(1, Count(p.Host.Timeline, SessionEventKind.AiMessageRejected));
        Assert.DoesNotContain(p.HostTransport.SentMessages, IsAi);
        gate.SetResult(AiScopes.Timeline);
        await WaitUntil(() => p.HostTransport.SentMessages.Any(m => m.Type == MessageType.AiConsentDecision));
        Assert.True(p.Host.Consent.Allows(AiScopes.Timeline));
        Assert.Single(p.HostTransport.SentMessages, m => m.Type == MessageType.AiConsentDecision);
    }

    [Fact]
    public async Task InvalidRequest_IsRejected_NoPrompt_NothingSent()
    {
        int prompts = 0;
        var p = await PairWithHandler(r => { prompts++; return Task.FromResult(AiScopes.Timeline); });
        var bad = Request().ToArray();
        bad[0] = 0; // scopes = none: the wire layer refuses to build it, so corrupt a valid one
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiConsentRequest, bad));
        Assert.Equal(0, prompts);
        Assert.Equal(1, Count(p.Host.Timeline, SessionEventKind.AiMessageRejected));
        Assert.DoesNotContain(p.HostTransport.SentMessages, IsAi);
    }

    [Fact]
    public async Task DecisionAfterRevokeWhilePromptOpen_IsDropped()
    {
        var gate = new TaskCompletionSource<AiScopes>();
        var p = await PairWithHandler(r => gate.Task);
        await p.Viewer.RequestAiConsentAsync(Req);
        await p.Viewer.RevokeAiAsync(); // withdraws while the dialog is open
        gate.SetResult(AiScopes.Timeline);
        await Task.Delay(100); // let a (wrongly) surviving decision land
        Assert.False(p.Host.Consent.IsGranted);
        Assert.False(p.Viewer.Consent.IsGranted);
        Assert.Equal(0, Count(p.Host.Timeline, SessionEventKind.AiConsentGranted));
        Assert.DoesNotContain(p.HostTransport.SentMessages, m => m.Type == MessageType.AiConsentDecision);
    }

    [Fact]
    public async Task Revoke_FromHost_ReachesViewer_AndFromViewer_ReachesHost()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await p.Viewer.RequestAiConsentAsync(Req);
        await p.Host.RevokeAi();
        Assert.False(p.Host.Consent.IsGranted);
        Assert.False(p.Viewer.Consent.IsGranted);
        Assert.Equal("Host", p.Viewer.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiConsentRevoked).Fields["by"]);
        Assert.Equal("Host", p.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiConsentRevoked).Fields["by"]);

        var q = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await q.Viewer.RequestAiConsentAsync(Req);
        await q.Viewer.RevokeAiAsync();
        Assert.False(q.Host.Consent.IsGranted);
        Assert.False(q.Viewer.Consent.IsGranted);
        Assert.Equal("Viewer", q.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiConsentRevoked).Fields["by"]);
        Assert.Equal("Viewer", q.Viewer.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiConsentRevoked).Fields["by"]);
    }

    [Fact]
    public async Task Revoked_WithPayload_IsMalformed_AndDoesNotRevoke()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await p.Viewer.RequestAiConsentAsync(Req);
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiConsentRevoked, new byte[] { 1 }));
        Assert.True(p.Host.Consent.IsGranted);
        Assert.Equal(1, Count(p.Host.Timeline, SessionEventKind.AiMessageRejected));
    }

    [Fact]
    public async Task ViewerIgnoresDecisionThatDoesNotMatchTheRequest()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        // No request open: a 111 must change nothing and be logged.
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiConsentDecision, Decision(true, 1)));
        Assert.False(p.Viewer.Consent.IsGranted);
        Assert.Equal(1, Count(p.Viewer.Timeline, SessionEventKind.AiMessageRejected));

        // Open a request with no host answer (host never sees it): grant for a scope never requested is refused.
        p.ViewerTransport.OnSend = null;
        await p.Viewer.RequestAiConsentAsync(Req);
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiConsentDecision, Decision(true, 2)));
        Assert.Equal(AiConsentPhase.Requested, p.Viewer.Consent.Snapshot.Phase);
        Assert.Equal(2, Count(p.Viewer.Timeline, SessionEventKind.AiMessageRejected));
    }

    [Fact]
    public async Task WrongDirection_IsWarned_ConnectionStaysUp()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        var ctx = new AiContextMessage { Scope = 1, Seq = 1, RedactionCount = 0, Text = "x" }.Serialize();
        var offer = new AiSummaryOfferMessage { Id = Guid.NewGuid(), Text = "s" }.Serialize();
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiConsentDecision, Decision(true, 1)));
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiContext, ctx));
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiConsentRequest, Request()));
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiSummaryOffer, offer));
        Assert.Equal(2, p.Host.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.AiMessageRejected && e.Severity == SessionEventSeverity.Warning));
        Assert.Equal(2, p.Viewer.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.AiMessageRejected && e.Severity == SessionEventSeverity.Warning));
        Assert.Equal(0, p.HostTransport.DisconnectCallCount);
        Assert.Equal(0, p.ViewerTransport.DisconnectCallCount);
        Assert.False(p.Host.Consent.IsGranted);
        Assert.False(p.Viewer.Consent.IsGranted);
    }

    [Fact]
    public async Task Host_DropsEveryAiMessage_BeforeApproval_AfterDisconnect_AndWithoutFeatureBit()
    {
        var all = new[]
        {
            Raw(MessageType.AiConsentRequest, Request()),
            Raw(MessageType.AiConsentRevoked, Array.Empty<byte>()),
            Raw(MessageType.AiSummaryOffer, new AiSummaryOfferMessage { Id = Guid.NewGuid(), Text = "s" }.Serialize()),
            Raw(MessageType.AiConsentDecision, Decision(true, 1)),
            Raw(MessageType.AiContext, new AiContextMessage { Scope = 1, Seq = 1, Text = "x" }.Serialize()),
        };
        int prompts = 0, offers = 0;

        async Task Check(LinkedSessionPair p)
        {
            p.Host.AiConsentRequested += _ => { prompts++; return Task.FromResult(AiScopes.Timeline); };
            p.Host.AiSummaryOffered += _ => offers++;
            foreach (var m in all) p.HostTransport.RaiseMessageReceived(m);
            await Task.Yield();
            Assert.Equal(0, prompts);
            Assert.Equal(0, offers);
            Assert.Equal(0, p.Host.Timeline.Snapshot().Count(e => e.Kind is SessionEventKind.AiConsentRequested or SessionEventKind.AiMessageRejected or SessionEventKind.AiSummaryShared));
            Assert.DoesNotContain(p.HostTransport.SentMessages, IsAi);
        }

        await Check(await LinkedSessionPair.CreateAsync(WithAi, WithAi, approve: false));
        var post = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        post.HostTransport.IsConnected = false;
        await Check(post);
        await Check(await LinkedSessionPair.CreateAsync(WithAi, PeerFeatures.Annotations));
        await Check(await LinkedSessionPair.CreateAsync(PeerFeatures.Annotations, WithAi));
    }

    [Fact]
    public async Task Viewer_IgnoresAiMessages_WithoutFeatureBit_OrAfterDisconnect()
    {
        var offerOnWire = Raw(MessageType.AiConsentDecision, Decision(true, 1));
        var noBit = await LinkedSessionPair.CreateAsync(PeerFeatures.Annotations, WithAi);
        noBit.ViewerTransport.RaiseMessageReceived(offerOnWire);
        noBit.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiContext, new AiContextMessage { Scope = 1, Seq = 1, Text = "x" }.Serialize()));
        Assert.Equal(0, Count(noBit.Viewer.Timeline, SessionEventKind.AiMessageRejected));
        Assert.False(await noBit.Viewer.RequestAiConsentAsync(Req));
        Assert.False(await noBit.Viewer.ShareAiSummaryAsync(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "s")));
        Assert.DoesNotContain(noBit.ViewerTransport.SentMessages, IsAi);

        var gone = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        gone.ViewerTransport.IsConnected = false;
        gone.ViewerTransport.RaiseMessageReceived(offerOnWire);
        Assert.Equal(0, Count(gone.Viewer.Timeline, SessionEventKind.AiMessageRejected));
        Assert.False(await gone.Viewer.RequestAiConsentAsync(Req));
    }

    [Fact]
    public async Task Consent_IsResetOnDisconnect_AndOnReconnect_BothSides()
    {
        var p = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await p.Viewer.RequestAiConsentAsync(Req);
        Assert.True(p.Host.Consent.IsGranted);
        var hostToken = p.Host.Consent.GrantToken;
        p.HostTransport.RaiseDisconnected();
        p.ViewerTransport.RaiseDisconnected();
        Assert.False(p.Host.Consent.IsGranted);
        Assert.False(p.Viewer.Consent.IsGranted);
        Assert.True(hostToken.IsCancellationRequested);

        var q = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await q.Viewer.RequestAiConsentAsync(Req);
        q.HostTransport.RaiseConnected();
        q.ViewerTransport.RaiseConnected();
        Assert.False(q.Host.Consent.IsGranted);
        Assert.False(q.Viewer.Consent.IsGranted);

        var r2 = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await r2.Viewer.RequestAiConsentAsync(Req);
        r2.Host.Disconnect();
        r2.Viewer.Disconnect();
        Assert.False(r2.Host.Consent.IsGranted);
        Assert.False(r2.Viewer.Consent.IsGranted);

        var s = await PairWithHandler(r => Task.FromResult(AiScopes.Timeline));
        await s.Viewer.RequestAiConsentAsync(Req);
        s.Host.Dispose();
        s.Viewer.Dispose();
        Assert.False(s.Host.Consent.IsGranted);
        Assert.False(s.Viewer.Consent.IsGranted);
    }

    [Fact]
    public async Task Malformed_AiMessages_AreDropped_WithWarning()
    {
        var p = await LinkedSessionPair.CreateAsync(WithAi, WithAi);
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiConsentRequest, new byte[] { 1 }));
        p.HostTransport.RaiseMessageReceived(Raw(MessageType.AiSummaryOffer, new byte[3]));
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiConsentDecision, new byte[1]));
        p.ViewerTransport.RaiseMessageReceived(Raw(MessageType.AiContext, new byte[2]));
        Assert.Equal(2, Count(p.Host.Timeline, SessionEventKind.AiMessageRejected));
        Assert.Equal(2, Count(p.Viewer.Timeline, SessionEventKind.AiMessageRejected));
        Assert.Equal(0, p.HostTransport.DisconnectCallCount);
    }
}
