using System;
using System.Collections.ObjectModel;
using System.Reactive;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ReactiveUI;
using PixelWizard.AI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Session;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>What the copilot panel needs from the viewer session. <see cref="ViewerSession"/> is adapted to this so the panel is testable without a transport.</summary>
public interface IViewerAiSession : IAiContextSource
{
    ISessionTimeline Timeline { get; }
    bool IsConnected { get; }
    event Action Connected;
    event Action Disconnected;
    Task<bool> RequestAiConsentAsync(AiConsentRequest request);
    Task RevokeAiAsync();
    Task<bool> ShareAiSummaryAsync(AiSummary summary);
}

public sealed class ViewerSessionAiAdapter : IViewerAiSession
{
    private readonly ViewerSession _s;
    public ViewerSessionAiAdapter(ViewerSession session) => _s = session;

    public AiConsent Consent => _s.Consent;
    public ISessionTimeline Timeline => _s.Timeline;
    public bool IsConnected => _s.IsConnected;
    public event Action<AiContextItem>? ContextReceived { add => _s.ContextReceived += value; remove => _s.ContextReceived -= value; }
    public event Action Connected { add => _s.Connected += value; remove => _s.Connected -= value; }
    public event Action Disconnected { add => _s.Disconnected += value; remove => _s.Disconnected -= value; }
    public Task<bool> RequestAiConsentAsync(AiConsentRequest request) => _s.RequestAiConsentAsync(request);
    public Task RevokeAiAsync() => _s.RevokeAiAsync();
    public Task<bool> ShareAiSummaryAsync(AiSummary summary) => _s.ShareAiSummaryAsync(summary);
}

/// <summary>
/// The expert's AI copilot panel (DESIGN-SYSTEM 6b.6). Off until the expert enables it, and "Enable" only ever asks
/// the other person: the one thing it sends is the consent request. Nothing is sent to a model until the other
/// person allows it. The panel shows who is asked, what is allowed, who stopped it, and every answer as labelled
/// AI-generated text with one action: copy it to this computer's own clipboard. It holds no input or clipboard-sync
/// types and has no way to act on the other computer. One <see cref="CopilotService"/> per session, disposed with it.
/// </summary>
public sealed class CopilotPanelViewModel : ReactiveObject, IDisposable
{
    public const string DefaultEndpoint = "http://127.0.0.1:11434";

    private readonly Dispatcher _ui = Dispatcher.UIThread;
    private readonly AppSettings _settings;
    private readonly Action<string> _copyToLocalClipboard;
    private readonly Func<string, string?> _env;
    private readonly Func<AiProviderOptions, IAiProvider> _providerFactory;
    private readonly object _gate = new();

    private IViewerAiSession? _session;
    private CopilotService? _service;
    private AiProviderKind _providerKind;
    private string _providerName = "";
    private string? _revokedBy;
    private CancellationTokenSource? _cts;
    private CopilotPurpose? _retryPurpose;

    public CopilotPanelViewModel(AppSettings settings, Action<string> copyToLocalClipboard,
        Func<string, string?>? env = null, Func<AiProviderOptions, IAiProvider>? providerFactory = null)
    {
        _settings = settings;
        _copyToLocalClipboard = copyToLocalClipboard;
        _env = env ?? Environment.GetEnvironmentVariable;
        _providerFactory = providerFactory ?? (o => new OpenAiCompatibleProvider(o));

        _endpoint = string.IsNullOrWhiteSpace(settings.AiEndpoint) ? DefaultEndpoint : settings.AiEndpoint;
        _model = settings.AiModel ?? "";

        EnableCommand = ReactiveCommand.CreateFromTask(EnableAsync, this.WhenAnyValue(x => x.CanEnable));
        TurnOffCommand = ReactiveCommand.CreateFromTask(TurnOffAsync, this.WhenAnyValue(x => x.CanTurnOff));
        SuggestCommand = ReactiveCommand.CreateFromTask(SuggestAsync, this.WhenAnyValue(x => x.CanAsk));
        SummarizeCommand = ReactiveCommand.CreateFromTask(SummarizeAsync, this.WhenAnyValue(x => x.CanSummarize));
        CancelCommand = ReactiveCommand.Create(CancelCall);
        RetryCommand = ReactiveCommand.CreateFromTask(RetryAsync, this.WhenAnyValue(x => x.HasRetry));
        CopyCommand = ReactiveCommand.Create<CopilotItemViewModel>(Copy);
        ShareCommand = ReactiveCommand.CreateFromTask<CopilotItemViewModel>(ShareAsync);
        SaveCommand = ReactiveCommand.CreateFromTask<CopilotItemViewModel>(SaveAsync);
        TogglePanelCommand = ReactiveCommand.Create(() => { IsOpen = !IsOpen; });
    }

    // ── Settings (the expert's own) ───────────────────────────────────────────

    private string _endpoint;
    public string Endpoint { get => _endpoint; set => this.RaiseAndSetIfChanged(ref _endpoint, value); }

    private string _model;
    public string Model { get => _model; set => this.RaiseAndSetIfChanged(ref _model, value); }

    private string _keyEnvName = "";
    /// <summary>
    /// The NAME of an environment variable that holds the API key, if one is needed. The key itself is read from it at
    /// the moment the copilot is enabled, is only passed to the provider, and is never stored or logged.
    /// </summary>
    public string KeyEnvName { get => _keyEnvName; set => this.RaiseAndSetIfChanged(ref _keyEnvName, value); }

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; set => this.RaiseAndSetIfChanged(ref _isOpen, value); }

    public string Title => "AI assistant (optional)";
    public string Footer => AiWording.Footer;

    // ── Consent state ─────────────────────────────────────────────────────────

    public CopilotConsentState ConsentState
    {
        get
        {
            var s = _session;
            return s == null
                ? new CopilotConsentState(CopilotConsentKind.Off, "Off")
                : CopilotConsentStateMapper.Map(s.Consent.Snapshot, _revokedBy);
        }
    }

    /// <summary>Always visible, in plain words: Off / Waiting / Allowed: ... / Declined / Turned off by ...</summary>
    public string ConsentText => ConsentState.Text;

    private bool IsKind(CopilotConsentKind k) => ConsentState.Kind == k;
    public bool IsWaiting => IsKind(CopilotConsentKind.Waiting);
    public bool IsAllowed => IsKind(CopilotConsentKind.Allowed);

    private bool InSettingsState => !IsWaiting && !IsAllowed;

    // ── Provider ──────────────────────────────────────────────────────────────

    public bool HasProvider => _service != null;
    public string ProviderLine => _service == null ? "" : AiWording.ProviderForExpert(_providerKind, _providerName);

    // ── What can be done now ──────────────────────────────────────────────────

    public bool CanEditSettings => InSettingsState;
    public bool IsConnected => _session?.IsConnected == true;
    public bool CanEnable => _session != null && IsConnected && InSettingsState;
    public bool CanTurnOff => IsWaiting || IsAllowed;
    public bool IsBusy => _service?.IsBusy == true;
    public bool CanAsk => IsAllowed && !IsBusy && _service != null;
    /// <summary>A summary also works after the session, from what was already allowed.</summary>
    public bool CanSummarize => (IsAllowed || IsKind(CopilotConsentKind.SessionEnded)) && !IsBusy && _service != null;
    public bool HasItems => Items.Count > 0;
    /// <summary>True when a session has ended and the panel still holds answers the expert may want to read.</summary>
    public bool HasPostSession => _service != null && !IsConnected && (HasItems || IsKind(CopilotConsentKind.SessionEnded));

    public string BusyText => IsBusy ? "Asking the AI " + ProviderLine.ToLowerInvariant() + " …" : "";

    private string _message = "";
    /// <summary>A plain-words notice (an error with its cause, or a hint). Never affects the session.</summary>
    public string Message { get => _message; private set { this.RaiseAndSetIfChanged(ref _message, value); this.RaisePropertyChanged(nameof(HasMessage)); } }
    public bool HasMessage => _message.Length > 0;

    private string _hint = "";
    /// <summary>What to try next after an AI problem. Empty when there is nothing to suggest.</summary>
    public string Hint { get => _hint; private set { this.RaiseAndSetIfChanged(ref _hint, value); this.RaisePropertyChanged(nameof(HasHint)); } }
    public bool HasHint => _hint.Length > 0;
    public bool HasRetry => _retryPurpose != null && !IsBusy && CanRetryNow;
    private bool CanRetryNow => _retryPurpose == CopilotPurpose.Suggest ? CanAsk : CanSummarize;

    public ObservableCollection<CopilotItemViewModel> Items { get; } = new();

    public ReactiveCommand<Unit, Unit> EnableCommand { get; }
    public ReactiveCommand<Unit, Unit> TurnOffCommand { get; }
    public ReactiveCommand<Unit, Unit> SuggestCommand { get; }
    public ReactiveCommand<Unit, Unit> SummarizeCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }
    public ReactiveCommand<Unit, Unit> RetryCommand { get; }
    public ReactiveCommand<CopilotItemViewModel, Unit> CopyCommand { get; }
    public ReactiveCommand<CopilotItemViewModel, Unit> ShareCommand { get; }
    public ReactiveCommand<CopilotItemViewModel, Unit> SaveCommand { get; }
    public ReactiveCommand<Unit, Unit> TogglePanelCommand { get; }

    /// <summary>(suggested file name, text) -> saved? Set by the app (a save dialog). Local file, explicit action only.</summary>
    public Func<string, string, Task<bool>>? SaveFileCallback { get; set; }

    // ── Session wiring ────────────────────────────────────────────────────────

    /// <summary>Starts watching a session. The previous session's service and answers are dropped first.</summary>
    public void Attach(IViewerAiSession session)
    {
        Detach(clearAnswers: true);
        lock (_gate) { _session = session; _revokedBy = null; }
        session.Consent.Changed += OnConsentChanged;
        session.Timeline.Appended += OnTimelineAppended;
        session.Connected += OnConnection;
        session.Disconnected += OnConnection;
        RaiseAll();
    }

    /// <summary>Re-reads connection and consent state (called when the viewer goes live).</summary>
    public void Refresh() => RaiseAll();

    private void Detach(bool clearAnswers)
    {
        IViewerAiSession? s;
        CopilotService? svc;
        lock (_gate) { s = _session; svc = _service; _session = null; _service = null; }
        _cts?.Cancel();
        if (s != null)
        {
            s.Consent.Changed -= OnConsentChanged;
            s.Timeline.Appended -= OnTimelineAppended;
            s.Connected -= OnConnection;
            s.Disconnected -= OnConnection;
        }
        if (svc != null)
        {
            svc.InvocationStarted -= OnInvocationStarted;
            svc.InvocationFinished -= OnInvocationFinished;
            svc.Dispose();
        }
        if (clearAnswers) { OnUi(() => { Items.Clear(); Message = ""; _retryPurpose = null; }); }
    }

    public void Dispose() { Detach(clearAnswers: false); }

    private void OnConnection() => RaiseAll();

    private void OnConsentChanged(AiConsentSnapshot snap)
    {
        // A new request starts over: forget who ended the last one.
        if (snap.Phase == AiConsentPhase.Requested) _revokedBy = null;
        RaiseAll();
    }

    private void OnTimelineAppended(SessionEvent e)
    {
        if (e.Kind != SessionEventKind.AiConsentRevoked) return;
        _revokedBy = e.Fields.TryGetValue("by", out var by) ? by : null;
        RaiseAll();
    }

    private void OnInvocationStarted(CopilotPurpose _) => RaiseAll();
    private void OnInvocationFinished(CopilotPurpose _, CopilotStatus __) => RaiseAll();

    // ── Enable: the only thing it does is ask ─────────────────────────────────

    public async Task EnableAsync()
    {
        var session = _session;
        if (session == null || !CanEnable) return;
        Message = "";
        Hint = "";

        if (!TryBuildOptions(out var options, out var uri, out var error)) { Message = error; return; }

        IAiProvider provider;
        try { provider = _providerFactory(options!); }
        catch (Exception e) { Message = e is AiProviderException ? e.Message : "The AI settings could not be used."; Hint = FailureNotices.ForAi(e).NextStep; return; }

        var kind = OpenAiCompatibleProvider.IsLoopback(uri!) ? AiProviderKind.Local : AiProviderKind.Cloud;
        var name = ProviderNameFor(kind, options!.Model, uri!);

        // The settings are remembered (endpoint and model only). Never the key, never "on".
        _settings.AiEndpoint = Endpoint.Trim();
        _settings.AiModel = options.Model;
        _settings.Save();

        // A fresh service for this request. It buffers nothing and calls nothing until consent is granted.
        var service = new CopilotService(session, provider, session.Timeline);
        service.InvocationStarted += OnInvocationStarted;
        service.InvocationFinished += OnInvocationFinished;
        CopilotService? old;
        lock (_gate) { old = _service; _service = service; _providerKind = kind; _providerName = name; }
        DisposeService(old);
        _revokedBy = null;
        RaiseAll();

        bool sent;
        try { sent = await session.RequestAiConsentAsync(new AiConsentRequest(AiScopes.Timeline, kind, name)); }
        catch { sent = false; }

        if (!sent)
        {
            Message = "The other person could not be asked. The AI assistant is not available on this connection.";
            CopilotService? mine;
            lock (_gate) { mine = ReferenceEquals(_service, service) ? service : null; if (mine != null) _service = null; }
            DisposeService(mine);
        }
        RaiseAll();
    }

    private void DisposeService(CopilotService? svc)
    {
        if (svc == null) return;
        svc.InvocationStarted -= OnInvocationStarted;
        svc.InvocationFinished -= OnInvocationFinished;
        svc.Dispose();
    }

    private bool TryBuildOptions(out AiProviderOptions? options, out Uri? uri, out string error)
    {
        options = null; uri = null; error = "";
        var model = (Model ?? "").Trim();
        if (model.Length == 0) { error = "Enter the name of the model to use."; return false; }

        var text = (Endpoint ?? "").Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            error = "Enter the AI address as http:// or https:// followed by the address.";
            return false;
        }
        // The provider adds /v1/chat/completions itself, so a pasted ".../v1" must not be doubled.
        var path = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) path = path[..^3];
        uri = new Uri(path);

        string? key = null;
        var envName = (KeyEnvName ?? "").Trim();
        if (envName.Length > 0)
        {
            key = _env(envName);
            if (string.IsNullOrEmpty(key))
            {
                error = $"The environment variable {envName} is not set.";
                return false;
            }
        }
        options = new AiProviderOptions { BaseUrl = uri, Model = model, ApiKey = key };
        return true;
    }

    /// <summary>"{model} on this computer" for a local model, the address's host name for a cloud one; at most 64 characters, no control characters.</summary>
    public static string ProviderNameFor(AiProviderKind kind, string model, Uri endpoint)
    {
        const int Max = AiConsentRequest.MaxProviderNameChars;
        string raw;
        if (kind == AiProviderKind.Local)
        {
            const string suffix = " on this computer";
            var m = Clean(model);
            if (m.Length > Max - suffix.Length) m = m[..(Max - suffix.Length)].TrimEnd();
            raw = m + suffix;
        }
        else raw = Clean(endpoint.Host);
        if (raw.Length > Max) raw = raw[..Max].TrimEnd();
        return raw.Length == 0 ? "AI model" : raw;
    }

    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(char.IsControl(c) ? ' ' : c);
        return sb.ToString().Trim();
    }

    // ── Turn off / cancel ─────────────────────────────────────────────────────

    public async Task TurnOffAsync()
    {
        var s = _session;
        if (s == null) return;
        await s.RevokeAiAsync();
        RaiseAll();
    }

    private void CancelCall() { try { _cts?.Cancel(); } catch (ObjectDisposedException) { } }

    // ── Asking ────────────────────────────────────────────────────────────────

    public Task SuggestAsync() => RunAsync(CopilotPurpose.Suggest);
    public Task SummarizeAsync() => RunAsync(CopilotPurpose.Summary);
    private Task RetryAsync() => _retryPurpose is { } p ? RunAsync(p) : Task.CompletedTask;

    private async Task RunAsync(CopilotPurpose purpose)
    {
        var svc = _service;
        if (svc == null || !(purpose == CopilotPurpose.Suggest ? CanAsk : CanSummarize)) return;

        Message = "";
        _retryPurpose = null;
        var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            if (purpose == CopilotPurpose.Suggest)
            {
                var list = await svc.SuggestNextStepsAsync(null, cts.Token);
                OnUi(() => { foreach (var s in list) Items.Add(Adopt(new CopilotItemViewModel(s))); });
            }
            else
            {
                var summary = await svc.SummarizeAsync(cts.Token);
                if (summary != null) OnUi(() => Items.Add(NewSummaryItem(summary)));
            }
        }
        catch (Exception ex) { Message = StatusText(CopilotStatus.Error); Hint = FailureNotices.ForAi(ex).NextStep; _retryPurpose = purpose; }
        finally { if (ReferenceEquals(_cts, cts)) _cts = null; cts.Dispose(); }

        var status = svc.LastStatus;
        var text = StatusText(status);
        if (status == CopilotStatus.Ok && Items.Count == 0) text = "The AI had nothing to suggest this time.";
        OnUi(() =>
        {
            if (text.Length > 0) Message = text;
            if (status is CopilotStatus.Timeout or CopilotStatus.Error)
                Hint = FailureNotices.ForAi(new AiProviderException(status == CopilotStatus.Timeout ? AiProviderFailure.Timeout : AiProviderFailure.Network, "")).NextStep;
            _retryPurpose = status is CopilotStatus.Timeout or CopilotStatus.Error ? purpose : _retryPurpose;
        });
        RaiseAll();
    }

    private CopilotItemViewModel NewSummaryItem(AiSummary s) => Adopt(new CopilotItemViewModel(s) { CanShare = IsConnected });

    // Gives the item its three buttons. Each goes through the panel, so each stays local or explicit.
    private CopilotItemViewModel Adopt(CopilotItemViewModel item)
    {
        item.CopyCommand = ReactiveCommand.Create(() => Copy(item));
        item.ShareCommand = ReactiveCommand.CreateFromTask(() => ShareAsync(item));
        item.SaveCommand = ReactiveCommand.CreateFromTask(() => SaveAsync(item));
        return item;
    }

    /// <summary>Plain cause, no codes. The session is not touched by any of these.</summary>
    public static string StatusText(CopilotStatus status) => status switch
    {
        CopilotStatus.None or CopilotStatus.Ok => "",
        CopilotStatus.NoConsent => "The other person has not allowed the AI assistant.",
        CopilotStatus.NothingToSend => "There is nothing to look at yet. The AI only sees what happens while it is allowed.",
        CopilotStatus.Busy => "The AI is already working on something.",
        CopilotStatus.Cancelled => "Stopped.",
        CopilotStatus.Timeout => "The AI took too long to answer. You can try again.",
        _ => "The AI could not answer. It may be switched off or unreachable, or the address or model may be wrong. Check them and try again.",
    };

    // ── Item actions ──────────────────────────────────────────────────────────

    /// <summary>The only way text leaves the panel: onto this computer's own clipboard. Nothing is sent to the other computer.</summary>
    private void Copy(CopilotItemViewModel item) => _copyToLocalClipboard(item.CopyText);

    private async Task ShareAsync(CopilotItemViewModel item)
    {
        if (!item.IsSummary) return;
        var s = _session;
        if (s == null || !s.IsConnected) { item.CanShare = false; item.ShareStatus = CopilotItemViewModel.ShareUnavailableText; return; }
        // Only on this explicit press. Never automatic.
        bool ok;
        try { ok = await s.ShareAiSummaryAsync(item.Summary!); } catch { ok = false; }
        item.ShareStatus = ok ? "Shared. The other person can open it if they choose." : CopilotItemViewModel.ShareUnavailableText;
    }

    private async Task SaveAsync(CopilotItemViewModel item)
    {
        if (!item.IsSummary) return;
        var save = SaveFileCallback;
        if (save == null) { item.SaveStatus = "Saving is not available here."; return; }
        bool ok;
        try { ok = await save("ai-summary.txt", item.FileText); } catch { ok = false; }
        item.SaveStatus = ok ? "Saved to a file on this computer." : "Not saved.";
    }

    // ── Notifications ─────────────────────────────────────────────────────────

    private void OnUi(Action a) { if (_ui.CheckAccess()) a(); else _ui.Post(a); }

    private void RaiseAll() => OnUi(() =>
    {
        var connected = IsConnected;
        foreach (var i in Items) if (i.IsSummary) i.CanShare = connected;
        foreach (var n in new[]
        {
            nameof(ConsentState), nameof(ConsentText), nameof(IsWaiting), nameof(IsAllowed), nameof(CanEditSettings),
            nameof(IsConnected), nameof(CanEnable), nameof(CanTurnOff), nameof(IsBusy), nameof(BusyText), nameof(CanAsk),
            nameof(CanSummarize), nameof(HasProvider), nameof(ProviderLine), nameof(HasItems), nameof(HasPostSession), nameof(HasRetry),
        }) this.RaisePropertyChanged(n);
    });
}
