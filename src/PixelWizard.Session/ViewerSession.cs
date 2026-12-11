using System;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Media;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// Viewer-side session: owns the transport to a host and classifies inbound messages
/// (formerly <c>MainViewModel.OnViewerMessage</c>, moved here in T9.2a). See
/// <see cref="HostSession"/> for the zero-Dispatcher rationale; the same applies here --
/// this class raises plain events for whatever a case needs to do to UI-bound state
/// (<c>MainViewModel</c>'s fields, <c>Dispatcher.UIThread</c>) and only does the
/// protocol-level work (deserializing, replying on the wire) itself.
///
/// <c>_hostPeerRole</c>/<c>_sessionSecret</c>/<c>_lastLatencyMs</c> stay MainViewModel
/// fields, not properties here: each is also read or written from code that has not moved
/// (input-send guards, ConnectDirect/ConnectViaCode, the metrics timer), so the session
/// only ever reports a new value outward -- it never becomes the owner of state something
/// outside dispatch depends on.
///
/// T9.3a moved the connect lifecycle's protocol half here: sending Hello on connect and
/// tracking whether it has been answered (formerly MainViewModel's
/// <c>_awaitingHelloResponse</c>). The transport comes from an injected factory so this
/// project never references a concrete transport (Transport.Tcp today, WebRTC in Phase 4).
/// </summary>
public sealed class ViewerSession : IDisposable, PixelWizard.Core.Ai.IAiContextSource
{
    private readonly ISessionTransport _transport;
    private readonly HelloMessage _ourHello;
    private readonly string _sessionSecret;

    // True from the moment Hello is sent until either any reply arrives or the connection
    // drops -- the viewer-side heuristic for detecting a v1 host (see
    // HelloUnansweredAtDisconnect).
    private bool _awaitingHelloResponse;
    // HandshakeOk arrived and nothing has since (see ApprovalPendingAtDisconnect).
    private bool _awaitingApproval;
    private readonly CollaborationEndpoint _collab;
    private readonly ViewerAiEndpoint _ai;
    private volatile HelloMessage? _peerHello;

    /// <summary>Append-only record of this session's lifecycle and errors (never secrets or content).</summary>
    public ISessionTimeline Timeline { get; }

    private void Log(SessionEventSource src, SessionEventKind kind, SessionEventSeverity sev,
        SessionEventSensitivity sens, string message, IReadOnlyDictionary<string, string>? fields = null)
    {
        try { Timeline.Append(src, kind, sev, sens, message, fields); } catch { }
    }

    private void LogInfo(SessionEventKind kind, string message, SessionEventSource src = SessionEventSource.Viewer) =>
        Log(src, kind, SessionEventSeverity.Info, SessionEventSensitivity.Public, message);

    private void LogException(SessionEventKind kind, Exception ex) =>
        Log(SessionEventSource.System, kind, SessionEventSeverity.Error, SessionEventSensitivity.Personal,
            kind == SessionEventKind.TransportError ? "Transport error" : "Handler error",
            new Dictionary<string, string> { ["type"] = ex.GetType().FullName ?? ex.GetType().Name, ["message"] = ex.Message });

    public ViewerSession(Func<ISessionTransport> transportFactory, HelloMessage ourHello, string sessionSecret = "",
        ISessionTimeline? timeline = null)
    {
        Timeline = timeline ?? new SessionTimeline();
        _collab = new CollaborationEndpoint(ParticipantRole.Viewer, Timeline);
        _collab.Annotations.Changed += () => AnnotationsChanged?.Invoke();
        _collab.Bookmarks.Changed += () => BookmarksChanged?.Invoke();
        _collab.FreezeChanged += f => FreezeChanged?.Invoke(f);
        if (transportFactory == null) throw new ArgumentNullException(nameof(transportFactory));
        _transport = transportFactory() ?? throw new InvalidOperationException("transportFactory returned null");
        _ai = new ViewerAiEndpoint(Timeline, () => CollaborationAvailable(PeerFeatures.AiCopilot),
            m => _transport.SendMessageAsync(m), item => ContextReceived?.Invoke(item));
        _ourHello = ourHello ?? throw new ArgumentNullException(nameof(ourHello));
        _sessionSecret = sessionSecret;
        WatchVideoTrack();
        _transport.Connected += async () =>
        {
            ResetLink();
            _peerHello = null;
            _collab.Reset();
            _ai.Reset();
            _awaitingHelloResponse = true;
            await _transport.SendMessageAsync(new NetworkMessage
            {
                Type = MessageType.Hello,
                Data = _ourHello.Serialize()
            });
        };
        _transport.Connected += () =>
        {
            LogInfo(SessionEventKind.Connected, "Connected to host", SessionEventSource.System);
            NoteConnectedAfterLinkLoss();
            Connected?.Invoke();
        };
        WireRecovery();
        _transport.Disconnected += () =>
        {
            HelloUnansweredAtDisconnect = _awaitingHelloResponse;
            ApprovalPendingAtDisconnect = _awaitingApproval;
            _awaitingHelloResponse = false;
            _awaitingApproval = false;
            _ai.Reset();
            ResetLink();
            LogInfo(SessionEventKind.Disconnected, "Transport disconnected", SessionEventSource.System);
            Disconnected?.Invoke();
        };
        _transport.Error += ex => { LogException(SessionEventKind.TransportError, ex); Error?.Invoke(ex); };
        _transport.HandlerError += ex => { LogException(SessionEventKind.HandlerError, ex); HandlerError?.Invoke(ex); };
        _transport.BytesReceived += n => BytesReceived?.Invoke(n);
        _transport.BytesSent += n => BytesSent?.Invoke(n);
        _transport.MessageReceived += OnTransportMessageReceived;
    }

    public bool IsConnected => _transport.IsConnected;

    // ── Mid-session recovery (P7.2). The rebuilt link is a new transport: Connected redoes Hello and the host approves again. ──

    private bool _linkLossPending;

    /// <summary>True from link loss until the transport reconnects or gives up. Nothing is sent meanwhile.</summary>
    public bool IsRecovering => _transport is IRecoverableTransport { IsRecovering: true };

    /// <summary>The link was lost and recovery began; the host will have to approve again once it is back.</summary>
    public event Action? LinkLost;

    /// <summary>Recovery ended without a link; the argument is a plain message for the user. <see cref="Disconnected"/> follows.</summary>
    public event Action<string>? RecoveryFailed;

    private void WireRecovery()
    {
        if (_transport is not IRecoverableTransport rec) return;
        rec.LinkLost += reason =>
        {
            _awaitingHelloResponse = false;
            _awaitingApproval = false;
            _peerHello = null;
            _collab.Reset();
            _ai.Reset();
            _linkLossPending = true;
            Log(SessionEventSource.System, SessionEventKind.LinkLost, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "Link lost", new Dictionary<string, string> { ["reason"] = reason });
            LogInfo(SessionEventKind.RecoveryStarted, "Recovery started", SessionEventSource.System);
            LinkLost?.Invoke();
        };
        rec.RecoveryFailed += message =>
        {
            _linkLossPending = false;
            Log(SessionEventSource.System, SessionEventKind.RecoveryFailed, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "Recovery failed; the session ends");
            RecoveryFailed?.Invoke(message);
        };
    }

    private void NoteConnectedAfterLinkLoss()
    {
        if (!_linkLossPending) return;
        _linkLossPending = false;
        LogInfo(SessionEventKind.Recovered, "Link recovered; awaiting host approval", SessionEventSource.System);
    }

    /// <summary>The transport's video track, or null when it has none (TCP). The H.264 receiver attaches to this.</summary>
    public IVideoTrackTransport? VideoTrack => _transport as IVideoTrackTransport;

    // A v1 host has no concept of Hello: its own strict pre-handshake gate sees an
    // unrecognized message type and disconnects immediately with zero bytes sent back
    // (nothing like HelloAck/HelloRejected is possible from a build that predates them). So
    // "we sent Hello and the connection closed before any reply arrived" is the only
    // observable signal from this side -- not a positive identification (an ordinary network
    // drop in that same narrow window looks identical), so callers should word it hedged.
    // Snapshotted when the transport reports Disconnected, just before this session's
    // Disconnected fires; read it synchronously inside that handler -- the transport can
    // report Disconnected more than once, and each report takes a fresh snapshot.
    public bool HelloUnansweredAtDisconnect { get; private set; }

    // The host sends HandshakeOk before its consent dialog, then nothing at all until the
    // user allows the viewer: frames, pongs, chat and clipboard all wait for approval. So
    // "HandshakeOk was the last thing received" means the host never allowed this session --
    // it was denied, the host stopped, or the connection dropped while the dialog was open.
    // Snapshotted like HelloUnansweredAtDisconnect, and read the same way.
    public bool ApprovalPendingAtDisconnect { get; private set; }

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Exception>? Error;
    public event Action<Exception>? HandlerError;
    public event Action<int>? BytesReceived;
    public event Action<int>? BytesSent;

    public event Action<byte[]>? FullScreenReceived;
    public event Action<ScreenDelta>? ScreenDeltaReceived;
    public event Action<HelloMessage>? HostHelloAcknowledged;
    public event Action<HelloRejectedMessage>? HostHelloRejected;
    public event Action? HandshakeRejected;
    public event Action<int>? LatencyMeasured;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? ChatReceived;

    /// <summary>Connects to a direct TCP host. Only valid when the transport is an <see cref="ITcpSessionTransport"/>.</summary>
    public Task ConnectAsync(string host, int port, bool useTls = true) => _transport is ITcpSessionTransport tcp
        ? tcp.ConnectAsync(host, port, useTls)
        : throw new InvalidOperationException(
            $"ConnectAsync needs a TCP transport; {_transport.GetType().Name} is established by its own code before the session is created.");
    public void Disconnect()
    {
        _ai.Reset();
        _transport.Disconnect();
    }

    // Outbound message construction (formerly inline in MainViewModel's input/ping/quality/
    // clipboard/chat senders, moved here in T9.4). Guards -- IsConnected, the host's
    // PeerRole, mouse-move de-dupe -- stay with the caller: they read MainViewModel state.
    public Task SendMouseMoveAsync(int x, int y) => Send(MessageType.MouseMove,
        new MouseMoveMessage { X = x, Y = y }.Serialize());
    public Task SendMouseClickAsync(int x, int y, bool leftButton) => Send(MessageType.MouseClick, Click(x, y, leftButton));
    public Task SendMouseDownAsync(int x, int y, bool leftButton) => Send(MessageType.MouseButtonDown, Click(x, y, leftButton));
    public Task SendMouseUpAsync(int x, int y, bool leftButton) => Send(MessageType.MouseButtonUp, Click(x, y, leftButton));
    public Task SendMouseWheelAsync(int x, int y, int deltaX, int deltaY) => Send(MessageType.MouseWheel,
        new MouseWheelMessage { X = x, Y = y, DeltaX = deltaX, DeltaY = deltaY }.Serialize());
    public Task SendKeyAsync(int virtualKey, bool isDown) => Send(isDown ? MessageType.KeyPress : MessageType.KeyRelease,
        new KeyMessage { VirtualKey = virtualKey, IsKeyDown = isDown }.Serialize());
    public Task SendQualityPresetAsync(int index) => Send(MessageType.QualityPreset, BitConverter.GetBytes(index));
    // Carries UtcNow ticks; the host echoes them in a Pong, which LatencyMeasured reports.
    public Task SendPingAsync() => Send(MessageType.Ping, BitConverter.GetBytes(DateTime.UtcNow.Ticks));
    public Task SendClipboardAsync(string text) => Send(MessageType.ClipboardText, Encoding.UTF8.GetBytes(text));
    public Task SendChatAsync(string text) => Send(MessageType.ChatMessage, Encoding.UTF8.GetBytes(text));

    private static byte[] Click(int x, int y, bool leftButton) =>
        new MouseClickMessage { X = x, Y = y, LeftButton = leftButton, RightButton = !leftButton }.Serialize();
    private Task Send(MessageType type, byte[] data) =>
        _transport.SendMessageAsync(new NetworkMessage { Type = type, Data = data });

    // What to do with a message is a pure function of its MessageType
    // (MessageDispatch.ClassifyForViewer, exhaustively unit tested in MessageDispatchTests)
    // -- only how each category is carried out below still touches state, and here that
    // means either replying on the wire or raising an event for MainViewModel to act on.
    private void OnTransportMessageReceived(NetworkMessage msg)
    {
        if (IsRecovering) return; // P7.2: a lost link delivers nothing; a stray message must not reach input or the Hello gate
        // Unconditional, before classification: any reply at all proves the host is
        // Hello-aware, regardless of what it turns out to be.
        _awaitingHelloResponse = false;

        // Collaboration from the host: only when both peers advertised the matching Hello feature bit.
        var collab = MessageDispatch.ClassifyCollaboration(msg.Type);
        if (collab != CollaborationDispatchAction.None)
        {
            _awaitingApproval = false; // anything after HandshakeOk means the host approved
            if (MessageDispatch.IsAiMessage(collab))
            {
                // Dropped unless connected and both Hellos advertise AiCopilot.
                if (CollaborationAvailable(PeerFeatures.AiCopilot)) _ai.Receive(msg);
                return;
            }
            if (CollaborationAvailable(MessageDispatch.RequiredFeature(collab))) _collab.Receive(msg);
            return;
        }

        var action = MessageDispatch.ClassifyForViewer(msg.Type);
        _awaitingApproval = action == ViewerDispatchAction.HandshakeAcknowledged;

        switch (action)
        {
            case ViewerDispatchAction.ApplyFullScreen:
                NoteReceivingPath(MediaPath.Jpeg);
                FullScreenReceived?.Invoke(msg.Data);
                break;
            case ViewerDispatchAction.ApplyScreenDelta:
                NoteReceivingPath(MediaPath.Jpeg);
                ScreenDeltaReceived?.Invoke(ScreenDelta.Deserialize(msg.Data));
                break;
            case ViewerDispatchAction.HostHelloAck:
                var hostHello = HelloMessage.Deserialize(msg.Data);
                _peerHello = hostHello;
                _ = _transport.SendMessageAsync(new NetworkMessage
                {
                    Type = MessageType.Handshake,
                    Data = Encoding.UTF8.GetBytes(_sessionSecret)
                });
                LogInfo(SessionEventKind.HelloAccepted, "Host Hello acknowledged", SessionEventSource.Host);
                HostHelloAcknowledged?.Invoke(hostHello);
                break;
            case ViewerDispatchAction.HostHelloRejected:
                var rejected = HelloRejectedMessage.Deserialize(msg.Data);
                LogInfo(SessionEventKind.HelloRejected, "Host rejected Hello", SessionEventSource.Host);
                HostHelloRejected?.Invoke(rejected);
                break;
            case ViewerDispatchAction.HandshakeAcknowledged:
                break;
            case ViewerDispatchAction.HandshakeRejected:
                LogInfo(SessionEventKind.HandshakeRejected, "Host rejected handshake", SessionEventSource.Host);
                HandshakeRejected?.Invoke();
                break;
            case ViewerDispatchAction.LatencyPong:
                if (msg.Data.Length >= 8)
                {
                    int ms = (int)Math.Max(0,
                        (DateTime.UtcNow - new DateTime(BitConverter.ToInt64(msg.Data, 0), DateTimeKind.Utc))
                        .TotalMilliseconds);
                    NoteRtt(ms);
                    LatencyMeasured?.Invoke(ms);
                }
                break;
            case ViewerDispatchAction.Clipboard:
                ClipboardReceived?.Invoke(Encoding.UTF8.GetString(msg.Data));
                break;
            case ViewerDispatchAction.Chat:
                ChatReceived?.Invoke(Encoding.UTF8.GetString(msg.Data));
                break;
        }
    }

    // ---- Collaboration (Phase 5) ----

    public AnnotationBoard Annotations => _collab.Annotations;
    public FreezeState Freeze => _collab.Freeze;
    public BookmarkBook Bookmarks => _collab.Bookmarks;

    public event Action? AnnotationsChanged;
    public event Action<FreezeState>? FreezeChanged;
    public event Action? BookmarksChanged;

    private bool CollaborationAvailable(PeerFeatures feature) =>
        _transport.IsConnected && HelloMessage.BothSupport(_ourHello, _peerHello, feature);

    // Optimistic: applied to the local board first, then sent. A host clear/remove reconciles it through the same board.
    private Task<ApplyResult> Collab(PeerFeatures feature, Func<CollabOutcome> action)
    {
        if (!CollaborationAvailable(feature)) return Task.FromResult(ApplyResult.Rejected_Unavailable);
        var o = action();
        return o.Message == null ? Task.FromResult(o.Result) : SendThen(o);
    }

    private async Task<ApplyResult> SendThen(CollabOutcome o)
    {
        await _transport.SendMessageAsync(o.Message!).ConfigureAwait(false);
        return o.Result;
    }

    public Task<ApplyResult> AddAnnotationAsync(Annotation a) => Collab(PeerFeatures.Annotations, () => _collab.AddAnnotation(a));
    public Task<ApplyResult> UpdateAnnotationAsync(Annotation a) => Collab(PeerFeatures.Annotations, () => _collab.UpdateAnnotation(a));
    public Task<ApplyResult> RemoveAnnotationAsync(Guid id) => Collab(PeerFeatures.Annotations, () => _collab.RemoveAnnotation(id));
    public Task<ApplyResult> ClearAllAnnotationsAsync() => Collab(PeerFeatures.Annotations, () => _collab.ClearAllAnnotations());
    public Task<ApplyResult> SetFreezeAsync(bool on, FrameRef? frame = null) => Collab(PeerFeatures.FreezeFrame, () => _collab.SetFreeze(on, frame));
    public Task<ApplyResult> AddBookmarkAsync(Bookmark b) => Collab(PeerFeatures.Bookmarks, () => _collab.AddBookmark(b));
    public Task<ApplyResult> UpdateBookmarkAsync(Bookmark b) => Collab(PeerFeatures.Bookmarks, () => _collab.UpdateBookmark(b));
    public Task<ApplyResult> RemoveBookmarkAsync(Guid id) => Collab(PeerFeatures.Bookmarks, () => _collab.RemoveBookmark(id));
    /// <summary>Adds a shared timeline marker (max 80 characters), logged on both timelines with the same id. Needs the Bookmarks feature.</summary>
    public Task<ApplyResult> AddTimelineMarkerAsync(string text) => Collab(PeerFeatures.Bookmarks, () => _collab.AddMarker(text, DateTime.UtcNow));

    /// <summary>This viewer's mirror of the host's AI consent. Reset on every connect, disconnect and stop.</summary>
    public PixelWizard.Core.Ai.AiConsent Consent => _ai.Consent;

    /// <summary>Context from the host, raised only while the local consent allows its scope. Never logged with its text.</summary>
    public event Action<PixelWizard.Core.Ai.AiContextItem>? ContextReceived;

    /// <summary>Asks the host for AI consent. False (nothing sent) when AI is not negotiated or a request is already open.</summary>
    public Task<bool> RequestAiConsentAsync(PixelWizard.Core.Ai.AiConsentRequest request) => _ai.RequestAsync(request);

    /// <summary>Withdraws the request or revokes consent locally at once, then tells the host.</summary>
    public Task RevokeAiAsync() => _ai.RevokeAsync();

    /// <summary>Offers a summary to the host. False, nothing sent, unless connected with AI negotiated. Consent is not required.</summary>
    public Task<bool> ShareAiSummaryAsync(PixelWizard.Core.Ai.AiSummary summary) => _ai.ShareSummaryAsync(summary);

    // ---- Link quality snapshot (P7.1): display-only ----

    private readonly object _linkLock = new();
    private MediaPath _receivingPath = MediaPath.None;
    private double? _rttMs;
    private LinkQualitySnapshot? _linkQuality;
    private bool _videoWatched;

    /// <summary>
    /// What this viewer can tell about the link: transport, the path it is receiving right now (H.264 track or
    /// media-jpeg), and the latest Ping/Pong round trip when one was measured. The host adapts quality; the viewer
    /// only shows it, so <see cref="LinkQualitySnapshot.Rung"/> is always null. Never used for a safety decision.
    /// </summary>
    public LinkQualitySnapshot LinkQuality { get { lock (_linkLock) return _linkQuality ??= BuildLinkQuality(); } }

    /// <summary>Raised when <see cref="LinkQuality"/> changed (path switch, new RTT, disconnect).</summary>
    public event Action<LinkQualitySnapshot>? LinkQualityChanged;

    private string TransportName() => _transport is IVideoTrackTransport ? "webrtc" : _transport is ITcpSessionTransport ? "tcp" : "websocket";

    private LinkQualitySnapshot BuildLinkQuality() =>
        new(TransportName(), _receivingPath, _rttMs, null, null, LinkHealth.Good);

    private void NoteReceivingPath(MediaPath path)
    {
        lock (_linkLock) { if (_receivingPath == path) return; _receivingPath = path; }
        PublishLink();
    }

    private void NoteRtt(double ms)
    {
        lock (_linkLock) _rttMs = ms;
        PublishLink();
    }

    // The H.264 receiver attaches to the track itself; this only observes that access units are arriving.
    private void WatchVideoTrack()
    {
        if (_videoWatched || _transport is not IVideoTrackTransport vt) return;
        _videoWatched = true;
        vt.VideoAccessUnitReceived += (_, _) => NoteReceivingPath(MediaPath.H264);
    }

    private void ResetLink()
    {
        lock (_linkLock) { _receivingPath = MediaPath.None; _rttMs = null; }
        PublishLink();
    }

    private void PublishLink()
    {
        LinkQualitySnapshot next;
        lock (_linkLock)
        {
            next = BuildLinkQuality();
            if (next == _linkQuality) return;
            _linkQuality = next;
        }
        LinkQualityChanged?.Invoke(next);
    }

    public void Dispose()
    {
        _ai.Reset();
        _transport.Dispose();
    }
}
