using System;
using System.Collections.Generic;
using System.IO;
using System.Reactive;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Overlay;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using PixelWizard.Media;
using PixelWizard.Media.H264;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Signaling;
using PixelWizard.Transport.Tcp;
using PixelWizard.Transport.WebSocket;

namespace PixelWizard.AvaloniaClient.ViewModels;

// What the host role needs from the window around it.
public interface IHostShell
{
    string Status { set; }
    // False when there is no clipboard to write to.
    bool TryWriteClipboard(string text);
}

public sealed class HostViewModel : ReactiveObject, IDisposable
{
    // Captured once: session events arrive on background threads, possibly after Dispose. Posting to
    // this instance, not the static Dispatcher.UIThread, means a late event never creates or reaches
    // a different dispatcher (in headless tests one is reset per test; in the app there is only one).
    private readonly Dispatcher _ui = Dispatcher.UIThread;

    private readonly IHostShell     _shell;
    private readonly ChatViewModel  _chat;
    private readonly AppSettings    _settings;
    private readonly IRelayConnector _relay;
    private readonly HelloMessage   _ourHello;
    private readonly IHostProvider  _hostProvider;
    private readonly int            _webViewerPort;

    public HostViewModel(IHostShell shell, ChatViewModel chat, AppSettings settings, IRelayConnector relay,
        HelloMessage ourHello, IHostProvider hostProvider, int webViewerPort = 9001)
    {
        _shell         = shell;
        _chat          = chat;
        _settings      = settings;
        _relay         = relay;
        _ourHello      = ourHello;
        _hostProvider  = hostProvider;
        _webViewerPort = webViewerPort;

        StartDirectHostCommand    = ReactiveCommand.CreateFromTask(StartDirectHost);
        RegisterHostCommand       = ReactiveCommand.CreateFromTask(RegisterWithRouter);
        StopHostCommand           = ReactiveCommand.Create(Stop);
        CopyCodeCommand           = ReactiveCommand.Create(CopyCode);
        ToggleSessionNotesCommand = ReactiveCommand.Create(() => { SessionNotesVisible = !SessionNotesVisible; });
        ToggleDrawingsCommand     = ReactiveCommand.Create(() => { if (Overlay.IsVisible) Overlay.Hide(); else Overlay.Show(); });
        ClearDrawingsCommand      = ReactiveCommand.CreateFromTask(async () => { await Overlay.ClearAll(); });
        UnfreezeCommand           = ReactiveCommand.CreateFromTask(async () => { await Overlay.Unfreeze(); });
        // Overlay events come from transport threads; the bound properties change on the UI thread.
        Overlay.Changed += () => _ui.Post(RaiseOverlayProperties);

        if (!string.IsNullOrWhiteSpace(_settings.LastRouterAddress))
            HostRouterAddress = _settings.LastRouterAddress;
    }

    /// <summary>What the helper has drawn on this screen, and the host-local hide toggle. Attached on approval only; reset on disconnect and stop.</summary>
    public HostOverlayModel Overlay { get; } = new();

    /// <summary>The host's AI step: the separate consent prompt, the "AI assistant is on" indicator and the summary notice. Off unless a viewer asks and this host's user allows it.</summary>
    public HostAiViewModel Ai { get; } = new();

    public bool CanHost => _hostProvider.IsAvailable;

    // ── Host properties ───────────────────────────────────────────────────────

    private string _hostPort = "8888";
    public string HostPort { get => _hostPort; set => this.RaiseAndSetIfChanged(ref _hostPort, value); }

    private string _hostRouterAddress = "localhost:9000";
    public string HostRouterAddress { get => _hostRouterAddress; set => this.RaiseAndSetIfChanged(ref _hostRouterAddress, value); }

    private bool _useRouterForHost;
    public bool UseRouterForHost
    {
        get => _useRouterForHost;
        set
        {
            this.RaiseAndSetIfChanged(ref _useRouterForHost, value);
            this.RaisePropertyChanged(nameof(ShowDirectHostPanel));
            this.RaisePropertyChanged(nameof(ShowRouterHostPanel));
        }
    }
    public bool ShowDirectHostPanel => !_useRouterForHost;
    public bool ShowRouterHostPanel =>  _useRouterForHost;

    private int _hostQualityIndex = 1;
    public int HostQualityIndex { get => _hostQualityIndex; set => this.RaiseAndSetIfChanged(ref _hostQualityIndex, value); }

    private bool _hostTlsEnabled = true;
    public bool HostTlsEnabled { get => _hostTlsEnabled; set => this.RaiseAndSetIfChanged(ref _hostTlsEnabled, value); }

    private string _hostConnectionCode = "";
    public string HostConnectionCode { get => _hostConnectionCode; set => this.RaiseAndSetIfChanged(ref _hostConnectionCode, value); }

    private string _hostStatus = "Not started";
    public string HostStatus
    {
        get => _hostStatus;
        set { this.RaiseAndSetIfChanged(ref _hostStatus, value); RaisePlainStatus(); }
    }

    private bool _isHostRunning;
    public bool IsHostRunning
    {
        get => _isHostRunning;
        set { this.RaiseAndSetIfChanged(ref _isHostRunning, value); RaisePlainStatus(); }
    }

    /// <summary>The status in plain words for the Calm Helper surfaces. The technical HostStatus stays for logs and tests.</summary>
    public string PlainStatus => HostWording.Plain(_hostStatus, _isHostRunning);
    public bool IsSharingNow => !_isReconnecting && HostWording.IsSharing(_hostStatus, _isHostRunning);

    private void RaisePlainStatus()
    {
        this.RaisePropertyChanged(nameof(PlainStatus));
        this.RaisePropertyChanged(nameof(IsSharingNow));
    }

    private bool _showCodeCard;
    public bool ShowCodeCard { get => _showCodeCard; set => this.RaiseAndSetIfChanged(ref _showCodeCard, value); }

    private string _webViewerUrl = "";
    public string WebViewerUrl { get => _webViewerUrl; set => this.RaiseAndSetIfChanged(ref _webViewerUrl, value); }

    private bool _showWebViewer;
    public bool ShowWebViewer { get => _showWebViewer; set => this.RaiseAndSetIfChanged(ref _showWebViewer, value); }

    // ── Feature 2: Monitor selection ──────────────────────────────────────────

    private IReadOnlyList<MonitorInfo> _availableMonitors = new List<MonitorInfo>();
    public IReadOnlyList<MonitorInfo> AvailableMonitors
    {
        get => _availableMonitors;
        set => this.RaiseAndSetIfChanged(ref _availableMonitors, value);
    }

    private int _selectedMonitorIndex = 0;
    public int SelectedMonitorIndex
    {
        get => _selectedMonitorIndex;
        set => this.RaiseAndSetIfChanged(ref _selectedMonitorIndex, value);
    }

    public void LoadMonitors()
    {
        try { AvailableMonitors = _hostProvider.ListMonitors(); }
        catch { AvailableMonitors = new List<MonitorInfo> { new MonitorInfo(0, "Default", 1920, 1080, true) }; }
    }

    // ── Feature 6: Session notes ──────────────────────────────────────────────

    private string _sessionNotes = "";
    public string SessionNotes { get => _sessionNotes; set => this.RaiseAndSetIfChanged(ref _sessionNotes, value); }

    private bool _sessionNotesVisible;
    public bool SessionNotesVisible
    {
        get => _sessionNotesVisible;
        set => this.RaiseAndSetIfChanged(ref _sessionNotesVisible, value);
    }

    private DateTime _sessionStartTime;
    private string   _sessionRemoteEndpoint = "";

    // ── Feature 7: System tray tooltip ────────────────────────────────────────

    private string _trayTooltip = "Idle";
    public string TrayTooltip { get => _trayTooltip; set => this.RaiseAndSetIfChanged(ref _trayTooltip, value); }

    // ── Feature 8: Viewing badge callbacks ────────────────────────────────────

    // P7.2: true while the viewer's link is being rebuilt after a network change. The badge then reads "Reconnecting…".
    private bool _isReconnecting;
    public bool IsReconnecting
    {
        get => _isReconnecting;
        private set
        {
            if (_isReconnecting == value) return;
            this.RaiseAndSetIfChanged(ref _isReconnecting, value);
            this.RaisePropertyChanged(nameof(IsSharingNow));
            this.RaisePropertyChanged(nameof(ShowSharingLine));
        }
    }
    /// <summary>The badge's "Screen is being shared" line: hidden while reconnecting or while sharing is paused, because the
    /// pause notice says what is happening instead. The session-active border stays on in both cases.</summary>
    public bool ShowSharingLine => !_isReconnecting && !_isCaptureWithheld;

    // P7.5: informational only. True while the capture withholds frames because an overlay or badge window could not
    // be excluded yet (fail closed). Mirrors HostSession; it never approves, starts, stops or sends anything.
    private bool _isCaptureWithheld;
    public bool IsCaptureWithheld
    {
        get => _isCaptureWithheld;
        private set
        {
            if (_isCaptureWithheld == value) return;
            this.RaiseAndSetIfChanged(ref _isCaptureWithheld, value);
            this.RaisePropertyChanged(nameof(ShowSharingLine));
            this.RaisePropertyChanged(nameof(CaptureWithheldText));
        }
    }

    /// <summary>Plain-language notice for the host while <see cref="IsCaptureWithheld"/>; empty otherwise.</summary>
    public string CaptureWithheldText => _isCaptureWithheld ? HostWording.CaptureWithheld : "";

    public Action? ShowViewingBadgeCallback { get; set; }
    public Action? HideViewingBadgeCallback { get; set; }

    // ── Annotation overlay controls (session bar / badge) ─────────────────────

    /// <summary>The drawing controls exist only while an approved session is attached.</summary>
    public bool ShowDrawingControls => Overlay.IsActive;
    public bool DrawingsHidden => !Overlay.IsVisible;
    public string ToggleDrawingsLabel => Overlay.IsVisible ? "Hide drawings" : "Show drawings";
    public string ToggleDrawingsAutomationName => Overlay.IsVisible
        ? "Hide the helper's drawings on this screen" : "Show the helper's drawings on this screen";
    public bool HelperIsDrawing => Overlay.HelperIsDrawing;
    public bool ShowFreezeIndicator => Overlay.IsFrozen;
    public string FreezeIndicatorText => Overlay.FreezeIndicatorText ?? "";

    private void RaiseOverlayProperties()
    {
        this.RaisePropertyChanged(nameof(ShowDrawingControls));
        this.RaisePropertyChanged(nameof(DrawingsHidden));
        this.RaisePropertyChanged(nameof(ToggleDrawingsLabel));
        this.RaisePropertyChanged(nameof(ToggleDrawingsAutomationName));
        this.RaisePropertyChanged(nameof(HelperIsDrawing));
        this.RaisePropertyChanged(nameof(ShowFreezeIndicator));
        this.RaisePropertyChanged(nameof(FreezeIndicatorText));
    }

    // ── Commands ──────────────────────────────────────────────────────────────

    /// <summary>Host-local: stops or resumes drawing the helper's marks here. Never changes the shared board.</summary>
    public ReactiveCommand<Unit, Unit> ToggleDrawingsCommand { get; }
    /// <summary>Removes every drawing for both sides (the viewer sees a clear-all).</summary>
    public ReactiveCommand<Unit, Unit> ClearDrawingsCommand  { get; }
    /// <summary>Ends a shared freeze-frame.</summary>
    public ReactiveCommand<Unit, Unit> UnfreezeCommand       { get; }

    public ReactiveCommand<Unit, Unit> StartDirectHostCommand    { get; }
    public ReactiveCommand<Unit, Unit> RegisterHostCommand       { get; }
    public ReactiveCommand<Unit, Unit> StopHostCommand           { get; }
    public ReactiveCommand<Unit, Unit> CopyCodeCommand           { get; }
    public ReactiveCommand<Unit, Unit> ToggleSessionNotesCommand { get; }

    // ── Internal state ────────────────────────────────────────────────────────

    private HostListener?         _hostListener;
    private CaptureLoop?          _captureLoop;
    private IRawScreenCapture?    _rawCapture;
    private object?               _capture;
    private IInputInjector?       _input;
    private WebSocketHostServer?  _wsServer;
    private CancellationTokenSource? _announceCts;

    private System.Timers.Timer? _sessionWatchdog;

    private string _expectedSessionSecret = "";
    private int    _activeHostPort = 8888;

    // The session that is listening or connected, however it was established.
    private HostSession? CurrentSession => _hostListener?.Current ?? _relayRound?.Session;

    // Decides whether an authenticated viewer may see this screen. Anything but an
    // explicit true denies (see ConsentGate).
    public Func<string, Task<bool>>? ConsentCallback { get; set; }

    // ── Host mode ─────────────────────────────────────────────────────────────

    private async Task StartDirectHost()
    {
        if (!_hostProvider.IsAvailable) { _shell.Status = "Host not available on this platform"; return; }
        if (!int.TryParse(HostPort, out int port)) port = 8888;
        _expectedSessionSecret = "";
        _activeHostPort        = port;
        _shell.Status = "Starting host…";
        try
        {
            SetupHostServices();
            await ListenWithoutWaitingForAViewer(port);
            _captureLoop!.Start();
            _announceCts = new CancellationTokenSource();
            _ = NetworkDiscovery.AnnounceAsync(_activeHostPort, _announceCts.Token);
            string lanIp = GetLanIp();
            HostStatus    = $"Listening — tell viewer to connect to {lanIp}:{port}";
            _shell.Status = $"Host ready. Viewer address: {lanIp}:{port}";
        }
        catch (Exception ex) { StopAfterFailedStart(ex); }
    }

    private static string GetLanIp()
    {
        foreach (var ip in System.Net.Dns.GetHostEntry(System.Net.Dns.GetHostName()).AddressList)
            if (ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                !System.Net.IPAddress.IsLoopback(ip))
                return ip.ToString();
        return "127.0.0.1";
    }

    // Router mode: pair through the router's /signal, then run the same session over WebRTC. The room
    // code is one-time use, so after a session ends the host registers again (new code) and keeps waiting,
    // the way the direct path listens again.
    private async Task RegisterWithRouter()
    {
        if (!_hostProvider.IsAvailable) { _shell.Status = "Host not available on this platform"; return; }
        var (host, port) = RouterEndpoint.Parse(HostRouterAddress);
        _shell.Status = "Registering with router…";
        try
        {
            SetupHostServices();
            await BeginRelayRoundAsync(host, port);
            _settings.LastRouterAddress = HostRouterAddress;
            _settings.Save();
            _captureLoop!.Start();
        }
        catch (OperationCanceledException) when (_relayRound == null) { /* Stopped while registering */ }
        catch (Exception ex) { StopAfterFailedStart(ex); }
    }

    // One registration and the session it leads to. Replacing or stopping a round disposes the old one,
    // and every late event checks it is still the current round (see WireHostSession's isCurrent).
    private sealed class RelayRound : IDisposable
    {
        public readonly CancellationTokenSource Cts = new();
        public volatile IRelayHostRegistration? Registration;
        public volatile HostSession? Session;

        public void Dispose()
        {
            Session?.Disconnect();
            Cts.Cancel();
            var registration = Registration;
            if (registration != null) _ = registration.DisposeAsync().AsTask();
            Session?.Dispose();
        }
    }

    private RelayRound? _relayRound;

    private async Task BeginRelayRoundAsync(string host, int port)
    {
        var round = new RelayRound();
        var old = _relayRound;
        _relayRound = round;
        old?.Dispose();

        var registration = await _relay.RegisterHostAsync(host, port, round.Cts.Token);
        if (_relayRound != round) { await registration.DisposeAsync(); return; }
        round.Registration = registration;
        HostConnectionCode = registration.Code;
        ShowCodeCard  = true;
        HostStatus    = $"Ready — code: {registration.Code}";
        _shell.Status = $"Host registered. Share code: {registration.Code}";
        _ = Task.Run(() => PairWithViewerAsync(round, registration, host, port));
    }

    // Waits for a viewer, wraps the transport in a HostSession with the empty secret (D3: the router
    // pairing is the trust, as on direct LAN), and wires it through the same consent flow as the direct
    // path. Capture starts only after approval, because the capture loop is gated on IsApproved.
    private async Task PairWithViewerAsync(RelayRound round, IRelayHostRegistration registration, string host, int port)
    {
        RelayLink? link = null;
        try
        {
            link = await registration.WaitForViewerAsync(round.Cts.Token);
            var session = new HostSession(link.Transport, _ourHello, "");
            // D4: the pipeline (capture, encoder) is built by HostSession.Approve() only, never here.
            if (link.Transport is IVideoTrackTransport track)
                session.VideoPipelineFactory = () => _rawCapture is { } raw
                    ? new H264HostPipeline(track, raw, log: m => System.Diagnostics.Debug.WriteLine($"[Video] {m}"))
                    : null;
            round.Session = session;
            WireHostSession(session, () => _relayRound == round,
                viewerWasApproved => ContinueRelayAsync(round, host, port, viewerWasApproved));
            await link.EstablishAsync(round.Cts.Token);
        }
        catch (OperationCanceledException) when (round.Cts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (link != null) { try { await link.Signaling.DisposeAsync(); } catch { } }
            _ui.Post(async () =>
            {
                if (_relayRound != round || !IsHostRunning) return;
                if (link == null) { StopAfterFailedStart(ex); return; } // lost the router for good: not waiting any more
                _shell.Status = FriendlyError.Describe(ex);
                await ContinueRelayAsync(round, host, port, viewerWasApproved: false);
            });
        }
    }

    // After a session ends (or fails to establish): register again for a new code and keep waiting.
    private async Task ContinueRelayAsync(RelayRound round, string host, int port, bool viewerWasApproved)
    {
        if (_relayRound != round) return; // already moved on
        string waiting = viewerWasApproved
            ? "Viewer disconnected — waiting for next connection…"
            : "Waiting for next connection…";
        HostStatus    = waiting;
        _shell.Status = waiting;
        try { await BeginRelayRoundAsync(host, port); }
        catch (OperationCanceledException) { } // stopped, or replaced, while registering
        catch (Exception ex)
        {
            _shell.Status = FriendlyError.Describe(ex);
            IsHostRunning = false;
        }
    }

    private StreamingSettings AdaptedSettings()
    {
        var preset = StreamingSettings.FromPresetIndex(HostQualityIndex);
        return CurrentSession?.AdaptJpegSettings(preset) ?? preset;
    }

    private void SetupHostServices()
    {
        var settings = StreamingSettings.FromPresetIndex(HostQualityIndex);
        var capture  = _hostProvider.CreateCapture(settings.FullRefreshInterval, SelectedMonitorIndex);
        _rawCapture  = capture as IRawScreenCapture;
        _capture     = capture;
        // JPEG capture stays idle while the H.264 pipeline owns the capture.
        _captureLoop = new CaptureLoop(
            capture,
            () => AdaptedSettings(),
            () => CurrentSession is { IsApproved: true, VideoActive: false });
        // P7.1: the quality ladder can lower the JPEG rate and quality, and asks for a full frame after H.264 -> JPEG.
        _captureLoop.FollowSettingsInterval = true;
        _captureLoop.NeedsFullFrame = () => CurrentSession?.TakeFullFrameRequest() == true;
        _captureLoop.DeltaCapturedAsync = async (delta, full) =>
        {
            await CurrentSession!.SendFrameAsync(delta, full);

            if (_wsServer != null)
            {
                if (full) await _wsServer.BroadcastFrameAsync(delta.ImageData);
                else      await _wsServer.BroadcastDeltaAsync(delta);
            }
        };
        _captureLoop.CaptureError += _ => _shell.Status = "Screen capture error — the session may be unstable.";
        _input   = _hostProvider.CreateInput();

        var wsServer = new WebSocketHostServer(_webViewerPort);
        _wsServer = wsServer;
        // Posted, so a line can arrive after Stop; it must not overwrite why the host stopped.
        wsServer.Log += msg => _ui.Post(() => { if (_wsServer == wsServer) _shell.Status = msg; });
        wsServer.Start();
        WebViewerUrl  = $"http://localhost:{_webViewerPort}/";
        ShowWebViewer = true;
        IsHostRunning = true;

        _sessionStartTime      = DateTime.Now;
        _sessionRemoteEndpoint = "";
        SessionNotes           = "";
        TrayTooltip            = "Hosting — waiting for viewer";
    }

    // The listener completes only once a viewer connects, so the host is ready as soon as
    // it is bound. A port that can't be bound has already failed by the time it returns.
    private Task ListenWithoutWaitingForAViewer(int port)
    {
        var listening = StartHostListenerAsync(port);
        return listening.IsFaulted ? listening : Task.CompletedTask;
    }

    // A half-started host (port in use, say) is torn down rather than left looking ready.
    private void StopAfterFailedStart(Exception ex)
    {
        if (IsHostRunning) Stop();
        _shell.Status = FriendlyError.Describe(ex);
        Failed?.Invoke(FailureNotices.LooksLikeCapturePermission(ex) ? FailureNotices.ForCapture() : FailureNotices.ForConnection(ex));
    }

    /// <summary>A failure the person can act on, in plain words. The shell shows it in one dismissible panel.</summary>
    public event Action<FailureNotice>? Failed;

    private Task StartHostListenerAsync(int port)
    {
        // Listen/relisten mechanics and per-connection HostSession creation live in
        // HostListener (T9.3b); whether to relisten stays here (it depends on IsHostRunning).
        _hostListener = new HostListener(() => new TcpTransport(), _ourHello, port, () => HostTlsEnabled, _expectedSessionSecret);
        var listener = _hostListener;
        listener.SessionCreated += session => WireHostSession(session, () => _hostListener == listener, RelistenAsync);
        return listener.StartAsync();
    }

    // The direct path waits for the next viewer by listening again on the same port.
    private async Task RelistenAsync(bool viewerWasApproved)
    {
        if (_hostListener is not { IsRelistening: false } listener) return;
        string waiting = viewerWasApproved
            ? "Viewer disconnected — waiting for next connection…"
            : "Waiting for next connection…";
        HostStatus    = waiting;
        _shell.Status = waiting;
        try { await listener.RelistenAsync(); }
        catch (Exception ex)
        {
            _shell.Status = FriendlyError.Describe(ex);
            IsHostRunning = false;
        }
    }

    // Everything that happens once a HostSession exists, whatever transport carries it: status,
    // the consent modal, input, clipboard and chat. isCurrent says whether this session still
    // belongs to the running host (a late event after Stop or a restart must change nothing);
    // waitForNextViewer re-arms the host after the session ends while the host is still running.
    private void WireHostSession(HostSession session, Func<bool> isCurrent, Func<bool, Task> waitForNextViewer)
    {
        TimelinePersistence.AttachIfEnabled(_settings, session.Timeline);
        // P7.5: report-only. The event can fire on the capture thread, so it is marshalled like the other session events.
        session.AttachCapture(_capture);
        session.CaptureWithheldChanged += w => _ui.Post(() => { if (isCurrent()) IsCaptureWithheld = w; });
        session.Connected += () => _ui.Post(() =>
        {
            IsReconnecting = false;
            HostStatus    = "Viewer connecting — authenticating…";
            _shell.Status = "Authenticating viewer…";
        });
        // P7.2: the link dropped. Everything is already paused in the session; show it, and stop what depended on approval.
        session.LinkLost += () => _ui.Post(() =>
        {
            if (!isCurrent()) return;
            _sessionWatchdog?.Stop();
            Overlay.Reset();
            Ai.Reset();
            IsReconnecting = true;
            HostStatus    = "Reconnecting… sharing is paused";
            _shell.Status = "Reconnecting… sharing is paused";
            TrayTooltip   = "Hosting — reconnecting";
        });
        string? recoveryFailure = null;
        session.RecoveryFailed += message => recoveryFailure = message;
        // Relistening disposes this session, which raises Disconnected a second time while
        // the host is already waiting for the next viewer. Only the first one is handled.
        bool disconnectHandled = false;
        // Someone was actually watching: the host says so when they leave. A viewer that was
        // denied, or left before an answer, was never shown anything.
        bool viewerWasApproved = false;
        session.Disconnected += () => _ui.Post(async () =>
        {
            if (!isCurrent() || disconnectHandled) return;
            disconnectHandled = true;
            IsReconnecting = false;
            IsCaptureWithheld = false; // the session stopped watching the capture on disconnect
            _sessionWatchdog?.Stop();
            Overlay.Reset();
            Ai.Reset();
            HideViewingBadgeCallback?.Invoke();
            TrayTooltip = "Hosting — waiting for viewer";
            SaveSessionNotes();
            HostStatus    = recoveryFailure ?? "Client disconnected";
            _shell.Status = recoveryFailure ?? "Client disconnected";
            if (IsHostRunning) await waitForNextViewer(viewerWasApproved);
        });
        session.Error += ex => {
            // Only surface error if transport was actually connected — ignore EOF/reset on disconnect
            if (session.IsConnected)
                _ui.Post(() => _shell.Status = FriendlyError.Describe(ex));
        };
        // A handler bug, not a transport failure -- the connection survives, so this is
        // surfaced for diagnostics only and never touches Status/IsConnected.
        session.HandlerError += ex => System.Diagnostics.Debug.WriteLine($"[Host] handler error (session continues): {ex}");

        // Dispatch classification lives in HostSession (T9.2b); the handlers below only do
        // what still needs Dispatcher.UIThread or touches instance state HostSession doesn't
        // own (see HostSession's class comment, especially why the consent callback stays
        // here rather than being injected into HostSession).
        session.IncompatiblePeer += () => _ui.Post(() =>
        {
            HostStatus    = "Viewer is running an older, incompatible version — please update it";
            _shell.Status = "Incompatible viewer version";
        });
        session.BadHello += () => _ui.Post(() => { HostStatus = "Bad hello — disconnecting"; _shell.Status = "Bad hello"; });
        session.MalformedHello += () => _ui.Post(() => { HostStatus = "Malformed hello — disconnecting"; _shell.Status = "Malformed hello"; });
        session.HelloRejectedLocally += reasonText => _ui.Post(() =>
        {
            HostStatus    = $"Rejected viewer: {reasonText}";
            _shell.Status = "Rejected: " + reasonText;
        });
        session.BadHandshake += () => _ui.Post(() => { HostStatus = "Bad handshake — disconnecting"; _shell.Status = "Bad handshake"; });
        session.HandshakeTokenInvalid += () => _ui.Post(() => { HostStatus = "Rejected: invalid token"; _shell.Status = "Rejected: invalid session token"; });
        session.HandshakeVerified += () =>
        {
            _ = _ui.InvokeAsync(async () =>
            {
                // Listen for an AI request now so one that follows approval at once is not missed. The session
                // raises it only after approval; until the user allows it, nothing is requested or sent.
                if (isCurrent()) Ai.Attach(new HostSessionAiAdapter(session));
                bool allowed = await session.ResolveConsentAsync(ConsentCallback,
                    session.ReconnectedAfterLinkLoss
                        ? "incoming viewer\nYour helper reconnected after a network change"
                        : "incoming viewer");

                // The dialog can outlive this session. After Stop or a restart its answer
                // changes nothing; Stop has already reset the host.
                if (!isCurrent())
                {
                    session.Disconnect();
                    return;
                }

                if (!allowed)
                {
                    HostStatus    = "Connection denied";
                    _shell.Status = "Connection denied";
                    return;
                }

                // Allowed, but the viewer left while the dialog was open: Disconnected has
                // already run and the host is waiting for the next viewer.
                if (!session.IsApproved) return;

                viewerWasApproved = true;
                StartSessionWatchdog();
                HostStatus    = "Client connected — sharing screen";
                IsHostRunning = true;
                _shell.Status = "Client connected";
                TrayTooltip   = "Hosting — viewer connected";
                // After approval only (no overlay exists before it). Attach resets any earlier session's state.
                Overlay.Attach(new HostSessionOverlayAdapter(session));
                ShowViewingBadgeCallback?.Invoke();
            });
        };
        session.PostHandshakeMessageReceived += ResetSessionWatchdog;
        session.MouseMoveReceived       += mv => _ui.Post(() => _input?.MoveMouse(mv.X, mv.Y));
        session.MouseClickReceived      += cl => _ui.Post(() => _input?.Click(cl.X, cl.Y, cl.LeftButton));
        session.MouseButtonDownReceived += bd => _ui.Post(() => _input?.ButtonDown(bd.X, bd.Y, bd.LeftButton));
        session.MouseButtonUpReceived   += bu => _ui.Post(() => _input?.ButtonUp(bu.X, bu.Y, bu.LeftButton));
        session.MouseWheelReceived      += mw => _ui.Post(() => _input?.Scroll(mw.X, mw.Y, mw.DeltaX, mw.DeltaY));
        session.KeyPressReceived        += kp => _ui.Post(() => _input?.SendKey(kp.VirtualKey, true));
        session.KeyReleaseReceived      += kr => _ui.Post(() => _input?.SendKey(kr.VirtualKey, false));
        session.QualityChanged          += q  => _ui.Post(() => HostQualityIndex = q);
        session.ClipboardReceived       += text => _ui.Post(() => _shell.TryWriteClipboard(text));
        session.ChatReceived += text => _ui.Post(() => _chat.Receive(isFromHost: false, text));
    }

    public void Stop()
    {
        SaveSessionNotes();
        _announceCts?.Cancel();
        _announceCts = null;
        _sessionWatchdog?.Stop();
        _sessionWatchdog?.Dispose();
        _sessionWatchdog = null;
        _hostListener?.Stop();
        _relayRound?.Dispose();
        _relayRound    = null;
        _captureLoop?.Dispose();
        _wsServer?.Stop();
        _hostListener  = null;
        _captureLoop   = null;
        _capture       = null;
        IsCaptureWithheld = false;
        _input         = null;
        _wsServer      = null;
        IsHostRunning  = false;
        ShowCodeCard   = false;
        ShowWebViewer  = false;
        HostStatus     = "Stopped";
        _shell.Status  = "Host stopped";
        TrayTooltip    = "Idle";
        Overlay.Reset();
        Ai.Reset();
        HideViewingBadgeCallback?.Invoke();
        IsReconnecting = false;
        _chat.Reset();
        SessionNotesVisible = false;
    }

    private void CopyCode()
    {
        if (!string.IsNullOrEmpty(HostConnectionCode) && _shell.TryWriteClipboard(HostConnectionCode))
            _shell.Status = "Code copied to clipboard";
    }

    // ── Feature 6: Save session notes ─────────────────────────────────────────

    private void SaveSessionNotes()
    {
        string notes = SessionNotes?.Trim() ?? "";
        if (notes.Length == 0) return;

        try
        {
            string dir  = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "PixelWizardNotes");
            Directory.CreateDirectory(dir);

            string ts      = _sessionStartTime.ToString("yyyy-MM-dd_HH-mm-ss");
            string machine = Environment.MachineName;
            string file    = Path.Combine(dir, $"{ts}_{machine}.txt");

            var sb = new StringBuilder();
            sb.AppendLine($"Start time   : {_sessionStartTime:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"End time     : {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"Remote       : {(_sessionRemoteEndpoint.Length > 0 ? _sessionRemoteEndpoint : "(unknown)")}");
            sb.AppendLine();
            sb.AppendLine("─── Notes ───────────────────────────────────────");
            sb.AppendLine(notes);

            File.WriteAllText(file, sb.ToString(), Encoding.UTF8);
        }
        catch { /* best-effort */ }
    }

    // ── Session watchdog (host side) ──────────────────────────────────────────

    private void StartSessionWatchdog()
    {
        _sessionWatchdog?.Dispose();
        _sessionWatchdog = new System.Timers.Timer(30_000) { AutoReset = false };
        _sessionWatchdog.Elapsed += (_, _) => _ui.Post(() =>
        {
            HostStatus    = "Session timed out — viewer inactive";
            _shell.Status = "Session timed out";
            CurrentSession?.Disconnect();
        });
        _sessionWatchdog.Start();
    }

    private void ResetSessionWatchdog()
    {
        _sessionWatchdog?.Stop();
        _sessionWatchdog?.Start();
    }

    // ── Feature 1/4: Clipboard and chat go to the approved session only ───────

    public ChatLink? ActiveChatLink => CurrentSession is { IsApproved: true } s
        ? new ChatLink(IsHost: true, s.SendChatAsync, s.SendClipboardAsync)
        : null;

    // ── Helpers ───────────────────────────────────────────────────────────────

    // ── Dispose ───────────────────────────────────────────────────────────────

    public void Dispose()
    {
        Stop();
        _sessionWatchdog?.Dispose();
        _announceCts?.Cancel();
    }
}
