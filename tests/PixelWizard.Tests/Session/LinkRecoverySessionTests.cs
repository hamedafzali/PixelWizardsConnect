using System;
using System.Linq;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

/// <summary>
/// P7.2 session behaviour on a lost link, with a fake transport (no network): everything pauses, a recovered link is a NEW
/// transport that raises Connected, and the host must approve again. Nothing here approves on the host's behalf.
/// </summary>
public class LinkRecoverySessionTests
{
    private const PeerFeatures WithAi = PeerFeatures.Annotations | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
    private static readonly AiConsentRequest Req = new(AiScopes.Timeline, AiProviderKind.Local, "ollama");

    private sealed class RecoverableFake : FakeSessionTransport, IRecoverableTransport
    {
        public bool IsRecovering { get; private set; }
        public event Action<string>? LinkLost;
        public event Action<string>? RecoveryFailed;

        public void LoseLink(string reason = "ICE failed")
        {
            IsRecovering = true; IsConnected = false;
            LinkLost?.Invoke(reason);
        }
        /// <summary>A rebuilt link: Connected fires again, exactly as for a first connection.</summary>
        public void Reconnect() { IsRecovering = false; IsConnected = true; RaiseConnected(); }
        public void GiveUp(string message)
        {
            IsRecovering = false;
            RecoveryFailed?.Invoke(message);
            RaiseDisconnected();
        }
    }

    private sealed class Pair
    {
        public RecoverableFake HostT { get; } = new() { IsConnected = true };
        public RecoverableFake ViewerT { get; } = new() { IsConnected = true };
        public HostSession Host = null!;
        public ViewerSession Viewer = null!;

        public static async Task<Pair> CreateAsync(PeerFeatures features = PeerFeatures.None)
        {
            var p = new Pair();
            p.Host = new HostSession(p.HostT, LinkedSessionPair.Hello(features));
            p.Viewer = new ViewerSession(() => p.ViewerT, LinkedSessionPair.Hello(features));
            p.HostT.OnSend = m => p.ViewerT.RaiseMessageReceived(m);
            p.ViewerT.OnSend = m => p.HostT.RaiseMessageReceived(m);
            p.HostT.RaiseConnected();
            p.ViewerT.RaiseConnected();
            await p.Host.ResolveConsentAsync(_ => Task.FromResult(true), "viewer");
            return p;
        }

        public void LoseLink() { HostT.LoseLink(); ViewerT.LoseLink(); }
        public void Reconnect() { HostT.Reconnect(); ViewerT.Reconnect(); }
    }

    private static NetworkMessage MouseMove() =>
        new() { Type = MessageType.MouseMove, Data = new MouseMoveMessage { X = 1, Y = 2 }.Serialize() };

    private static ScreenDelta Frame() => new() { X = 0, Y = 0, Width = 1, Height = 1, ImageData = new byte[] { 1, 2, 3 } };

    private static SessionEventKind[] Kinds(ISessionTimeline t) => t.Snapshot().Select(e => e.Kind).ToArray();

    [Fact]
    public async Task LinkLoss_PausesTheHost_NothingIsSentOrAccepted()
    {
        var p = await Pair.CreateAsync();
        int moves = 0;
        p.Host.MouseMoveReceived += _ => moves++;
        Assert.True(p.Host.IsApproved);
        p.HostT.RaiseMessageReceived(MouseMove());
        Assert.Equal(1, moves); // sanity: input flows while approved

        p.LoseLink();

        Assert.True(p.Host.IsRecovering);
        Assert.True(p.Viewer.IsRecovering);
        Assert.False(p.Host.IsApproved);
        int sentBefore = p.HostT.SentMessages.Count;
        await p.Host.SendFrameAsync(Frame(), full: true);
        await p.Host.SendChatAsync("hi");
        Assert.Equal(sentBefore, p.HostT.SentMessages.Count);
        p.HostT.RaiseMessageReceived(MouseMove());
        Assert.Equal(1, moves);
        Assert.Equal(0, p.HostT.DisconnectCallCount); // the session did not end by itself
    }

    [Fact]
    public async Task Recovered_LinkIsUnapproved_NoFramesOrInput_UntilTheHostApprovesAgain()
    {
        var p = await Pair.CreateAsync();
        int moves = 0, connected = 0;
        p.Host.MouseMoveReceived += _ => moves++;
        p.Host.Connected += () => connected++;
        bool verified = false;
        p.Host.HandshakeVerified += () => verified = true;

        p.LoseLink();
        p.Reconnect(); // rebuilt link: Connected fires again, the handshake plays out, consent is pending

        Assert.Equal(1, connected);
        Assert.True(verified, "the new transport goes through Hello and Handshake again");
        Assert.True(p.Host.ReconnectedAfterLinkLoss);
        Assert.False(p.Host.IsApproved);
        int sentBefore = p.HostT.SentMessages.Count;
        await p.Host.SendFrameAsync(Frame(), full: true);
        await p.Host.SendClipboardAsync("x");
        Assert.Equal(sentBefore, p.HostT.SentMessages.Count);
        p.HostT.RaiseMessageReceived(MouseMove());
        Assert.Equal(0, moves);

        // Only the host's own explicit decision lets media and input flow again.
        Assert.True(await p.Host.ResolveConsentAsync(_ => Task.FromResult(true), "viewer"));
        Assert.True(p.Host.IsApproved);
        await p.Host.SendFrameAsync(Frame(), full: true);
        Assert.True(p.HostT.SentMessages.Count > sentBefore);
        p.HostT.RaiseMessageReceived(MouseMove());
        Assert.Equal(1, moves);
    }

    [Fact]
    public async Task Recovered_DeniedConsent_EndsTheNewLink()
    {
        var p = await Pair.CreateAsync();
        p.LoseLink();
        p.Reconnect();
        Assert.False(await p.Host.ResolveConsentAsync(_ => Task.FromResult(false), "viewer"));
        Assert.False(p.Host.IsApproved);
        Assert.Equal(1, p.HostT.DisconnectCallCount);
    }

    [Fact]
    public async Task ConnectedAgain_ResetsApproval_EvenWithoutALinkLossEvent()
    {
        // The rule stays exactly as it was: any Connected on the transport means a new transport and a fresh approval.
        var p = await Pair.CreateAsync();
        Assert.True(p.Host.IsApproved);
        p.HostT.RaiseConnected();
        Assert.False(p.Host.IsApproved);
        p.HostT.RaiseMessageReceived(MouseMove()); // not approved, not hello: never reaches input
        Assert.False(p.Host.ReconnectedAfterLinkLoss);
    }

    [Fact]
    public async Task LinkLoss_EndsAiConsent_OnBothSides()
    {
        var p = await Pair.CreateAsync(WithAi);
        p.Host.AiConsentRequested += _ => Task.FromResult(AiScopes.Timeline);
        Assert.True(await p.Viewer.RequestAiConsentAsync(Req));
        Assert.True(p.Host.Consent.IsGranted);
        Assert.True(p.Viewer.Consent.IsGranted);

        p.LoseLink();

        Assert.False(p.Host.Consent.IsGranted);
        Assert.False(p.Viewer.Consent.IsGranted);
        Assert.Equal(AiConsentPhase.Off, p.Host.Consent.Snapshot.Phase);
        p.Reconnect();
        Assert.False(p.Host.Consent.IsGranted); // a rebuilt link does not bring AI consent back
    }

    [Fact]
    public async Task Timelines_RecordLinkLost_RecoveryStarted_Recovered_OnBothPeers()
    {
        var p = await Pair.CreateAsync();
        p.LoseLink();
        p.Reconnect();
        foreach (var t in new[] { p.Host.Timeline, p.Viewer.Timeline })
        {
            var k = Kinds(t).Where(x => x is SessionEventKind.LinkLost or SessionEventKind.RecoveryStarted or SessionEventKind.Recovered
                or SessionEventKind.RecoveryFailed).ToArray();
            Assert.Equal(new[] { SessionEventKind.LinkLost, SessionEventKind.RecoveryStarted, SessionEventKind.Recovered }, k);
        }
    }

    [Fact]
    public async Task WindowExpired_EndsTheSession_WithAPlainMessage_AndLogsRecoveryFailed()
    {
        var p = await Pair.CreateAsync();
        string? hostMsg = null, viewerMsg = null;
        int hostDisc = 0, viewerDisc = 0;
        p.Host.RecoveryFailed += m => hostMsg = m;
        p.Viewer.RecoveryFailed += m => viewerMsg = m;
        p.Host.Disconnected += () => hostDisc++;
        p.Viewer.Disconnected += () => viewerDisc++;
        p.LoseLink();

        p.HostT.GiveUp("A new code is needed");
        p.ViewerT.GiveUp("A new code is needed");

        Assert.Equal("A new code is needed", hostMsg);
        Assert.Equal("A new code is needed", viewerMsg);
        Assert.Equal(1, hostDisc);
        Assert.Equal(1, viewerDisc);
        Assert.False(p.Host.IsRecovering);
        foreach (var t in new[] { p.Host.Timeline, p.Viewer.Timeline })
        {
            var k = Kinds(t);
            Assert.Contains(SessionEventKind.RecoveryFailed, k);
            Assert.DoesNotContain(SessionEventKind.Recovered, k);
        }
    }

    [Fact]
    public async Task StopDuringRecovery_EndsTheSessionAtOnce()
    {
        var p = await Pair.CreateAsync();
        p.LoseLink();
        Assert.True(p.Host.IsRecovering);

        p.Host.Disconnect(); // the host's Stop sharing

        Assert.Equal(1, p.HostT.DisconnectCallCount); // the transport ends the link (and sends bye if a socket is up)
        Assert.False(p.Host.IsApproved);
    }

    [Fact]
    public async Task NonRecoverableTransport_BehavesAsBefore()
    {
        var host = new FakeSessionTransport { IsConnected = true };
        var s = new HostSession(host, LinkedSessionPair.Hello(PeerFeatures.None));
        Assert.False(s.IsRecovering);
        host.RaiseConnected();
        Assert.False(s.ReconnectedAfterLinkLoss);
        await Task.CompletedTask;
    }
}
