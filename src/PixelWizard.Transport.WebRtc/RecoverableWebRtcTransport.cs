using PixelWizard.Core.Interfaces;
using PixelWizard.Protocol;
using PixelWizard.Signaling;

namespace PixelWizard.Transport.WebRtc
{
    /// <summary>
    /// A <see cref="WebRtcTransport"/> that survives a network change (P7.2). The stack cannot restart ICE with new
    /// credentials, so recovery rebuilds the link: when a connected link fails (ICE failed or closed, the signaling
    /// socket dropped, or the peer rejoined first) and a rejoin token exists, this transport is <i>recovering</i> for at
    /// most <see cref="RecoveryWindow"/>. It rejoins the same router room on a NEW socket, then runs a NEW peer
    /// connection and the usual offer/answer over it (the host offers). That is a new transport to the sessions:
    /// <see cref="Connected"/> fires again, so the host's approval is reset exactly as for a first connection and
    /// nothing flows until the host approves again. Nothing is ever approved here.
    ///
    /// While recovering <see cref="IsConnected"/> is false and sends are dropped. When the window runs out, the rejoin is
    /// rejected, or the peer is gone, <see cref="RecoveryFailed"/> then <see cref="Disconnected"/> fire. A link that
    /// fails before it first connects is not recovered (the caller starts over, as before). The caller owns the
    /// signaling client until <see cref="EstablishAsync"/> returns, then this transport does.
    /// </summary>
    public sealed class RecoverableWebRtcTransport : ISessionTransport, IVideoTrackTransport, IRecoverableTransport
    {
        /// <summary>The one client constant for the recovery window. Matches the router's SIGNAL_REJOIN_WINDOW (docs/SIGNALING.md).</summary>
        public static readonly TimeSpan RecoveryWindow = TimeSpan.FromSeconds(30);

        /// <summary>What the user is told when recovery gives up. Plain: no code, no jargon.</summary>
        public const string RecoveryFailedMessage =
            "The connection could not be restored. To continue, start again with a new code; the host will need to approve again.";

        private readonly Func<WebRtcTransport> _innerFactory;
        private readonly Func<SignalingClient> _signalingFactory;
        private readonly WebRtcRole _role;
        private readonly CancellationTokenSource _life = new();
        private readonly object _gate = new();

        private WebRtcTransport? _inner;
        private SignalingClient? _signaling;
        private bool _forceRelay;
        private volatile bool _everConnected;
        private volatile bool _recovering;
        private volatile bool _stopRequested;
        private string _lossReason = "link lost";
        private Exception? _pendingError;
        private int _ended;

        /// <param name="innerFactory">Makes a fresh, unestablished transport (set EnableVideoTrack there). Its signaling ownership is overridden.</param>
        /// <param name="signalingFactory">Makes a fresh, unconnected client for the same router; used for each rejoin.</param>
        public RecoverableWebRtcTransport(Func<WebRtcTransport> innerFactory, Func<SignalingClient> signalingFactory, WebRtcRole role)
        {
            _innerFactory = innerFactory ?? throw new ArgumentNullException(nameof(innerFactory));
            _signalingFactory = signalingFactory ?? throw new ArgumentNullException(nameof(signalingFactory));
            _role = role;
        }

        /// <summary>How long recovery may last. Defaults to <see cref="RecoveryWindow"/>; only tests change it.</summary>
        public TimeSpan Window { get; set; } = RecoveryWindow;

        /// <summary>First wait between rejoin attempts while the network is still down; doubles up to 8 s.</summary>
        public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

        /// <summary>How long one rebuilt peer connection may take to open before recovery tries again. Default 15 s.</summary>
        public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(15);

        /// <summary>The first establishment's timeout (see <see cref="WebRtcTransport.EstablishTimeout"/>). Default 60 s.</summary>
        public TimeSpan EstablishTimeout { get; set; } = TimeSpan.FromSeconds(60);

        public bool IsRecovering => _recovering;
        public bool IsConnected => !_recovering && Volatile.Read(ref _ended) == 0 && (_inner?.IsConnected ?? false);

        public event Action<NetworkMessage>? MessageReceived;
        public event Action? Connected;
        public event Action? Disconnected;
        public event Action<Exception>? Error;
        public event Action<Exception>? HandlerError;
        public event Action<int>? BytesReceived;
        public event Action<int>? BytesSent;
        public event Action<string>? LinkLost;
        public event Action<string>? RecoveryFailed;
        public event Action<byte[], uint>? VideoAccessUnitReceived;
        public event Action? KeyframeRequested;

        public bool VideoTrackNegotiated => !_recovering && (_inner?.VideoTrackNegotiated ?? false);

        /// <summary>Test hook: the live inner transport (null between links).</summary>
        internal WebRtcTransport? Inner => _inner;

        /// <summary>Test hook: behave as if a first link had connected over <paramref name="signaling"/> (already joined).</summary>
        internal void MarkConnectedForTest(SignalingClient signaling) { _signaling = signaling; _everConnected = true; }

        /// <summary>Test hook: the link is lost now; recovery starts as it would after an ICE failure.</summary>
        internal void LoseLinkForTest(string reason = "test") => StartRecovery(reason);

        /// <summary>Establishes the first link over <paramref name="signaling"/> (already registered/joined). Not recovered if it fails.</summary>
        public async Task EstablishAsync(SignalingClient signaling, TurnInfo? turn, bool forceRelay = false, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(signaling);
            _signaling = signaling;
            _forceRelay = forceRelay;
            var inner = NewInner(EstablishTimeout);
            await inner.EstablishAsync(signaling, turn, _role, forceRelay, ct).ConfigureAwait(false);
        }

        public Task SendMessageAsync(NetworkMessage message)
        {
            var inner = _inner;
            if (_recovering || inner == null) return Task.CompletedTask; // nothing is queued across a lost link
            return inner.SendMessageAsync(message);
        }

        public void SendVideoAccessUnit(byte[] annexB, uint durationRtpUnits)
        {
            if (!_recovering) _inner?.SendVideoAccessUnit(annexB, durationRtpUnits);
        }

        public void RequestKeyframe()
        {
            if (!_recovering) _inner?.RequestKeyframe();
        }

        /// <summary>Ends the session now, also during recovery: sends bye if a socket is up so the router ends the room.</summary>
        public void Disconnect()
        {
            _stopRequested = true;
            Finish(sendBye: true, failureMessage: null);
        }

        public void Dispose() => Finish(sendBye: _everConnected, failureMessage: null);

        // ── wiring ───────────────────────────────────────────────────────────────

        private WebRtcTransport NewInner(TimeSpan establishTimeout)
        {
            var inner = _innerFactory();
            inner.OwnsSignaling = false;
            inner.EstablishTimeout = establishTimeout;
            bool Current() => ReferenceEquals(inner, _inner);
            inner.MessageReceived += m => { if (Current()) MessageReceived?.Invoke(m); };
            inner.BytesReceived += n => { if (Current()) BytesReceived?.Invoke(n); };
            inner.BytesSent += n => { if (Current()) BytesSent?.Invoke(n); };
            inner.HandlerError += e => { if (Current()) HandlerError?.Invoke(e); };
            inner.Error += e => { if (Current()) _pendingError = e; }; // reported only if the session really ends
            inner.VideoAccessUnitReceived += (b, t) => { if (Current()) VideoAccessUnitReceived?.Invoke(b, t); };
            inner.KeyframeRequested += () => { if (Current()) KeyframeRequested?.Invoke(); };
            inner.Connected += () =>
            {
                if (!Current() || Volatile.Read(ref _ended) != 0) return;
                _everConnected = true;
                _recovering = false;
                Connected?.Invoke(); // a new transport: the session redoes its handshake and the host approves again
            };
            inner.PeerRejoined += () =>
            {
                if (!Current() || Volatile.Read(ref _ended) != 0 || _recovering) return;
                _lossReason = "peer rejoined";
                inner.Abandon(); // its Disconnected starts our recovery
            };
            inner.Disconnected += () => OnInnerDown(inner);
            _inner = inner;
            return inner;
        }

        private void OnInnerDown(WebRtcTransport inner)
        {
            if (!ReferenceEquals(inner, _inner) || Volatile.Read(ref _ended) != 0) return;
            bool recoverable = _everConnected && !inner.EndedByPeer && !_stopRequested && _signaling?.RejoinToken != null;
            if (!recoverable)
            {
                Finish(sendBye: false, failureMessage: _recovering ? RecoveryFailedMessage : null);
                return;
            }
            StartRecovery(_pendingError?.Message ?? _lossReason);
        }

        // ── recovery ─────────────────────────────────────────────────────────────

        private void StartRecovery(string reason)
        {
            lock (_gate)
            {
                if (_recovering) return; // an attempt that failed while already recovering just loops
                _recovering = true;
            }
            _pendingError = null;
            try { LinkLost?.Invoke(reason); } catch { }
            _ = Task.Run(RecoverAsync);
        }

        private async Task RecoverAsync()
        {
            using var window = CancellationTokenSource.CreateLinkedTokenSource(_life.Token);
            window.CancelAfter(Window);
            var ct = window.Token;
            var started = DateTime.UtcNow;
            var delay = RetryDelay;
            try
            {
                while (true)
                {
                    var old = _signaling!;
                    var next = _signalingFactory();
                    RejoinedMessage rejoined;
                    try { rejoined = await next.RejoinAsync(old.RejoinToken!, ct).ConfigureAwait(false); }
                    catch (SignalingErrorException) { throw; } // rejected: the room is gone or the token spent
                    catch (Exception) when (!ct.IsCancellationRequested)
                    {
                        // The network is probably still down. The router never saw the token, so try again.
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                        delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 8));
                        continue;
                    }
                    _signaling = next;
                    _ = Task.Run(async () => { try { await old.DisposeAsync().ConfigureAwait(false); } catch { } });

                    try
                    {
                        if (!rejoined.PeerPresent) await next.WaitForPeerRejoinedAsync(ct).ConfigureAwait(false);
                        var remaining = Window - (DateTime.UtcNow - started);
                        var inner = NewInner(remaining < AttemptTimeout ? remaining : AttemptTimeout);
                        await inner.EstablishAsync(next, rejoined.Turn, _role, _forceRelay, ct).ConfigureAwait(false);
                        return; // Connected already fired for the new transport
                    }
                    catch (Exception) when (!ct.IsCancellationRequested && Volatile.Read(ref _ended) == 0 && _inner is not { EndedByPeer: true })
                    {
                        // The new link did not open (or the peer was not there yet): rejoin again with the new token.
                        _inner?.Abandon();
                        await Task.Delay(delay, ct).ConfigureAwait(false);
                        delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 8));
                    }
                }
            }
            catch (Exception) when (Volatile.Read(ref _ended) != 0) { /* stopped by the user */ }
            catch (Exception)
            {
                Finish(sendBye: true, failureMessage: RecoveryFailedMessage);
            }
        }

        // ── ending ───────────────────────────────────────────────────────────────

        private void Finish(bool sendBye, string? failureMessage)
        {
            if (Interlocked.Exchange(ref _ended, 1) != 0) return;
            bool wasRecovering = _recovering;
            _recovering = false;
            try { _life.Cancel(); } catch (ObjectDisposedException) { }
            var inner = _inner;
            var signaling = _signaling;
            var error = _stopRequested ? null : _pendingError;
            try { inner?.Abandon(); } catch { }
            if (error != null && failureMessage == null) { try { Error?.Invoke(error); } catch { } }
            if (failureMessage != null && (wasRecovering || _everConnected)) { try { RecoveryFailed?.Invoke(failureMessage); } catch { } }
            try { Disconnected?.Invoke(); } catch { }
            if (signaling != null)
            {
                _ = Task.Run(async () =>
                {
                    if (sendBye)
                    {
                        using var t = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        try { await signaling.SendByeAsync("disconnect", t.Token).ConfigureAwait(false); } catch { }
                    }
                    try { await signaling.DisposeAsync().ConfigureAwait(false); } catch { }
                });
            }
        }
    }
}
