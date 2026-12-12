using System;
using System.Text;
using System.Threading.Tasks;
using System.Collections.Generic;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// Host-side session: owns the transport a viewer connects to and classifies inbound
/// messages (formerly <c>MainViewModel.OnHostMessage</c>/<c>HandleHello</c>/
/// <c>HandleHandshake</c>, moved here in T9.2b). See <see cref="ViewerSession"/> for the
/// zero-Dispatcher rationale and the events-outward pattern; the same applies here.
///
/// <c>_helloComplete</c>/<c>_handshakeComplete</c> move fully into this class -- unlike
/// ViewerSession's shared fields, nothing outside the old OnHostMessage/HandleHello/
/// HandleHandshake trio ever read or wrote them. <c>_expectedSessionSecret</c> and
/// <c>ourHello</c> are supplied at construction, the same way ViewerSession takes
/// <c>sessionSecret</c> -- both are per-connection config already known before the
/// transport is built.
///
/// Deliberately NOT constructor-injected: the consent callback. It shows an Avalonia
/// dialog (<c>ConsentDialog.Show()</c> in App.axaml.cs), which requires UI-thread
/// affinity -- exactly what this project cannot reference. Handing the delegate to this
/// class and awaiting it here would run that dialog off the UI thread. So the handshake
/// only gets as far as the protocol-level "token verified, HandshakeOk sent" step and
/// raises <see cref="HandshakeVerified"/>; MainViewModel keeps the
/// <c>Dispatcher.UIThread.InvokeAsync(async () => await ConsentCallback(...))</c> block
/// exactly as it stood before this move. This is a deliberate deviation from the T9.1
/// plan note anticipating a Func&lt;string, Task&lt;bool&gt;&gt; constructor parameter --
/// once HandleHandshake's actual code was in front of me, injecting the delegate here
/// turned out to be the wrong shape, not just an unused option.
/// </summary>
public sealed partial class HostSession : IDisposable
{
    private readonly ISessionTransport _transport;
    private readonly HelloMessage _ourHello;
    private readonly string _expectedSessionSecret;
    private bool _helloComplete;
    private bool _handshakeComplete;
    // Set only by Approve(), i.e. after the host explicitly allowed this viewer. Until then
    // nothing is sent to the viewer and nothing it sends is acted on -- otherwise a viewer
    // could watch the screen, or click the host's own consent dialog, while it is open.
    private volatile bool _approved;
    private readonly CollaborationEndpoint _collab;
    private readonly HostAiEndpoint _ai;
    private readonly HostAiContextPublisher _aiPublisher;
    private HelloMessage? _peerHello;
    private IHostVideoPipeline? _video;
    private volatile bool _videoActive;
    private readonly object _videoGate = new();

    /// <summary>Append-only record of this session's lifecycle, consent and errors (never secrets or content).</summary>
    public ISessionTimeline Timeline { get; }

    private void Log(SessionEventSource src, SessionEventKind kind, SessionEventSeverity sev,
        SessionEventSensitivity sens, string message, IReadOnlyDictionary<string, string>? fields = null)
    {
        try { Timeline.Append(src, kind, sev, sens, message, fields); } catch { }
    }

    private void LogInfo(SessionEventKind kind, string message, SessionEventSource src = SessionEventSource.Host) =>
        Log(src, kind, SessionEventSeverity.Info, SessionEventSensitivity.Public, message);

    private void LogException(SessionEventKind kind, Exception ex) =>
        Log(SessionEventSource.System, kind, SessionEventSeverity.Error, SessionEventSensitivity.Personal,
            kind == SessionEventKind.TransportError ? "Transport error" : "Handler error",
            new Dictionary<string, string> { ["type"] = ex.GetType().FullName ?? ex.GetType().Name, ["message"] = ex.Message });

    public HostSession(ISessionTransport transport, HelloMessage ourHello, string expectedSessionSecret = "",
        ISessionTimeline? timeline = null, IAiContextRedactor? aiRedactor = null, TimeProvider? timeProvider = null)
    {
        Timeline = timeline ?? new SessionTimeline();
        _qualityTime = timeProvider ?? TimeProvider.System;
        _collab = new CollaborationEndpoint(ParticipantRole.Host, Timeline);
        _collab.Annotations.Changed += () => AnnotationsChanged?.Invoke();
        _collab.Bookmarks.Changed += () => BookmarksChanged?.Invoke();
        _collab.FreezeChanged += f => FreezeChanged?.Invoke(f);
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _ai = new HostAiEndpoint(Timeline, () => CollaborationAvailable(PeerFeatures.AiCopilot),
            m => _transport.SendMessageAsync(m), () => AiConsentRequested, s => AiSummaryOffered?.Invoke(s),
            () => _aiPublisher?.Start());
        _aiPublisher = new HostAiContextPublisher(Timeline, _ai.Consent, aiRedactor ?? new PatternAiContextRedactor(),
            timeProvider ?? TimeProvider.System, () => CollaborationAvailable(PeerFeatures.AiCopilot), m => _transport.SendMessageAsync(m));
        _ourHello = ourHello ?? throw new ArgumentNullException(nameof(ourHello));
        _expectedSessionSecret = expectedSessionSecret;
        _transport.Connected += () =>
        {
            _helloComplete = false;
            _handshakeComplete = false;
            _approved = false;
            ResetQuality();
            _collab.Reset();
            _ai.Reset();
            LogInfo(SessionEventKind.Connected, "Viewer transport connected", SessionEventSource.System);
            NoteConnectedAfterLinkLoss();
            Connected?.Invoke();
        };
        WireRecovery();
        _transport.Disconnected += () =>
        {
            StopQuality();
            StopVideo();
            DetachCapture();
            _ai.Reset();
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

    // ── Mid-session recovery (P7.2). A recovered link is a NEW transport: Connected (above) resets approval exactly as
    // for a first connection, and Approve() is required again. Nothing here ever approves. ──

    private bool _linkLossPending;

    /// <summary>True from link loss until the transport reconnects or gives up. Nothing is sent, accepted or captured meanwhile.</summary>
    public bool IsRecovering => _transport is IRecoverableTransport { IsRecovering: true };

    /// <summary>True when the current transport is a rebuilt one (the viewer's link dropped and came back); for the consent text only.</summary>
    public bool ReconnectedAfterLinkLoss { get; private set; }

    /// <summary>The link was lost and recovery began: capture/encode, input, collaboration and AI are already stopped.</summary>
    public event Action? LinkLost;

    /// <summary>Recovery ended without a link; the argument is a plain message for the user. <see cref="Disconnected"/> follows.</summary>
    public event Action<string>? RecoveryFailed;

    private void WireRecovery()
    {
        if (_transport is not IRecoverableTransport rec) return;
        rec.LinkLost += reason =>
        {
            // Pause everything now. Approval is dropped too, so a stray late message cannot be treated as approved input;
            // the next Connected resets it again and the host must approve the new link.
            _approved = false;
            _helloComplete = false;
            _handshakeComplete = false;
            StopQuality(); // the adaptive ladder stops before the pipeline, as on every other stop path
            StopVideo();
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
        ReconnectedAfterLinkLoss = _linkLossPending;
        if (!_linkLossPending) return;
        _linkLossPending = false;
        LogInfo(SessionEventKind.Recovered, "Link recovered; awaiting host approval", SessionEventSource.System);
    }

    /// <summary>True once the host approved this viewer and the connection is still up.</summary>
    public bool IsApproved => _approved && _transport.IsConnected;

    /// <summary>
    /// The host's consent decision: from here frames/clipboard/chat go out and viewer input
    /// is raised. Ignored before the handshake is verified, so approval can't precede it.
    /// </summary>
    public void Approve()
    {
        if (!_handshakeComplete) return;
        // Once only per connection: a second call must not build a second pipeline (the first would keep
        // capturing and sending with nothing left holding it). The Connected handler resets _approved.
        if (_approved) return;
        // The media path is decided here and only here, after consent: H.264 when both peers advertise it and
        // the transport carries a video track, with the pipeline built now (D4) and only now. The decision is
        // made before _approved flips, so the JPEG capture loop (gated on IsApproved) never starts for a
        // session that then switches to video.
        StartVideoIfAgreed();
        _approved = true;
        LogInfo(SessionEventKind.Approved, "Viewer approved");
        var path = new Dictionary<string, string> { ["path"] = _videoActive ? "h264" : "jpeg" };
        if (VideoFallbackReason != null) path["fallbackReason"] = VideoFallbackReason;
        Log(SessionEventSource.Host, SessionEventKind.MediaPathSelected, SessionEventSeverity.Info,
            SessionEventSensitivity.Public, "Media path selected", path);
        StartQuality(); // only here, after approval: the adaptive ladder never runs before it
        Approved?.Invoke();
    }

    /// <summary>
    /// Builds the H.264 pipeline when the session should use it. Set by the app; called from
    /// <see cref="Approve"/> only. Null (TCP, Linux, no FFmpeg) means JPEG.
    /// </summary>
    public Func<IHostVideoPipeline?>? VideoPipelineFactory { get; set; }

    /// <summary>True when both peers advertise H.264, so the media path will be the video track if a pipeline starts.</summary>
    public bool UseH264Video => _peerHello != null
        && _transport is IVideoTrackTransport { VideoTrackNegotiated: true }
        && HelloNegotiator.BothSupportH264(_ourHello, _peerHello);

    /// <summary>
    /// True while the H.264 pipeline is running; the JPEG capture loop must stay idle then. A pipeline that
    /// ended on its own (an encoder that failed to re-open, a capture error) reads false, so the JPEG loop
    /// takes over instead of leaving the viewer on a frozen picture.
    /// </summary>
    public bool VideoActive => _videoActive && _video is { IsRunning: true };

    /// <summary>Why H.264 was agreed but not started (the session fell back to media-jpeg); null otherwise.</summary>
    public string? VideoFallbackReason { get; private set; }

    /// <summary>Raised after the host approved the viewer and the media path has been decided.</summary>
    public event Action? Approved;

    private void StartVideoIfAgreed()
    {
        VideoFallbackReason = null;
        if (!UseH264Video) return;
        var factory = VideoPipelineFactory;
        if (factory == null) { VideoFallbackReason = "no video pipeline available"; return; }
        IHostVideoPipeline? pipeline = null;
        try
        {
            pipeline = factory();
            if (pipeline == null) { VideoFallbackReason = "no video pipeline available"; return; }
            if (!pipeline.TryStart(out var reason)) { VideoFallbackReason = reason; pipeline.Dispose(); return; }
        }
        catch (Exception ex)
        {
            VideoFallbackReason = ex.Message;
            try { pipeline?.Dispose(); } catch { }
            return;
        }
        lock (_videoGate)
        {
            if (!_transport.IsConnected) { pipeline.Dispose(); return; }
            _video = pipeline;
            _videoActive = true;
        }
    }

    private void StopVideo()
    {
        IHostVideoPipeline? v;
        lock (_videoGate) { v = _video; _video = null; _videoActive = false; }
        try { v?.Dispose(); } catch { }
    }

    /// <summary>
    /// Asks <paramref name="decider"/> (the host's consent dialog) about this verified viewer
    /// and acts on the answer: an explicit allow approves the session, anything else -- deny,
    /// no decider, a throw or fault (see <see cref="ConsentGate"/>) -- disconnects it. Returns
    /// whether the session ended up approved. Thread affinity is the decider's business: the
    /// app passes one that shows its dialog on the UI thread.
    /// </summary>
    public async Task<bool> ResolveConsentAsync(Func<string, Task<bool>>? decider, string viewer)
    {
        Log(SessionEventSource.Host, SessionEventKind.ConsentRequested, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "Consent requested", new Dictionary<string, string> { ["viewer"] = viewer });
        bool allowed = await ConsentGate.DecideAsync(decider, viewer);
        if (allowed) LogInfo(SessionEventKind.ConsentGranted, "Consent granted");
        else LogInfo(SessionEventKind.ConsentDenied, "Consent denied");
        if (allowed) Approve();
        if (!_approved) Disconnect();
        return _approved;
    }

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Exception>? Error;
    public event Action<Exception>? HandlerError;
    public event Action<int>? BytesReceived;
    public event Action<int>? BytesSent;

    // Hello phase.
    public event Action? IncompatiblePeer;
    public event Action? BadHello;
    public event Action? MalformedHello;
    public event Action<string>? HelloRejectedLocally;

    // Handshake phase.
    public event Action? BadHandshake;
    public event Action? HandshakeTokenInvalid;
    // Fired once the token is verified and HandshakeOk is already on the wire -- consent
    // (UI-thread, may show a dialog) is MainViewModel's job from here, per the class comment.
    public event Action? HandshakeVerified;

    // Post-handshake: fired for every message before classification, mirroring the
    // ResetSessionWatchdog() call site in the original OnHostMessage.
    public event Action? PostHandshakeMessageReceived;

    public event Action<MouseMoveMessage>? MouseMoveReceived;
    public event Action<MouseClickMessage>? MouseClickReceived;
    public event Action<MouseClickMessage>? MouseButtonDownReceived;
    public event Action<MouseClickMessage>? MouseButtonUpReceived;
    public event Action<MouseWheelMessage>? MouseWheelReceived;
    public event Action<KeyMessage>? KeyPressReceived;
    public event Action<KeyMessage>? KeyReleaseReceived;
    public event Action<int>? QualityChanged;
    public event Action<string>? ClipboardReceived;
    public event Action<string>? ChatReceived;

    /// <summary>Listens for a direct TCP viewer. Only valid when the transport is an <see cref="ITcpSessionTransport"/>.</summary>
    public Task StartServerAsync(int port, bool useTls = true) => _transport is ITcpSessionTransport tcp
        ? tcp.StartServerAsync(port, useTls)
        : throw new InvalidOperationException(
            $"StartServerAsync needs a TCP transport; {_transport.GetType().Name} is established by its own code before the session is created.");
    public void Disconnect()
    {
        StopQuality();
        StopVideo();
        _ai.Reset();
        _transport.Disconnect();
    }

    // Outbound frames/clipboard/chat (formerly inline in MainViewModel, moved here in T9.4).
    // A full frame goes out as the raw image bytes; a delta as its serialized form.
    // All three are silently dropped until the session is approved.
    public Task SendFrameAsync(ScreenDelta delta, bool full) => full
        ? Send(MessageType.FullScreen, delta.ImageData)
        : Send(MessageType.ScreenDelta, delta.Serialize());
    public Task SendClipboardAsync(string text) => Send(MessageType.ClipboardText, Encoding.UTF8.GetBytes(text));
    public Task SendChatAsync(string text) => Send(MessageType.ChatMessage, Encoding.UTF8.GetBytes(text));

    private Task Send(MessageType type, byte[] data) => _approved
        ? _transport.SendMessageAsync(new NetworkMessage { Type = type, Data = data })
        : Task.CompletedTask;

    private void OnTransportMessageReceived(NetworkMessage msg)
    {
        if (IsRecovering) return; // P7.2: a lost link delivers nothing; a stray message must not reach input or the Hello gate
        if (!_helloComplete)
        {
            HandleHello(msg);
            return;
        }

        if (!_handshakeComplete)
        {
            HandleHandshake(msg);
            return;
        }

        // Pending consent: drop everything (input, clipboard, chat, quality, ping).
        if (!_approved) return;

        PostHandshakeMessageReceived?.Invoke();

        // Collaboration (annotations, freeze, bookmarks): reaches here only after approval, so everything
        // before approval is dropped above exactly like input. It is additionally dropped after disconnect and
        // unless both peers advertised the matching Hello feature bit. No input type is involved on this path.
        var collab = MessageDispatch.ClassifyCollaboration(msg.Type);
        if (collab != CollaborationDispatchAction.None)
        {
            if (MessageDispatch.IsAiMessage(collab))
            {
                // Dropped unless approved, connected and both Hellos advertise AiCopilot.
                if (CollaborationAvailable(PeerFeatures.AiCopilot)) _ai.Receive(msg);
                return;
            }
            if (CollaborationAvailable(MessageDispatch.RequiredFeature(collab))) _collab.Receive(msg);
            return;
        }

        // What to do with this message is a pure function of its MessageType
        // (MessageDispatch.ClassifyForHost, exhaustively unit tested in
        // MessageDispatchTests) -- only how each category is carried out below still
        // touches state.
        switch (MessageDispatch.ClassifyForHost(msg.Type))
        {
            case HostDispatchAction.MouseMove:
                MouseMoveReceived?.Invoke(ToHostSpace(MouseMoveMessage.Deserialize(msg.Data)));
                break;
            case HostDispatchAction.MouseClick:
                MouseClickReceived?.Invoke(ToHostSpace(MouseClickMessage.Deserialize(msg.Data)));
                break;
            case HostDispatchAction.MouseButtonDown:
                MouseButtonDownReceived?.Invoke(ToHostSpace(MouseClickMessage.Deserialize(msg.Data)));
                break;
            case HostDispatchAction.MouseButtonUp:
                MouseButtonUpReceived?.Invoke(ToHostSpace(MouseClickMessage.Deserialize(msg.Data)));
                break;
            case HostDispatchAction.MouseWheel:
                MouseWheelReceived?.Invoke(ToHostSpace(MouseWheelMessage.Deserialize(msg.Data)));
                break;
            case HostDispatchAction.KeyPress:
                KeyPressReceived?.Invoke(KeyMessage.Deserialize(msg.Data));
                break;
            case HostDispatchAction.KeyRelease:
                KeyReleaseReceived?.Invoke(KeyMessage.Deserialize(msg.Data));
                break;
            case HostDispatchAction.PingReply:
                _ = _transport.SendMessageAsync(new NetworkMessage { Type = MessageType.Pong, Data = msg.Data });
                break;
            case HostDispatchAction.QualityChanged:
                if (msg.Data.Length >= 4)
                    QualityChanged?.Invoke(BitConverter.ToInt32(msg.Data, 0));
                break;
            case HostDispatchAction.Clipboard:
                ClipboardReceived?.Invoke(Encoding.UTF8.GetString(msg.Data));
                break;
            case HostDispatchAction.Chat:
                ChatReceived?.Invoke(Encoding.UTF8.GetString(msg.Data));
                break;
        }
    }

    // ---- Collaboration (Phase 5) ----

    /// <summary>Annotations on the host's screen, from either peer. Reset when a new viewer connects.</summary>
    public AnnotationBoard Annotations => _collab.Annotations;
    /// <summary>Shared freeze-frame state.</summary>
    public FreezeState Freeze => _collab.Freeze;
    /// <summary>Bookmarks from either peer (author-only edits).</summary>
    public BookmarkBook Bookmarks => _collab.Bookmarks;

    public event Action? AnnotationsChanged;
    public event Action<FreezeState>? FreezeChanged;
    public event Action? BookmarksChanged;

    /// <summary>True when collaboration messages of this kind are accepted and sent: approved, connected, and both Hello advertised the bit.</summary>
    private bool CollaborationAvailable(PeerFeatures feature) =>
        _approved && _transport.IsConnected && HelloMessage.BothSupport(_ourHello, _peerHello, feature);

    private Task<ApplyResult> Collab(PeerFeatures feature, Func<CollabOutcome> action)
    {
        if (!CollaborationAvailable(feature)) return Task.FromResult(ApplyResult.Rejected_Unavailable);
        var o = action();
        if (o.Message == null) return Task.FromResult(o.Result);
        return SendThen(o);
    }

    private async Task<ApplyResult> SendThen(CollabOutcome o)
    {
        await _transport.SendMessageAsync(o.Message!).ConfigureAwait(false);
        return o.Result;
    }

    /// <summary>Adds a host-authored annotation and sends it to the viewer. Not applied at all unless collaboration is available.</summary>
    public Task<ApplyResult> AddAnnotation(Annotation a) => Collab(PeerFeatures.Annotations, () => _collab.AddAnnotation(a));
    public Task<ApplyResult> UpdateAnnotation(Annotation a) => Collab(PeerFeatures.Annotations, () => _collab.UpdateAnnotation(a));
    /// <summary>Removes any annotation (the host may remove the viewer's too) and tells the viewer.</summary>
    public Task<ApplyResult> RemoveAnnotation(Guid id) => Collab(PeerFeatures.Annotations, () => _collab.RemoveAnnotation(id));
    /// <summary>Clears every annotation locally and sends clear-all to the viewer.</summary>
    public Task<ApplyResult> ClearAllAnnotations() => Collab(PeerFeatures.Annotations, () => _collab.ClearAllAnnotations());
    public Task<ApplyResult> SetFreeze(bool on, FrameRef? frame = null) => Collab(PeerFeatures.FreezeFrame, () => _collab.SetFreeze(on, frame));
    public Task<ApplyResult> AddBookmark(Bookmark b) => Collab(PeerFeatures.Bookmarks, () => _collab.AddBookmark(b));
    public Task<ApplyResult> UpdateBookmark(Bookmark b) => Collab(PeerFeatures.Bookmarks, () => _collab.UpdateBookmark(b));
    public Task<ApplyResult> RemoveBookmark(Guid id) => Collab(PeerFeatures.Bookmarks, () => _collab.RemoveBookmark(id));
    /// <summary>Adds a shared timeline marker (max 80 characters), logged on both timelines with the same id. Needs the Bookmarks feature.</summary>
    public Task<ApplyResult> AddTimelineMarker(string text) => Collab(PeerFeatures.Bookmarks, () => _collab.AddMarker(text, DateTime.UtcNow));

    /// <summary>This host's single AI consent. Reset on every connect, disconnect and stop. Nothing is shared unless it is Granted.</summary>
    public AiConsent Consent => _ai.Consent;

    /// <summary>
    /// Raised when the viewer asks to use an AI copilot. The handler shows the consent dialog and returns the scopes
    /// the user allows. No handler, an exception, or <see cref="AiScopes.None"/> is a deny; the result is clamped to
    /// what was requested and what the host can grant.
    /// </summary>
    public event Func<AiConsentRequest, Task<AiScopes>>? AiConsentRequested;

    /// <summary>Raised when the viewer offers an AI summary. Never displayed automatically.</summary>
    public event Action<AiSummary>? AiSummaryOffered;

    /// <summary>The host withdraws AI consent now and tells the viewer.</summary>
    public Task RevokeAi() => _ai.RevokeAsync();

    private void HandleHello(NetworkMessage msg)
    {
        if (HelloCompatibility.LooksLikeV1Peer(msg.Type))
        {
            // A v1 viewer has no concept of Hello -- its first message is always Handshake.
            // This is a distinct, positively-identified case, not a generic bad-hello
            // failure: the peer isn't malformed, it's just too old to negotiate at all.
            LogInfo(SessionEventKind.HelloRejected, "Incompatible (v1) peer");
            IncompatiblePeer?.Invoke();
            _transport.Disconnect();
            return;
        }

        if (msg.Type != MessageType.Hello)
        {
            LogInfo(SessionEventKind.HelloRejected, "Expected Hello, got another message");
            BadHello?.Invoke();
            _transport.Disconnect();
            return;
        }

        HelloMessage remoteHello;
        try
        {
            remoteHello = HelloMessage.Deserialize(msg.Data);
        }
        catch (Exception)
        {
            LogInfo(SessionEventKind.HelloRejected, "Malformed Hello");
            MalformedHello?.Invoke();
            _transport.Disconnect();
            return;
        }

        var rejectReason = HelloNegotiator.Evaluate(_ourHello, remoteHello);
        if (rejectReason != null)
        {
            string reasonText = rejectReason == HelloRejectReason.VersionMismatch
                ? $"viewer protocol v{remoteHello.ProtocolVersion} is incompatible with this host's v{ProtocolVersions.Current}"
                : "viewer and host share no compatible codec";
            _ = _transport.SendMessageAsync(new NetworkMessage
            {
                Type = MessageType.HelloRejected,
                Data = new HelloRejectedMessage { Reason = rejectReason.Value, Message = reasonText }.Serialize()
            });
            LogInfo(SessionEventKind.HelloRejected, reasonText);
            HelloRejectedLocally?.Invoke(reasonText);
            _transport.Disconnect();
            return;
        }

        _helloComplete = true;
        _peerHello = remoteHello;
        LogInfo(SessionEventKind.HelloAccepted, "Hello accepted");
        _ = _transport.SendMessageAsync(new NetworkMessage
        {
            Type = MessageType.HelloAck,
            Data = _ourHello.Serialize()
        });
    }

    private void HandleHandshake(NetworkMessage msg)
    {
        if (msg.Type != MessageType.Handshake)
        {
            LogInfo(SessionEventKind.HandshakeRejected, "Expected Handshake, got another message");
            BadHandshake?.Invoke();
            _transport.Disconnect();
            return;
        }

        string secret = Encoding.UTF8.GetString(msg.Data);
        // For a direct (non-router) connection, _expectedSessionSecret is never set and
        // stays "", matching the "" the host sends for the same reason -- there is no
        // channel to share a secret out-of-band when a user just types an IP address, so
        // this check is a deliberate no-op on that path, not a bug. The consent dialog
        // (MainViewModel, after HandshakeVerified) is the sole gate for direct connections.
        // See README "Security" for the full trust model of both connection paths.
        if (secret != _expectedSessionSecret)
        {
            _ = _transport.SendMessageAsync(new NetworkMessage { Type = MessageType.HandshakeFailed });
            LogInfo(SessionEventKind.HandshakeRejected, "Handshake token invalid");
            HandshakeTokenInvalid?.Invoke();
            _transport.Disconnect();
            return;
        }

        _handshakeComplete = true;
        _ = _transport.SendMessageAsync(new NetworkMessage { Type = MessageType.HandshakeOk });
        LogInfo(SessionEventKind.HandshakeVerified, "Handshake verified");
        HandshakeVerified?.Invoke();
    }

    public void Dispose()
    {
        StopQuality();
        StopVideo();
        DetachCapture();
        _ai.Reset();
        _transport.Dispose();
    }
}
