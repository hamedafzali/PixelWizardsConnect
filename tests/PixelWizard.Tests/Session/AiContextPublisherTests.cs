using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;
using PixelWizard.Session;
using Xunit;

namespace PixelWizard.Tests.Session;

public class AiContextPublisherTests
{
    private const PeerFeatures WithAi = PeerFeatures.Annotations | PeerFeatures.Bookmarks | PeerFeatures.AiCopilot;
    private static readonly AiConsentRequest Req = new(AiScopes.Timeline, AiProviderKind.Local, "ollama");
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(5);

    private sealed class Rig
    {
        public LinkedSessionPair Pair = null!;
        public ManualTimeProvider Time = new();
        public HostSession Host => Pair.Host;
        public ViewerSession Viewer => Pair.Viewer;
        public List<AiContextItem> Received = new();

        public List<AiContextMessage> Sent113() => Pair.HostTransport.SentMessages
            .Where(m => m.Type == MessageType.AiContext).Select(m => AiContextMessage.Deserialize(m.Data)).ToList();

        public void Add(SessionEventKind k, SessionEventSensitivity s, string msg, Dictionary<string, string>? f = null) =>
            Host.Timeline.Append(SessionEventSource.System, k, SessionEventSeverity.Info, s, msg, f);

        public Task<bool> Ask(AiConsentRequest? r = null) => Viewer.RequestAiConsentAsync(r ?? Req);
    }

    private static async Task<Rig> NewRig(Func<AiConsentRequest, Task<AiScopes>>? handler, IAiContextRedactor? redactor = null,
        PeerFeatures viewer = WithAi, Action<Rig>? seed = null, Func<Rig, IAiContextRedactor>? redactorFactory = null)
    {
        var rig = new Rig();
        rig.Pair = await LinkedSessionPair.CreateAsync(WithAi, viewer, true, p =>
            new HostSession(p.HostTransport, LinkedSessionPair.Hello(WithAi), "", null,
                redactorFactory?.Invoke(rig) ?? redactor, rig.Time));
        rig.Viewer.ContextReceived += rig.Received.Add;
        if (handler != null) rig.Host.AiConsentRequested += handler;
        seed?.Invoke(rig);
        return rig;
    }

    private static Task<AiScopes> GrantTimeline(AiConsentRequest _) => Task.FromResult(AiScopes.Timeline);

    [Fact]
    public async Task NoContext_WithoutConsent_Denied_Revoked_OrMissingFeatureBit()
    {
        // never asked
        var none = await NewRig(GrantTimeline);
        none.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "boom");
        none.Time.Advance(Tick * 3);
        Assert.Empty(none.Sent113());

        // denied
        var denied = await NewRig(_ => Task.FromResult(AiScopes.None));
        await denied.Ask();
        denied.Time.Advance(Tick * 3);
        Assert.Empty(denied.Sent113());

        // no handler
        var noHandler = await NewRig(null);
        await noHandler.Ask();
        noHandler.Time.Advance(Tick * 3);
        Assert.Empty(noHandler.Sent113());

        // revoked right after grant: the snapshot may have gone, but nothing after
        var revoked = await NewRig(GrantTimeline);
        await revoked.Ask();
        int before = revoked.Sent113().Count;
        await revoked.Host.RevokeAi();
        revoked.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "later");
        revoked.Time.Advance(Tick * 3);
        revoked.Time.FireEvenIfDisposed();
        Assert.Equal(before, revoked.Sent113().Count);

        // missing feature bit on the viewer: AI is not negotiated, so even a direct request cannot start anything
        var noBit = await NewRig(GrantTimeline, viewer: PeerFeatures.Annotations);
        Assert.False(await noBit.Ask());
        noBit.Time.Advance(Tick * 3);
        Assert.Empty(noBit.Sent113());
    }

    [Fact]
    public async Task Grant_SendsSnapshotAfterTheDecision_AsScopeTimeline_Seq1()
    {
        var r = await NewRig(GrantTimeline, seed: x => x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "disk almost full"));
        await r.Ask();
        var sent = r.Pair.HostTransport.SentMessages.Where(m => m.Type is MessageType.AiConsentDecision or MessageType.AiContext).ToList();
        Assert.Equal(MessageType.AiConsentDecision, sent[0].Type);
        var ctx = r.Sent113();
        Assert.Single(ctx);
        Assert.Equal(1, ctx[0].Scope);
        Assert.Equal(1u, ctx[0].Seq);
        Assert.Contains("HandlerError: disk almost full", ctx[0].Text);
        Assert.Single(r.Received);
        Assert.Equal(AiScopes.Timeline, r.Received[0].Scope);
        Assert.Equal(ctx[0].Text, r.Received[0].Text);
    }

    [Fact]
    public async Task Increments_AreSentEveryFiveSeconds_OnlyWhenNew_WithRisingSeq()
    {
        var r = await NewRig(GrantTimeline);
        await r.Ask();
        Assert.Single(r.Sent113());

        r.Time.Advance(Tick); // the snapshot already covered everything, so nothing new except the AI audit entries
        Assert.Single(r.Sent113());

        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "first-new");
        r.Time.Advance(TimeSpan.FromSeconds(4));
        Assert.Single(r.Sent113()); // not before the next tick
        r.Time.Advance(TimeSpan.FromSeconds(1));
        var all = r.Sent113();
        Assert.Equal(2, all.Count);
        Assert.Equal(2u, all[1].Seq);
        Assert.Contains("first-new", all[1].Text);
        Assert.DoesNotContain("HelloAccepted", all[1].Text); // only the increment, not the history again

        r.Time.Advance(Tick * 2);
        Assert.Equal(2, r.Sent113().Count);
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "second-new");
        r.Time.Advance(Tick);
        Assert.Equal(3u, r.Sent113().Last().Seq);
    }

    [Fact]
    public async Task Text_IsRedactedBeforeSend_AndTheAuditEntryIsWrittenFirstWithTheExactText()
    {
        const string email = "alice.smith@example.com";
        const string pw = "hunter2-very-secret";
        var r = await NewRig(GrantTimeline, seed: x =>
            x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, $"login failed for {email} password={pw}"));
        int auditAtSend = -1;
        var prev = r.Pair.HostTransport.OnSend;
        r.Pair.HostTransport.OnSend = m =>
        {
            if (m.Type == MessageType.AiContext)
                auditAtSend = r.Host.Timeline.Snapshot().Count(e => e.Kind == SessionEventKind.AiContextSent);
            prev!(m);
        };
        await r.Ask();

        var msg = r.Pair.HostTransport.SentMessages.Single(m => m.Type == MessageType.AiContext);
        string wire = Encoding.UTF8.GetString(msg.Data);
        Assert.DoesNotContain(email, wire);
        Assert.DoesNotContain(pw, wire);
        var ctx = AiContextMessage.Deserialize(msg.Data);
        Assert.True(ctx.RedactionCount > 0);

        Assert.Equal(1, auditAtSend); // logged before it hit the transport
        var audit = r.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiContextSent);
        Assert.Equal(ctx.Text, AiAuditText.Read(audit.Fields));
        Assert.Equal("1", audit.Fields["seq"]);
        Assert.Equal("Timeline", audit.Fields["scope"]);
        Assert.Equal(Encoding.UTF8.GetByteCount(ctx.Text).ToString(), audit.Fields["bytes"]);
        Assert.Equal(ctx.RedactionCount.ToString(), audit.Fields["redactions"]);
        Assert.Equal(SessionEventSensitivity.Personal, audit.Sensitivity);
        Assert.Equal(SessionEventSeverity.Info, audit.Severity);
        Assert.DoesNotContain(ctx.Text, audit.Message);
    }

    [Fact]
    public async Task SecretIsNeverSent_PersonalCarriesNoMessageOrFields_PublicCarriesNoFields()
    {
        var r = await NewRig(GrantTimeline, seed: x =>
        {
            x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Secret, "SECRETMSG", new() { ["k"] = "SECRETFIELD" });
            x.Add(SessionEventKind.TransportError, SessionEventSensitivity.Personal, "PERSONALMSG", new() { ["k"] = "PERSONALFIELD" });
            x.Add(SessionEventKind.FreezeChanged, SessionEventSensitivity.Public, "PUBLICMSG", new() { ["k"] = "PUBLICFIELD" });
        });
        await r.Ask();
        string text = string.Join("\n", r.Sent113().Select(c => c.Text));
        Assert.DoesNotContain("SECRET", text);
        Assert.DoesNotContain("PERSONALMSG", text);
        Assert.DoesNotContain("PERSONALFIELD", text);
        Assert.Contains("TransportError", text); // kind and time only
        Assert.Contains("FreezeChanged: PUBLICMSG", text);
        Assert.DoesNotContain("PUBLICFIELD", text);
        Assert.DoesNotContain("HandlerError", text);
    }

    [Fact]
    public async Task OnlyNonAiNonMarkerNonBookmarkKinds_AreEverFedBack()
    {
        var r = await NewRig(GrantTimeline, seed: x =>
        {
            foreach (var k in Enum.GetValues<SessionEventKind>())
                x.Add(k, SessionEventSensitivity.Public, "msg-" + k);
        });
        await r.Ask();
        string text = string.Join("\n", r.Sent113().Select(c => c.Text));
        foreach (var k in Enum.GetValues<SessionEventKind>())
        {
            bool excluded = k.ToString().StartsWith("Ai") || k.ToString().StartsWith("Bookmark") || k == SessionEventKind.TimelineMarker;
            Assert.Equal(!excluded, text.Contains("msg-" + k + "\n") || text.EndsWith("msg-" + k));
        }
        Assert.DoesNotContain("AiContextSent", text);
    }

    [Fact]
    public async Task Lines_UseTheDocumentedFormat()
    {
        var r = await NewRig(GrantTimeline, seed: x => x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "multi\nline"));
        await r.Ask();
        string line = r.Sent113()[0].Text.Split('\n').Single(l => l.Contains("HandlerError"));
        Assert.Matches(@"^\d\d:\d\d:\d\d HandlerError: multi line$", line);
    }

    [Fact]
    public async Task SixtyFourKiB_Cap_DropsTheOldestLines_NeverCuttingMidLine()
    {
        var r = await NewRig(GrantTimeline, seed: x =>
        {
            x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "OLDEST " + new string('a', 200) + " END");
            for (int i = 0; i < 600; i++)
                x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, $"L{i:D4} " + new string('b', 200) + " END");
        });
        await r.Ask();
        var ctx = r.Sent113().Single();
        Assert.True(Encoding.UTF8.GetByteCount(ctx.Text) <= 65536);
        Assert.Contains("L0599", ctx.Text);
        Assert.DoesNotContain("OLDEST", ctx.Text);
        Assert.DoesNotContain("L0000", ctx.Text);
        foreach (var line in ctx.Text.Split('\n').Where(l => l.Contains("HandlerError")))
            Assert.EndsWith(" END", line);
        // the cap is on the redacted text actually sent: the wire message round-trips
        Assert.Equal(ctx.Text, AiContextMessage.Deserialize(r.Pair.HostTransport.SentMessages.Last(m => m.Type == MessageType.AiContext).Data).Text);
    }

    [Fact]
    public async Task RevokeFromHost_StopsAtOnce_EvenIfATickRaces()
    {
        var r = await NewRig(GrantTimeline);
        await r.Ask();
        int n = r.Sent113().Count;
        await r.Host.RevokeAi();
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "after-revoke");
        r.Time.FireEvenIfDisposed();
        r.Time.Advance(Tick * 4);
        Assert.Equal(n, r.Sent113().Count);
        Assert.Equal(0, r.Time.LiveTimerCount);
    }

    [Fact]
    public async Task RevokeFromViewer_StopsAtOnce_EvenIfATickRaces()
    {
        var r = await NewRig(GrantTimeline);
        await r.Ask();
        int n = r.Sent113().Count;
        await r.Viewer.RevokeAiAsync();
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "after-revoke");
        r.Time.FireEvenIfDisposed();
        r.Time.Advance(Tick * 4);
        Assert.Equal(n, r.Sent113().Count);
    }

    [Fact]
    public async Task Disconnect_AndReconnect_StopPublishing()
    {
        var r = await NewRig(GrantTimeline);
        await r.Ask();
        int n = r.Sent113().Count;
        r.Pair.HostTransport.IsConnected = false;
        r.Pair.HostTransport.RaiseDisconnected();
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "late");
        r.Time.FireEvenIfDisposed();
        r.Time.Advance(Tick * 3);
        Assert.Equal(n, r.Sent113().Count);

        var q = await NewRig(GrantTimeline);
        await q.Ask();
        int m = q.Sent113().Count;
        q.Pair.HostTransport.RaiseConnected(); // a new connection starts unapproved and without consent
        q.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "late");
        q.Time.FireEvenIfDisposed();
        q.Time.Advance(Tick * 3);
        Assert.Equal(m, q.Sent113().Count);
    }

    [Fact]
    public async Task ConsentEndingWhileTheTextIsBeingBuilt_PreventsTheSend()
    {
        Rig? rig = null;
        var redactor = new RevokingRedactor(() => rig!.Host.RevokeAi().GetAwaiter().GetResult());
        rig = await NewRig(GrantTimeline, seed: x => x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "x"),
            redactorFactory: _ => redactor);
        redactor.Armed = true;
        await rig.Ask();
        Assert.Empty(rig.Sent113());
        Assert.False(rig.Host.Consent.IsGranted);
        Assert.Empty(rig.Received);
    }

    private sealed class RevokingRedactor : IAiContextRedactor
    {
        private readonly Action _onRedact;
        public bool Armed;
        public RevokingRedactor(Action onRedact) => _onRedact = onRedact;
        public AiRedactionResult Redact(string text)
        {
            if (Armed) _onRedact();
            return new PatternAiContextRedactor().Redact(text);
        }
    }

    [Fact]
    public async Task RedactorFailure_SendsNothing()
    {
        var r = await NewRig(GrantTimeline, new ThrowingRedactor(), seed: x => x.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "secretish"));
        await r.Ask();
        Assert.Empty(r.Sent113());
        Assert.Contains(r.Host.Timeline.Snapshot(), e => e.Kind == SessionEventKind.AiMessageRejected);
    }

    private sealed class ThrowingRedactor : IAiContextRedactor
    {
        public AiRedactionResult Redact(string text) => throw new InvalidOperationException("redactor broke");
    }

    [Fact]
    public async Task ScreenTextIsNeverSent_EvenWhenRequestedAndChosen()
    {
        var r = await NewRig(_ => Task.FromResult(AiScopes.Timeline | AiScopes.ScreenText));
        await r.Ask(new AiConsentRequest(AiScopes.Timeline | AiScopes.ScreenText, AiProviderKind.Local, "x"));
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "e");
        r.Time.Advance(Tick * 2);
        Assert.NotEmpty(r.Sent113());
        Assert.All(r.Sent113(), c => Assert.Equal(1, c.Scope));
    }

    [Fact]
    public async Task Viewer_DiscardsContextWithoutConsent_LogsWarning_NeverLogsTheText()
    {
        var r = await NewRig(GrantTimeline);
        const string text = "UNCONSENTED-CONTEXT-TEXT";
        var raw = new NetworkMessage { Type = MessageType.AiContext, Data = new AiContextMessage { Scope = 1, Seq = 1, Text = text }.Serialize() };
        r.Pair.ViewerTransport.RaiseMessageReceived(raw);
        Assert.Empty(r.Received);
        var w = r.Viewer.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiMessageRejected);
        Assert.Equal(SessionEventSeverity.Warning, w.Severity);
        Assert.DoesNotContain(r.Viewer.Timeline.Snapshot(), e => e.Message.Contains(text) || e.Fields.Values.Any(v => v.Contains(text)));

        // Consent for Timeline only: a ScreenText item is discarded even though consent exists.
        await r.Ask();
        r.Received.Clear();
        r.Pair.ViewerTransport.RaiseMessageReceived(new NetworkMessage
        {
            Type = MessageType.AiContext, Data = new AiContextMessage { Scope = 2, Seq = 9, Text = text }.Serialize()
        });
        Assert.Empty(r.Received);
        Assert.DoesNotContain(r.Viewer.Timeline.Snapshot(), e => e.Message.Contains(text) || e.Fields.Values.Any(v => v.Contains(text)));
    }

    [Fact]
    public async Task Viewer_AcceptsContextWhileGranted_WithoutLoggingEachItem()
    {
        var r = await NewRig(GrantTimeline);
        await r.Ask();
        int logged = r.Viewer.Timeline.Snapshot().Count;
        r.Add(SessionEventKind.HandlerError, SessionEventSensitivity.Public, "VIEWER-CTX-CHECK");
        r.Time.Advance(Tick);
        Assert.Contains(r.Received, i => i.Text.Contains("VIEWER-CTX-CHECK"));
        Assert.Equal(logged, r.Viewer.Timeline.Snapshot().Count);
    }

    [Fact]
    public void Publisher_HasNoInputOrClipboardDependencies()
    {
        // Complements AiBoundaryTests: the publisher's fields and constructor mention only timeline, consent, redactor, time and send.
        var t = typeof(HostSession).Assembly.GetType("PixelWizard.Session.HostAiContextPublisher")!;
        var deps = t.GetConstructors().Single().GetParameters().Select(p => p.ParameterType.Name)
            .Concat(t.GetFields(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).Select(f => f.FieldType.Name));
        Assert.DoesNotContain(deps, n => n.Contains("Input") || n.Contains("Clipboard") || n.Contains("Injector") || n.Contains("Capture"));
    }

    [Fact]
    public async Task LargeContext_IsAuditedInFull_DespiteTheTimelineFieldLimit()
    {
        // Each message stays under the default 4096 limit; together they are far over it.
        var r = await NewRig(GrantTimeline, seed: x =>
        {
            for (int i = 0; i < 20; i++)
                x.Add(SessionEventKind.FreezeChanged, SessionEventSensitivity.Public, $"step {i} " + string.Concat(Enumerable.Repeat("lorem ipsum ", 80)));
        });
        await r.Ask();
        var ctx = r.Sent113().Single();
        Assert.True(ctx.Text.Length > 4096 * 4);
        var audit = r.Host.Timeline.Snapshot().Single(e => e.Kind == SessionEventKind.AiContextSent);
        Assert.Equal(ctx.Text, AiAuditText.Read(audit.Fields));
    }
}
