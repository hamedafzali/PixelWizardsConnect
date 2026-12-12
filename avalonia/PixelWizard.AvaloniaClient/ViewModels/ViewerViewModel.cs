using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Interfaces;
using PixelWizard.Core.Models;
using PixelWizard.Media.H264;
using PixelWizard.Protocol;
using PixelWizard.Session;
using PixelWizard.Signaling;
using PixelWizard.Transport.Tcp;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>What the viewer needs from the window: the shared status line, screen
/// switching and the system clipboard.</summary>
public interface IViewerShell
{
    string Status { set; }
    void ShowLiveScreen();
    /// <summary>Back to the connect screen; with <paramref name="onlyFromLive"/>, only if the live screen is showing.</summary>
    void ShowConnectScreen(bool onlyFromLive);
    void WriteClipboard(string text);
}

/// <summary>
/// Viewer role: connecting (direct or via router code), the ViewerSession wiring, the remote
/// canvas, zoom, metrics and ping, the no-frames banner, quality, recent and discovered
/// hosts, the certificate pin-mismatch offer, and input forwarding.
/// </summary>
public sealed class ViewerViewModel : ReactiveObject, IDisposable
{
    // Captured once; see HostViewModel._ui.
    private readonly Dispatcher _ui = Dispatcher.UIThread;

    private readonly IViewerShell   _shell;
    private readonly ChatViewModel  _chat;
    private readonly AppSettings    _settings;
    private readonly IRelayConnector _relay;
    private readonly HelloMessage   _ourHello;

    public ViewerViewModel(IViewerShell shell, ChatViewModel chat, AppSettings settings,
                           IRelayConnector relay, HelloMessage ourHello)
    {
        _shell    = shell;
        _chat     = chat;
        _settings = settings;
        _relay    = relay;
        _ourHello = ourHello;

        ConnectDirectCommand  = ReactiveCommand.CreateFromTask(ConnectDirect);
        ConnectViaCodeCommand = ReactiveCommand.CreateFromTask(ConnectViaCode);
        DisconnectCommand     = ReactiveCommand.Create(Disconnect);
        FitWindowCommand      = ReactiveCommand.Create(() => { ZoomPresetIndex = 0; });
        Zoom50Command         = ReactiveCommand.Create(() => { ZoomPresetIndex = 1; });
        Zoom75Command         = ReactiveCommand.Create(() => { ZoomPresetIndex = 2; });
        Zoom100Command        = ReactiveCommand.Create(() => { ZoomPresetIndex = 3; });
        ZoomInCommand         = ReactiveCommand.Create(() =>
        {
            int next = _zoomPresets.Length - 1;
            for (int i = 0; i < _zoomPresets.Length - 1; i++)
                if (_zoomPresets[i] <= _viewScale && _viewScale < _zoomPresets[i + 1]) { next = i + 1; break; }
            if (_viewScale <= 0) next = 3; // jump to 100% from Fit
            ZoomPresetIndex = Math.Min(next, _zoomPresets.Length - 1);
        });
        ZoomOutCommand        = ReactiveCommand.Create(() =>
        {
            if (_viewScale <= 0) return;
            int prev = 0; // Fit, when nothing is below the current scale
            for (int i = _zoomPresets.Length - 1; i > 0; i--)
                if (_zoomPresets[i] < _viewScale) { prev = i; break; }
            ZoomPresetIndex = prev;
        });
        ScanNetworkCommand    = ReactiveCommand.Create(ToggleScan);

        // Pro Workbench: only commands the session already has (freeze, shared marker). No remote actions are invented.
        // Both need the session approved and the host to have advertised the feature.
        ToggleFreezeCommand   = ReactiveCommand.CreateFromTask(ToggleFreeze, this.WhenAnyValue(x => x.CanFreeze));
        AddBookmarkCommand    = ReactiveCommand.CreateFromTask(AddBookmark, this.WhenAnyValue(x => x.CanBookmark));
        ToggleErrorsOnlyCommand   = ReactiveCommand.Create(Timeline.ToggleErrorsOnly);
        ToggleTimelineCommand     = ReactiveCommand.Create(Timeline.Toggle);
        ToggleShortcutSheetCommand = ReactiveCommand.Create(() => { ShortcutSheetOpen = !ShortcutSheetOpen; });
        Shortcuts = new ViewerShortcutRouter(
            () => { if (CanFreeze) ToggleFreezeCommand.Execute().Subscribe(_ => { }, _ => { }); },
            () => { if (CanBookmark) AddBookmarkCommand.Execute().Subscribe(_ => { }, _ => { }); },
            Timeline.ToggleErrorsOnly,
            () => ShortcutSheetOpen = !ShortcutSheetOpen,
            HandleDrawingShortcut);

        // Annotation toolbar: draws marks through the session's annotation calls; it has no path to remote input.
        Annotations = new AnnotationToolbarViewModel(new SessionAnnotationSink(() => _session), () => CurrentFrame);

        // The AI copilot panel. Its only door to this computer is the local clipboard write.
        Ai = new CopilotPanelViewModel(_settings, text => _shell.WriteClipboard(text));

        if (!string.IsNullOrWhiteSpace(_settings.LastRouterAddress))
            RouterAddress = _settings.LastRouterAddress;
        SyncRecentHosts();

        StartMetricsTimer();
    }

    /// <summary>The expert's AI copilot panel (off until enabled; never part of the host's UI).</summary>
    public CopilotPanelViewModel Ai { get; }

    // ── Pro Workbench: timeline, freeze, bookmark, shortcuts ──────────────────

    // Drawing shortcuts act on the toolbar only. They never reach the host: the router is off while keys are forwarded.
    private bool HandleDrawingShortcut(ViewerShortcut s)
    {
        var a = Annotations;
        switch (s)
        {
            case ViewerShortcut.ToolStroke: a.SetTool(AnnotationTool.Stroke); return true;
            case ViewerShortcut.ToolArrow: a.SetTool(AnnotationTool.Arrow); return true;
            case ViewerShortcut.ToolRectangle: a.SetTool(AnnotationTool.Rectangle); return true;
            case ViewerShortcut.ToolText: a.SetTool(AnnotationTool.Text); return true;
            case ViewerShortcut.ToolLaser: a.SetTool(AnnotationTool.Laser); return true;
            case ViewerShortcut.ToolPointer:
                // Only swallow Esc when it closes something of ours.
                if (a.Tool == AnnotationTool.Pointer && !a.ClearAllConfirmPending && !a.IsTextEntry) return false;
                a.Escape(); return true;
            case ViewerShortcut.Color1: case ViewerShortcut.Color2: case ViewerShortcut.Color3:
            case ViewerShortcut.Color4: case ViewerShortcut.Color5: case ViewerShortcut.Color6:
                a.SelectColor(s - ViewerShortcut.Color1); return true;
            case ViewerShortcut.WidthDown: a.StepWidth(-1); return true;
            case ViewerShortcut.WidthUp: a.StepWidth(+1); return true;
            case ViewerShortcut.Undo: _ = a.UndoAsync(); return true;
            case ViewerShortcut.ClearAll: a.RequestClearAll(); return true;
            default: return false;
        }
    }

    /// <summary>The annotation toolbar (tool, colour, width, undo, clear all) and the drawing gesture.</summary>
    public AnnotationToolbarViewModel Annotations { get; }

    /// <summary>
    /// Where a pointer event goes. Pointer tool: to the host as remote input. A drawing tool: drawn, never sent.
    /// The view asks this before it calls any SendMouse*.
    /// </summary>
    public PointerRoute PointerRoute => Annotations.Route;

    // The host sends nothing until it approves, so the first thing that arrives (a frame, chat, clipboard, a pong)
    // is how the viewer knows approval happened. Reset per session.
    private bool _approved;
    private PixelWizard.Protocol.HelloMessage? _hostHello;
    private uint _frameSeq;

    /// <summary>Raised on the UI thread when the shared annotation board changes, so the overlay repaints.</summary>
    public event Action? AnnotationsRedrawNeeded;

    /// <summary>The marks on the shared board right now (empty with no session). Display only.</summary>
    public System.Collections.Generic.IReadOnlyList<Annotation> BoardSnapshot =>
        _session?.Annotations.Snapshot() ?? Array.Empty<Annotation>();

    /// <summary>The viewer's own count of frames drawn this session, used to anchor marks and the freeze. Null before the first frame.</summary>
    public FrameRef? CurrentFrame => _frameSeq == 0 ? null : new FrameRef(0, FrameRefKind.SequenceNumber, _frameSeq);

    private bool HostSupports(PeerFeatures feature) => HelloMessage.BothSupport(_ourHello, _hostHello, feature);

    /// <summary>True once the host has approved this viewer (something has arrived from it after the handshake).</summary>
    public bool IsApproved => _approved;

    private void NoteHostTraffic()
    {
        if (_approved) return;
        _approved = true;
        this.RaisePropertyChanged(nameof(IsApproved));
        RefreshCollaborationAvailability();
    }

    internal void NoteFrameDrawn()
    {
        _frameSeq++;
        NoteHostTraffic();
    }

    /// <summary>Re-evaluates what drawing, freeze and bookmarks may do. Call after anything they depend on changes.</summary>
    public void RefreshCollaborationAvailability()
    {
        Annotations.SetAvailability(IsConnected, _approved, HostSupports(PeerFeatures.Annotations));
        bool freeze = IsConnected && _approved && HostSupports(PeerFeatures.FreezeFrame);
        bool bookmark = IsConnected && _approved && HostSupports(PeerFeatures.Bookmarks);
        if (freeze != _canFreeze) { _canFreeze = freeze; this.RaisePropertyChanged(nameof(CanFreeze)); }
        if (bookmark != _canBookmark) { _canBookmark = bookmark; this.RaisePropertyChanged(nameof(CanBookmark)); }
    }

    private bool _canFreeze, _canBookmark;
    /// <summary>Freeze needs a live, approved session and a host that advertised FreezeFrame.</summary>
    public bool CanFreeze => _canFreeze;
    /// <summary>Bookmarks need a live, approved session and a host that advertised Bookmarks.</summary>
    public bool CanBookmark => _canBookmark;

    /// <summary>The read-only timeline and bookmarks pane (this viewer's own timeline).</summary>
    public TimelinePaneViewModel Timeline { get; } = new();

    /// <summary>A failure the person can act on, in plain words. The shell shows it in one dismissible panel.</summary>
    public event Action<FailureNotice>? Failed;

    /// <summary>Transport, media path, RTT and health, shown in the toolbar while connected.</summary>
    public LinkQualityIndicatorViewModel Quality { get; } = new();

    public ReactiveCommand<Unit, Unit> ToggleFreezeCommand { get; }
    public ReactiveCommand<Unit, Unit> AddBookmarkCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleErrorsOnlyCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleTimelineCommand { get; }
    public ReactiveCommand<Unit, Unit> ToggleShortcutSheetCommand { get; }

    /// <summary>Single-key shortcuts. The view calls this; it never fires while a text box has focus or keys go to the host.</summary>
    public ViewerShortcutRouter Shortcuts { get; }

    private bool _isFrozen;
    public bool IsFrozen
    {
        get => _isFrozen;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isFrozen, value);
            this.RaisePropertyChanged(nameof(FreezeLabel));
            this.RaisePropertyChanged(nameof(FreezeAccessibleName));
        }
    }
    /// <summary>The freeze button's text: it names what pressing it does, for both sides.</summary>
    public string FreezeLabel => IsFrozen ? "Resume" : "Freeze for both";
    public string FreezeAccessibleName => IsFrozen ? "Resume, the shared frame is frozen for both" : "Freeze for both";

    private string _bookmarkLabel = "";
    /// <summary>Optional text for the next bookmark, at most 80 characters. Empty gives a time stamp.</summary>
    public string BookmarkLabel
    {
        get => _bookmarkLabel;
        set => this.RaiseAndSetIfChanged(ref _bookmarkLabel, LimitLabel(value));
    }

    private static string LimitLabel(string? text)
    {
        text ??= "";
        if (CollaborationLimits.CharCount(text) <= CollaborationLimits.MaxLabelChars) return text;
        var sb = new System.Text.StringBuilder();
        int n = 0;
        foreach (var r in text.EnumerateRunes()) { if (n++ >= CollaborationLimits.MaxLabelChars) break; sb.Append(r.ToString()); }
        return sb.ToString();
    }

    private bool _shortcutSheetOpen;
    public bool ShortcutSheetOpen { get => _shortcutSheetOpen; set => this.RaiseAndSetIfChanged(ref _shortcutSheetOpen, value); }

    private async Task ToggleFreeze()
    {
        if (_session is not { IsConnected: true } s) return;
        bool on = !s.Freeze.IsFrozen;
        var result = await s.SetFreezeAsync(on, on ? CurrentFrame : null);
        if (result != PixelWizard.Core.Collaboration.ApplyResult.Applied)
            _ui.Post(() => _shell.Status = "Freeze isn't available with this host");
    }

    private async Task AddBookmark()
    {
        if (_session is not { IsConnected: true } s) return;
        var typed = BookmarkLabel.Trim();
        var result = await s.AddTimelineMarkerAsync(typed.Length > 0 ? typed : "Bookmark " + DateTime.Now.ToString("HH:mm:ss"));
        if (result == PixelWizard.Core.Collaboration.ApplyResult.Applied) _ui.Post(() => BookmarkLabel = "");
        if (result != PixelWizard.Core.Collaboration.ApplyResult.Applied)
            _ui.Post(() => _shell.Status = "Bookmarks aren't available with this host");
    }

    // ── Connect form ──────────────────────────────────────────────────────────

    private string _hostAddress = "127.0.0.1";
    public string HostAddress { get => _hostAddress; set => this.RaiseAndSetIfChanged(ref _hostAddress, value); }

    // Where the current session goes: the typed address, or the endpoint the router gave
    // for a code. The direct-IP box keeps whatever was last typed in it either way.
    private string _connectedAddress = "";
    public string ConnectedAddress { get => _connectedAddress; private set => this.RaiseAndSetIfChanged(ref _connectedAddress, value); }
    private bool _connectedViaRouter;

    private string _connectionCode = "";
    public string ConnectionCode { get => _connectionCode; set => this.RaiseAndSetIfChanged(ref _connectionCode, value); }

    private string _routerAddress = "localhost:9000";
    public string RouterAddress { get => _routerAddress; set => this.RaiseAndSetIfChanged(ref _routerAddress, value); }

    private bool _useTls = true;
    public bool UseTls { get => _useTls; set => this.RaiseAndSetIfChanged(ref _useTls, value); }

    private bool _isConnecting;
    public bool IsConnecting
    {
        get => _isConnecting;
        set
        {
            this.RaiseAndSetIfChanged(ref _isConnecting, value);
            this.RaisePropertyChanged(nameof(InputEnabled));
        }
    }

    private bool _isConnected;
    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            this.RaiseAndSetIfChanged(ref _isConnected, value);
            this.RaisePropertyChanged(nameof(ShowConnectPanel));
            RefreshCollaborationAvailability();
        }
    }

    public bool ShowConnectPanel => !_isConnected;
    public bool InputEnabled     => !_isConnecting;

    // ── Remote screen ─────────────────────────────────────────────────────────

    // Raised on the UI thread after each frame is drawn into the canvas. Deltas draw into the
    // same bitmap instance, so RemoteScreen does not change and the Image would not repaint;
    // the view invalidates it on this event.
    public event Action? FrameRendered;

    private Bitmap? _remoteScreen;
    public Bitmap? RemoteScreen
    {
        get => _remoteScreen;
        set
        {
            this.RaiseAndSetIfChanged(ref _remoteScreen, value);
            this.RaisePropertyChanged(nameof(ScaledImageWidth));
            this.RaisePropertyChanged(nameof(ScaledImageHeight));
        }
    }

    private bool _keyboardActive;
    public bool KeyboardActive { get => _keyboardActive; set => this.RaiseAndSetIfChanged(ref _keyboardActive, value); }

    // ── Zoom ──────────────────────────────────────────────────────────────────

    private static readonly double[] _zoomPresets = { 0, 0.5, 0.75, 1.0, 1.5, 2.0 };

    private double _viewScale = 0;
    public double ViewScale
    {
        get => _viewScale;
        set
        {
            this.RaiseAndSetIfChanged(ref _viewScale, value);
            this.RaisePropertyChanged(nameof(IsFitMode));
            this.RaisePropertyChanged(nameof(ZoomLabel));
            this.RaisePropertyChanged(nameof(ScaledImageWidth));
            this.RaisePropertyChanged(nameof(ScaledImageHeight));
        }
    }
    public bool   IsFitMode       => _viewScale <= 0;
    public string ZoomLabel       => _viewScale <= 0 ? "Fit" : $"{(int)(_viewScale * 100)}%";
    public double ScaledImageWidth  => _remoteScreen != null && _viewScale > 0 ? _remoteScreen.Size.Width  * _viewScale : 0;
    public double ScaledImageHeight => _remoteScreen != null && _viewScale > 0 ? _remoteScreen.Size.Height * _viewScale : 0;

    private int _zoomPresetIndex = 0;
    public int ZoomPresetIndex
    {
        get => _zoomPresetIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _zoomPresetIndex, value);
            if (value >= 0 && value < _zoomPresets.Length)
                ViewScale = _zoomPresets[value];
        }
    }

    // ── Metrics ───────────────────────────────────────────────────────────────

    private string _fpsText = "FPS: —";
    public string FpsText { get => _fpsText; set => this.RaiseAndSetIfChanged(ref _fpsText, value); }

    private string _latencyText = "Latency: —";
    public string LatencyText { get => _latencyText; set => this.RaiseAndSetIfChanged(ref _latencyText, value); }

    private string _bandwidthText = "↓ —";
    public string BandwidthText { get => _bandwidthText; set => this.RaiseAndSetIfChanged(ref _bandwidthText, value); }

    // ── Feature 3: Frame timeout banner ───────────────────────────────────────

    private bool _showNoFramesBanner;
    public bool ShowNoFramesBanner
    {
        get => _showNoFramesBanner;
        set => this.RaiseAndSetIfChanged(ref _showNoFramesBanner, value);
    }

    // ── Feature 9: Viewer-side quality ────────────────────────────────────────

    private int _viewerQualityIndex = 1;
    public int ViewerQualityIndex
    {
        get => _viewerQualityIndex;
        set
        {
            this.RaiseAndSetIfChanged(ref _viewerQualityIndex, value);
            if (_session?.IsConnected == true) _ = _session.SendQualityPresetAsync(value);
        }
    }

    // ── Connection history ────────────────────────────────────────────────────

    public ObservableCollection<string> RecentHosts { get; } = new();

    private string? _selectedRecentHost;
    public string? SelectedRecentHost
    {
        get => _selectedRecentHost;
        set { this.RaiseAndSetIfChanged(ref _selectedRecentHost, value); if (!string.IsNullOrEmpty(value)) HostAddress = value!; }
    }

    public bool HasRecentHosts => RecentHosts.Count > 0;

    private void SyncRecentHosts()
    {
        RecentHosts.Clear();
        foreach (var h in _settings.RecentHosts) RecentHosts.Add(h);
        this.RaisePropertyChanged(nameof(HasRecentHosts));
    }

    private void RememberHost(string host)
    {
        AppSettings.PushRecent(_settings.RecentHosts, host);
        SyncRecentHosts();
        _settings.Save();
    }

    // ── Network discovery ─────────────────────────────────────────────────────

    public ObservableCollection<string> DiscoveredHosts { get; } = new();

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; set => this.RaiseAndSetIfChanged(ref _isScanning, value); }

    private string? _selectedDiscoveredHost;
    public string? SelectedDiscoveredHost
    {
        get => _selectedDiscoveredHost;
        set
        {
            this.RaiseAndSetIfChanged(ref _selectedDiscoveredHost, value);
            if (value != null) HostAddress = value; // "ip:port" -- keeps a non-default port
        }
    }

    // ── Commands and callbacks ────────────────────────────────────────────────

    public ReactiveCommand<Unit, Unit> ConnectDirectCommand  { get; }
    public ReactiveCommand<Unit, Unit> ConnectViaCodeCommand { get; }
    public ReactiveCommand<Unit, Unit> DisconnectCommand     { get; }
    public ReactiveCommand<Unit, Unit> FitWindowCommand      { get; }
    public ReactiveCommand<Unit, Unit> Zoom50Command         { get; }
    public ReactiveCommand<Unit, Unit> Zoom75Command         { get; }
    public ReactiveCommand<Unit, Unit> Zoom100Command        { get; }
    public ReactiveCommand<Unit, Unit> ZoomInCommand         { get; }
    public ReactiveCommand<Unit, Unit> ZoomOutCommand        { get; }
    public ReactiveCommand<Unit, Unit> ScanNetworkCommand    { get; }

    // (pin key "host:port", recorded fingerprint, presented fingerprint) -> trust the new one?
    public Func<string, string, string, Task<bool>>? PinMismatchCallback { get; set; }

    // ── Internal state ────────────────────────────────────────────────────────

    private ViewerSession? _session;
    private CancellationTokenSource? _discoveryCts;

    private RenderTargetBitmap? _canvas;
    private int _canvasWidth, _canvasHeight;
    private int _renderedFrames, _receivedBytes, _lastLatencyMs = -1;
    private (int x, int y) _lastMousePos;

    private System.Timers.Timer? _metricsTimer;
    private System.Timers.Timer? _pingTimer;
    private System.Timers.Timer? _frameTimeoutTimer;

    private string _sessionSecret = "";

    // Advertised by whichever host this instance is viewing, learned from HelloAck. Desktop
    // hosts always advertise Full (IInputInjector is always present here); ShareOnly is for a
    // future share-only peer (e.g. a phone with no mouse/keyboard) that nothing in this
    // codebase produces yet -- see PixelWizard.Protocol.PeerRole.
    private PeerRole _hostPeerRole = PeerRole.Full;

    /// <summary>Chat and clipboard target while connected to a host.</summary>
    public ChatLink? ActiveChatLink =>
        _session is { IsConnected: true } s ? new ChatLink(IsHost: false, s.SendChatAsync, s.SendClipboardAsync) : null;

    // ── Connect ───────────────────────────────────────────────────────────────

    private async Task ConnectDirect()
    {
        if (!DirectAddress.TryParse(HostAddress, out string host, out int port))
        {
            _shell.Status = "Enter the host's address, e.g. 192.168.1.10 or 192.168.1.10:8888";
            return;
        }
        _sessionSecret = "";
        ConnectedAddress = HostAddress.Trim();
        _connectedViaRouter = false;
        IsConnecting = true;
        _shell.Status = $"Connecting to {host}:{port}…";
        try
        {
            _session = BuildSession(() => new TcpTransport(), _sessionSecret);
            await _session.ConnectAsync(host, port, UseTls);
        }
        catch (Exception ex) { _shell.Status = FriendlyError.Describe(ex); IsConnecting = false; Failed?.Invoke(FailureNotices.ForConnection(ex)); }
    }

    // Router mode: join the room for the code through the router's /signal, then run the session over
    // WebRTC with the empty secret (D3). The Hello/Handshake and the host's approval then run exactly as
    // on the direct path; until the host approves, nothing is shown.
    private async Task ConnectViaCode()
    {
        string code = ConnectionCode.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(code)) { _shell.Status = "Enter a connection code"; return; }
        var (host, port) = RouterEndpoint.Parse(RouterAddress);
        IsConnecting = true;
        _shell.Status = "Joining via router…";
        var cts = new CancellationTokenSource();
        _relayCts?.Cancel();
        _relayCts = cts;
        RelayLink? link = null;
        ViewerSession? session = null;
        try
        {
            link = await _relay.JoinAsync(host, port, code, cts.Token);
            _settings.LastRouterAddress = RouterAddress;
            _settings.Save();
            _sessionSecret = "";
            ConnectedAddress = code;
            _connectedViaRouter = true;
            _shell.Status = "Connecting to the host…";
            var transport = link.Transport;
            session = _session = BuildSession(() => transport, "");
            await link.EstablishAsync(cts.Token);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { /* the user left */ }
        catch (Exception ex)
        {
            if (link != null) { try { await link.Signaling.DisposeAsync(); } catch { } }
            // Not this session's Disconnected to report: say why, once.
            if (session != null && _session == session) { _session = null; session.Dispose(); }
            _shell.Status = FriendlyError.Describe(ex);
            IsConnecting = false;
            Failed?.Invoke(FailureNotices.ForConnection(ex));
        }
    }

    private CancellationTokenSource? _relayCts;

    // Refusing is the default: nothing changes unless the user explicitly trusts. Trusting
    // replaces the old pin with exactly the fingerprint the dialog displayed (and only if the
    // stored pin is still the one shown). Merely forgetting the pin would make the next connect
    // trust whatever certificate arrives then, so a MITM swapping certificates between the
    // dialog and the reconnect would win.
    private async Task OfferPinResetAsync(CertificatePinMismatchException mismatch)
    {
        if (PinMismatchCallback == null ||
            !await PinMismatchCallback(mismatch.Key, mismatch.ExpectedFingerprint, mismatch.ActualFingerprint))
            return;

        int sep = mismatch.Key.LastIndexOf(':');
        if (sep > 0 && int.TryParse(mismatch.Key[(sep + 1)..], out int port)
            && TcpTransport.ReplacePin(mismatch.Key[..sep], port,
                mismatch.ExpectedFingerprint, mismatch.ActualFingerprint))
            _shell.Status = "New certificate trusted. Connect again to continue.";
    }

    private ViewerSession BuildSession(Func<ISessionTransport> transportFactory, string sessionSecret)
    {
        // Hello-on-connect and awaiting-Hello tracking live in ViewerSession (T9.3a);
        // dispatch classification too (T9.2a). The handlers below only do what still needs
        // Dispatcher.UIThread or touches state ViewerSession doesn't own (see ViewerSession's
        // class comment).
        var session = new ViewerSession(transportFactory, _ourHello, sessionSecret);
        _keysDown.Clear();
        _approved = false; _hostHello = null; _frameSeq = 0;
        Annotations.Reconcile(Array.Empty<Guid>());
        Ai.Attach(new ViewerSessionAiAdapter(session));
        Timeline.Attach(session.Timeline);
        TimelinePersistence.AttachIfEnabled(_settings, session.Timeline);
        IsFrozen = false;
        session.AnnotationsChanged += () => _ui.Post(() =>
        {
            if (_session == session) Annotations.Reconcile(session.Annotations.Snapshot().Select(a => a.Id));
            AnnotationsRedrawNeeded?.Invoke();
        });
        session.FreezeChanged += f => _ui.Post(() => { if (_session == session) IsFrozen = f.IsFrozen; });
        // Display-only link quality from the session (P7.1); never used for a safety decision.
        Quality.Apply(session.LinkQuality);
        session.LinkQualityChanged += q => _ui.Post(() => { if (_session == session) Quality.Apply(q); });
        // A failure to connect (refused, unreachable, TLS handshake timeout, certificate) is
        // raised on Error just before the transport disconnects, while the session is not yet
        // connected -- so the Error handler below would drop it and the user would only see
        // "Disconnected". Keep it for the Disconnected handler. Only before the transport ever
        // connected: a read error after a drop must not replace the plain "Disconnected".
        Exception? connectFailure = null;
        bool everConnected = false;
        session.Connected += () => everConnected = true;
        // P7.2: a network change. Pause the viewer's timers and say so; the rebuilt link needs the host's approval again.
        string? recoveryFailure = null;
        session.LinkLost += () => _ui.Post(() =>
        {
            if (_session != session) return;
            StopFrameTimeoutTimer();
            _pingTimer?.Stop();
            _shell.Status = "Reconnecting… the host will need to approve again";
        });
        session.RecoveryFailed += message => recoveryFailure = message;
        session.Disconnected += () =>
        {
            var recoveryMessage = recoveryFailure;
            recoveryFailure = null;
            // Read synchronously: it's a per-report snapshot (see ViewerSession).
            bool helloUnanswered = session.HelloUnansweredAtDisconnect;
            bool approvalPending = session.ApprovalPendingAtDisconnect;
            var failure = connectFailure;
            connectFailure = null;
            _ui.Post(() =>
            {
                // The user left this session (Back, Disconnect) or started another one;
                // Disconnect() has already reset the view, and the screen is theirs to pick.
                if (_session != session) return;
                StopFrameTimeoutTimer();
                IsConnected  = false;
                IsConnecting = false;
                _shell.ShowConnectScreen(onlyFromLive: false);
                // Deliberately hedged: see ViewerSession.HelloUnansweredAtDisconnect.
                _shell.Status = recoveryMessage != null ? recoveryMessage
                    : failure != null ? FriendlyError.Describe(failure)
                    : helloUnanswered
                    ? "Disconnected — the host may be running an older, incompatible version"
                    : approvalPending
                    ? "The host didn't allow the connection"
                    : "Disconnected";
                _pingTimer?.Stop();
                KeyboardActive = false;
                if (failure is CertificatePinMismatchException mismatch)
                    _ = OfferPinResetAsync(mismatch);
                else if (failure != null)
                    Failed?.Invoke(FailureNotices.ForConnection(failure));
            });
        };
        session.BytesReceived   += b => _receivedBytes += b;
        session.Error += ex => {
            if (session.IsConnected)
                _ui.Post(() => _shell.Status = FriendlyError.Describe(ex));
            else if (!everConnected)
                connectFailure = ex;
        };
        // A handler bug, not a transport failure -- the connection survives, so this is
        // surfaced for diagnostics only and never touches Status/IsConnected.
        session.HandlerError += ex => System.Diagnostics.Debug.WriteLine($"[Viewer] handler error (session continues): {ex}");
        session.FullScreenReceived += data =>
        {
            ApplyFullScreen(data);
            ResetFrameTimeoutTimer();
        };
        session.ScreenDeltaReceived += delta =>
        {
            ApplyDelta(delta);
            ResetFrameTimeoutTimer();
        };
        AttachVideo(session);
        session.HostHelloAcknowledged += hostHello =>
        {
            _hostPeerRole = hostHello.Role;
            _ui.Post(() =>
            {
                if (_session == session) _hostHello = hostHello;
                IsConnected  = true;
                RefreshCollaborationAvailability();
                IsConnecting = false;
                _shell.ShowLiveScreen();
                _shell.Status = "Connected";
                Ai.Refresh();
                // Recent hosts fill the direct-IP box; a code's host is reached through the router.
                if (!_connectedViaRouter) RememberHost(ConnectedAddress);
                _pingTimer?.Start();
                StartFrameTimeoutTimer();
            });
        };
        session.HostHelloRejected += rejected => _ui.Post(() =>
        {
            _shell.Status = $"Host rejected connection: {rejected.Message}";
            Disconnect();
        });
        session.HandshakeRejected += () => _ui.Post(() =>
        {
            _shell.Status = "Host rejected: invalid session token";
            Disconnect();
        });
        session.LatencyMeasured += ms => { _lastLatencyMs = ms; _ui.Post(() => { if (_session == session) NoteHostTraffic(); }); };
        session.ClipboardReceived += text => _ui.Post(() => { if (_session == session) NoteHostTraffic(); _shell.WriteClipboard(text); });
        session.ChatReceived += text => _ui.Post(() => { if (_session == session) NoteHostTraffic(); _chat.Receive(isFromHost: true, text); });
        return session;
    }

    // ── H.264 video (WebRTC sessions where both peers advertised it) ──────────

    private H264ViewerReceiver? _receiver;
    private DecodedFrame? _pendingVideoFrame;
    private WriteableBitmap? _videoBitmap;

    private void AttachVideo(ViewerSession session)
    {
        DisposeReceiver();
        if (session.VideoTrack == null || !FfmpegBootstrap.CanDecode) return;
        // Decoding runs on the receiver's own thread; the frame is handed to the UI thread, the only
        // place the canvas is drawn. Only the newest undrawn frame is kept, so a slow UI drops frames.
        if (H264ViewerReceiver.TryCreate(session.VideoTrack, OnVideoFrame, out var receiver, out var why,
                m => System.Diagnostics.Debug.WriteLine($"[Video] {m}")))
            _receiver = receiver;
        else
            System.Diagnostics.Debug.WriteLine($"[Video] viewer decoder unavailable: {why}");
    }

    private void DisposeReceiver()
    {
        var r = _receiver; _receiver = null;
        r?.Dispose();
        Interlocked.Exchange(ref _pendingVideoFrame, null);
    }

    private void OnVideoFrame(DecodedFrame frame)
    {
        if (Interlocked.Exchange(ref _pendingVideoFrame, frame) != null) return; // a draw is already queued; it will take the newest
        _receivedBytes += frame.Bgra.Length / 20; // rough on-wire share; the status line only needs a trend
        _ui.Post(() =>
        {
            var f = Interlocked.Exchange(ref _pendingVideoFrame, null);
            if (f == null || _session?.VideoTrack == null) return;
            DrawVideoFrame(f);
            ResetFrameTimeoutTimer();
        });
    }

    private void DrawVideoFrame(DecodedFrame f)
    {
        if (_videoBitmap == null || _videoBitmap.PixelSize.Width != f.Width || _videoBitmap.PixelSize.Height != f.Height)
        {
            _videoBitmap?.Dispose();
            _videoBitmap = new WriteableBitmap(new PixelSize(f.Width, f.Height), new Vector(96, 96),
                Avalonia.Platform.PixelFormats.Bgra8888, Avalonia.Platform.AlphaFormat.Opaque);
        }
        using (var fb = _videoBitmap.Lock())
        {
            for (int y = 0; y < f.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(f.Bgra, y * f.Stride, fb.Address + y * fb.RowBytes, f.Width * 4);
        }
        // Same canvas path as JPEG frames; a size change rebuilds the canvas.
        if (_canvas == null || _canvasWidth != f.Width || _canvasHeight != f.Height)
        {
            var old = _canvas;
            _canvas = null; _canvasWidth = 0; _canvasHeight = 0;
            EnsureCanvas(f.Width, f.Height);
            old?.Dispose();
        }
        using (var dc = _canvas!.CreateDrawingContext(false))
            dc.DrawImage(_videoBitmap, new Rect(0, 0, f.Width, f.Height));
        RemoteScreen = _canvas;
        _renderedFrames++;
        NoteFrameDrawn();
        FrameRendered?.Invoke();
    }

    public void Disconnect()
    {
        DisposeReceiver();
        _relayCts?.Cancel();
        StopFrameTimeoutTimer();
        _session?.Disconnect();
        _session = null;
        IsConnected  = false;
        IsConnecting = false;
        RemoteScreen = null;
        ViewScale    = 0;
        var toDispose = _canvas;
        _canvas       = null;
        _canvasWidth  = 0;
        _canvasHeight = 0;
        toDispose?.Dispose();
        KeyboardActive = false;
        IsFrozen = false;
        _approved = false; _hostHello = null; _frameSeq = 0;
        RefreshCollaborationAvailability();
        _chat.Reset();
        _shell.ShowConnectScreen(onlyFromLive: true);
    }

    // ── Feature 3: Frame timeout timer ────────────────────────────────────────

    private void StartFrameTimeoutTimer()
    {
        _frameTimeoutTimer?.Dispose();
        _frameTimeoutTimer = new System.Timers.Timer(30_000) { AutoReset = false };
        _frameTimeoutTimer.Elapsed += (_, _) =>
            _ui.Post(() => ShowNoFramesBanner = true);
        _frameTimeoutTimer.Start();
    }

    private void ResetFrameTimeoutTimer()
    {
        if (_frameTimeoutTimer == null) return;
        _frameTimeoutTimer.Stop();
        ShowNoFramesBanner = false;
        _frameTimeoutTimer.Start();
    }

    private void StopFrameTimeoutTimer()
    {
        _frameTimeoutTimer?.Stop();
        _frameTimeoutTimer?.Dispose();
        _frameTimeoutTimer  = null;
        ShowNoFramesBanner  = false;
    }

    // ── Screen rendering ──────────────────────────────────────────────────────

    private void ApplyFullScreen(byte[] data)
    {
        _ui.Post(() =>
        {
            var toDispose = _canvas;
            _canvas       = null;
            _canvasWidth  = 0;
            _canvasHeight = 0;

            using var ms      = new MemoryStream(data);
            using var decoded = new Bitmap(ms);
            int w = (int)decoded.Size.Width, h = (int)decoded.Size.Height;
            EnsureCanvas(w, h);
            using var dc = _canvas!.CreateDrawingContext();
            dc.DrawImage(decoded, new Rect(0, 0, w, h));

            RemoteScreen = _canvas;
            _renderedFrames++;
            NoteFrameDrawn();
            FrameRendered?.Invoke();
            toDispose?.Dispose();
        });
    }

    private void ApplyDelta(ScreenDelta delta)
    {
        // Decode JPEG on background thread (safe — no shared state)
        byte[] imageData = delta.ImageData;
        int dx = delta.X, dy = delta.Y, dw = delta.Width, dh = delta.Height;

        _ui.Post(() =>
        {
            EnsureCanvas(Math.Max(_canvasWidth, dx + dw), Math.Max(_canvasHeight, dy + dh));
            using var ms    = new MemoryStream(imageData);
            using var patch = new Bitmap(ms);
            // clear: false -- the parameterless overload wipes the canvas to transparent, so
            // every delta blanked the screen except its own patch until the next full frame.
            using var dc    = _canvas!.CreateDrawingContext(false);
            dc.DrawImage(patch, new Rect(dx, dy, dw, dh));
            RemoteScreen = _canvas;
            _renderedFrames++;
            NoteFrameDrawn();
            FrameRendered?.Invoke();
        });
    }

    private void EnsureCanvas(int w, int h)
    {
        if (_canvas != null && _canvasWidth >= w && _canvasHeight >= h) return;
        var old  = _canvas;
        _canvas  = new RenderTargetBitmap(new PixelSize(w, h), new Vector(96, 96));
        _canvasWidth = w; _canvasHeight = h;
        if (old != null)
        {
            using var dc = _canvas.CreateDrawingContext();
            dc.DrawImage(old, new Rect(0, 0, old.Size.Width, old.Size.Height));
        }
    }

    // ── Input forwarding ─────────────────────────────────────────────────────

    public async void SendMouseMove(int rx, int ry)
    {
        if (Annotations.Route != PointerRoute.Remote) return; // drawing never produces remote input
        if (_session?.IsConnected != true || !_hostPeerRole.AcceptsInput()) return;
        if (Math.Abs(rx - _lastMousePos.x) < 1 && Math.Abs(ry - _lastMousePos.y) < 1) return;
        _lastMousePos = (rx, ry);
        await _session.SendMouseMoveAsync(rx, ry);
    }

    public async void SendMouseClick(int rx, int ry, bool leftButton)
    {
        if (Annotations.Route != PointerRoute.Remote) return; // drawing never produces remote input
        if (_session?.IsConnected != true || !_hostPeerRole.AcceptsInput()) return;
        await _session.SendMouseClickAsync(rx, ry, leftButton);
    }

    public async void SendMouseDown(int rx, int ry, bool leftButton)
    {
        if (Annotations.Route != PointerRoute.Remote) return; // drawing never produces remote input
        if (_session?.IsConnected != true || !_hostPeerRole.AcceptsInput()) return;
        await _session.SendMouseDownAsync(rx, ry, leftButton);
    }

    public async void SendMouseUp(int rx, int ry, bool leftButton)
    {
        if (Annotations.Route != PointerRoute.Remote) return; // drawing never produces remote input
        if (_session?.IsConnected != true || !_hostPeerRole.AcceptsInput()) return;
        await _session.SendMouseUpAsync(rx, ry, leftButton);
    }

    public async void SendMouseWheel(int rx, int ry, int deltaX, int deltaY)
    {
        if (Annotations.Route != PointerRoute.Remote) return; // drawing never produces remote input
        if (_session?.IsConnected != true || !_hostPeerRole.AcceptsInput()) return;
        if (deltaX == 0 && deltaY == 0) return;
        await _session.SendMouseWheelAsync(rx, ry, deltaX, deltaY);
    }

    // Keys whose key-down reached this session's host. Only their key-ups are sent, so the
    // release of a key pressed before going live (the Return that connected) never reaches
    // the host, while a key held as the pointer leaves the screen is still released there.
    private readonly HashSet<int> _keysDown = new();

    public async void SendKey(int vk, bool isDown)
    {
        // Keys used by the drawing tools are never forwarded. A release is still sent for a key that was held down.
        if (isDown && Annotations.Route != PointerRoute.Remote) return;
        if (_session?.IsConnected != true || vk == 0 || !_hostPeerRole.AcceptsInput()) return;
        if (isDown) _keysDown.Add(vk);
        else if (!_keysDown.Remove(vk)) return;
        await _session.SendKeyAsync(vk, isDown);
    }

    // ── Metrics ───────────────────────────────────────────────────────────────

    private void StartMetricsTimer()
    {
        _metricsTimer = new System.Timers.Timer(1000);
        _metricsTimer.Elapsed += (_, _) =>
        {
            int fps = _renderedFrames, bytes = _receivedBytes;
            _renderedFrames = 0; _receivedBytes = 0;
            int lat = _lastLatencyMs;
            string latText = lat >= 0 ? $"{lat} ms" : "—";
            _ui.Post(() =>
            {
                FpsText       = $"FPS: {fps}";
                LatencyText   = $"Latency: {latText}";
                BandwidthText = $"↓ {bytes / 1024.0:0} KB/s";
            });
        };
        _metricsTimer.Start();

        _pingTimer = new System.Timers.Timer(2000) { AutoReset = true };
        _pingTimer.Elapsed += async (_, _) =>
        {
            if (_session?.IsConnected == true)
                await _session.SendPingAsync();
        };
    }

    // ── Network discovery ─────────────────────────────────────────────────────

    private void ToggleScan()
    {
        if (_isScanning)
        {
            StopScan();
        }
        else
        {
            DiscoveredHosts.Clear();
            _discoveryCts = new CancellationTokenSource();
            IsScanning = true;
            _ = Task.Run(async () =>
            {
                await NetworkDiscovery.ListenAsync(host =>
                    _ui.Post(() => DiscoveredHosts.Add(host)),
                    _discoveryCts.Token);
                _ui.Post(() => IsScanning = false);
            });
            // Auto-stop after 10 s
            _ = Task.Delay(10_000).ContinueWith(_ => _ui.Post(StopScan));
        }
    }

    private void StopScan()
    {
        _discoveryCts?.Cancel();
        _discoveryCts = null;
        IsScanning = false;
    }

    // ── Dispose ───────────────────────────────────────────────────────────────

    public void Dispose()
    {
        Disconnect();
        Ai.Dispose();
        _metricsTimer?.Dispose();
        _pingTimer?.Dispose();
        _frameTimeoutTimer?.Dispose();
        _discoveryCts?.Cancel();
        _canvas?.Dispose();
    }
}
