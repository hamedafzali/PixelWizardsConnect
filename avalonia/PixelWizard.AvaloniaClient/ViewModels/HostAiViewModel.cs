using System;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using PixelWizard.Session;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>What the host's AI UI needs from the session. <see cref="HostSession"/> is adapted to this so the model is testable without a transport.</summary>
public interface IHostAiSession
{
    AiConsent Consent { get; }
    ISessionTimeline Timeline { get; }
    event Func<AiConsentRequest, Task<AiScopes>>? AiConsentRequested;
    event Action<AiSummary>? AiSummaryOffered;
    event Action Disconnected;
    Task RevokeAi();
}

public sealed class HostSessionAiAdapter : IHostAiSession
{
    private readonly HostSession _s;
    public HostSessionAiAdapter(HostSession session) => _s = session;

    public AiConsent Consent => _s.Consent;
    public ISessionTimeline Timeline => _s.Timeline;
    public event Func<AiConsentRequest, Task<AiScopes>>? AiConsentRequested { add => _s.AiConsentRequested += value; remove => _s.AiConsentRequested -= value; }
    public event Action<AiSummary>? AiSummaryOffered { add => _s.AiSummaryOffered += value; remove => _s.AiSummaryOffered -= value; }
    public event Action Disconnected { add => _s.Disconnected += value; remove => _s.Disconnected -= value; }
    public Task RevokeAi() => _s.RevokeAi();
}

/// <summary>
/// The host side of the AI copilot (DESIGN-SYSTEM sections 6a and 7): the separate AI consent step, the "AI assistant
/// is on" indicator with its running send count and one-click Turn off, and the non-modal notice for a summary the
/// helper chose to share. Nothing here starts anything: the session only raises <see cref="IHostAiSession.AiConsentRequested"/>
/// after screen-share approval, and an unhandled or failed prompt is a deny. Attached per session, reset when it ends.
/// </summary>
public sealed class HostAiViewModel : ReactiveObject, IDisposable
{
    private readonly Dispatcher _ui = Dispatcher.UIThread;
    private readonly object _gate = new();
    private IHostAiSession? _session;
    private int _sendCount;
    private AiSummary? _offered;
    private bool _summaryOpened;
    private AiConsentDialogViewModel? _openDialog;

    public HostAiViewModel()
    {
        TurnOffCommand = ReactiveCommand.CreateFromTask(TurnOffAsync);
        OpenSummaryCommand = ReactiveCommand.Create(OpenSummary);
        DismissSummaryCommand = ReactiveCommand.Create(DismissSummary);
    }

    /// <summary>
    /// Shows the dialog and completes when its window is gone. Set by the app (a window); <see cref="ShowDialog"/> must
    /// not decide anything itself: the model awaits the dialog's own result. Not set means every request is denied.
    /// </summary>
    public Func<AiConsentDialogViewModel, Task>? ShowDialog { get; set; }

    // ── Indicator ─────────────────────────────────────────────────────────────

    /// <summary>True only while the host's consent is Granted. The whole indicator is absent otherwise.</summary>
    public bool IsOn => _session?.Consent.IsGranted == true;

    public string StatusText => "AI assistant is on";
    public string ScopeText => IsOn ? "Sent: " + AiWording.GrantedScopes(_session!.Consent.Snapshot.GrantedScopes) : "";
    public int SendCount => Volatile.Read(ref _sendCount);
    public string SendCountText => SendCount == 1 ? "Sent to the AI 1 time so far" : $"Sent to the AI {SendCount} times so far";

    public ReactiveCommand<Unit, Unit> TurnOffCommand { get; }

    /// <summary>One action, effective at once: the consent ends and the helper is told.</summary>
    public async Task TurnOffAsync()
    {
        var s = _session;
        if (s == null) return;
        await s.RevokeAi();
    }

    // ── Summary notice ────────────────────────────────────────────────────────

    public bool HasSummaryNotice { get { lock (_gate) return _offered != null && !_summaryOpened; } }
    public string SummaryNoticeText => "Your helper shared an AI-generated summary";

    /// <summary>True once the host pressed Open and until it is dismissed.</summary>
    public bool IsSummaryOpen { get { lock (_gate) return _offered != null && _summaryOpened; } }

    /// <summary>The text is withheld until the host opens it. Never shown automatically.</summary>
    public string SummaryText { get { lock (_gate) return _offered != null && _summaryOpened ? _offered.Text : ""; } }

    public string SummaryLabel => AiWording.AiGeneratedLabel;
    public string SummaryAutomationName { get { lock (_gate) return _offered != null && _summaryOpened ? "AI-generated summary: " + _offered.Text : "AI-generated summary"; } }

    public ReactiveCommand<Unit, Unit> OpenSummaryCommand { get; }
    public ReactiveCommand<Unit, Unit> DismissSummaryCommand { get; }

    private void OpenSummary()
    {
        lock (_gate) { if (_offered == null) return; _summaryOpened = true; }
        RaiseSummary();
    }

    private void DismissSummary()
    {
        lock (_gate) { _offered = null; _summaryOpened = false; }
        RaiseSummary();
    }

    // ── Session wiring ────────────────────────────────────────────────────────

    /// <summary>Starts watching a session. Any earlier session's state is dropped first.</summary>
    public void Attach(IHostAiSession session)
    {
        Reset();
        lock (_gate) _session = session;
        session.Consent.Changed += OnConsentChanged;
        session.Timeline.Appended += OnTimelineAppended;
        session.AiConsentRequested += OnConsentRequestedAsync;
        session.AiSummaryOffered += OnSummaryOffered;
        session.Disconnected += OnDisconnected;
        RaiseIndicator();
    }

    /// <summary>The session ended, or the host stopped. The indicator goes, the count restarts, a waiting prompt denies.</summary>
    public void Reset()
    {
        IHostAiSession? s;
        AiConsentDialogViewModel? dialog;
        lock (_gate)
        {
            s = _session;
            _session = null;
            dialog = _openDialog;
            _offered = null;
            _summaryOpened = false;
        }
        Interlocked.Exchange(ref _sendCount, 0);
        if (s != null)
        {
            s.Consent.Changed -= OnConsentChanged;
            s.Timeline.Appended -= OnTimelineAppended;
            s.AiConsentRequested -= OnConsentRequestedAsync;
            s.AiSummaryOffered -= OnSummaryOffered;
            s.Disconnected -= OnDisconnected;
        }
        dialog?.Deny();
        RaiseIndicator();
        RaiseSummary();
    }

    public void Dispose() => Reset();

    private void OnDisconnected() => _openDialog?.Deny();

    private void OnConsentChanged(AiConsentSnapshot snap)
    {
        // The prompt belongs to the open request. Anything that moves consent on from it (the viewer withdrew the
        // request, the session was reset) closes the prompt as a deny.
        if (snap.Phase != AiConsentPhase.Requested) _openDialog?.Deny();
        RaiseIndicator();
    }

    private void OnTimelineAppended(SessionEvent e)
    {
        if (e.Kind != SessionEventKind.AiContextSent) return;
        Interlocked.Increment(ref _sendCount);
        _ui.Post(() => { this.RaisePropertyChanged(nameof(SendCount)); this.RaisePropertyChanged(nameof(SendCountText)); });
    }

    private void OnSummaryOffered(AiSummary summary)
    {
        lock (_gate) { _offered = summary; _summaryOpened = false; }
        _ui.Post(RaiseSummary);
    }

    // The one place the host's AI prompt is built. Every failure path is a deny.
    private async Task<AiScopes> OnConsentRequestedAsync(AiConsentRequest request)
    {
        var show = ShowDialog;
        var session = _session;
        if (show == null || session == null) return AiScopes.None;

        var dialog = new AiConsentDialogViewModel(request);
        try
        {
            lock (_gate) _openDialog = dialog;
            // The state may already have moved on between the request and now.
            if (session.Consent.Snapshot.Phase != AiConsentPhase.Requested) dialog.Deny();

            _ = _ui.InvokeAsync(async () =>
            {
                try { if (!dialog.IsDecided) await show(dialog); }
                catch { dialog.Deny(); }
                // The window is gone. If nobody decided, nobody allowed.
                dialog.Deny();
            });
            return await dialog.Result.ConfigureAwait(false);
        }
        catch
        {
            dialog.Deny();
            return AiScopes.None;
        }
        finally
        {
            lock (_gate) { if (ReferenceEquals(_openDialog, dialog)) _openDialog = null; }
        }
    }

    private void RaiseIndicator() => _ui.Post(() =>
    {
        this.RaisePropertyChanged(nameof(IsOn));
        this.RaisePropertyChanged(nameof(ScopeText));
        this.RaisePropertyChanged(nameof(SendCount));
        this.RaisePropertyChanged(nameof(SendCountText));
    });

    private void RaiseSummary()
    {
        this.RaisePropertyChanged(nameof(HasSummaryNotice));
        this.RaisePropertyChanged(nameof(IsSummaryOpen));
        this.RaisePropertyChanged(nameof(SummaryText));
        this.RaisePropertyChanged(nameof(SummaryAutomationName));
    }
}
