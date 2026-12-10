using System.Globalization;
using System.Text;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;

namespace PixelWizard.AI;

public enum CopilotPurpose { Suggest, Summary }

public enum CopilotStatus { None, Ok, NoConsent, NothingToSend, Busy, Cancelled, Timeout, Error }

/// <summary>
/// The viewer-side orchestrator (ADR-002 B4): buffers the redacted context the host sent while consent allows
/// it, asks the configured provider for text, and audits every call on the viewer timeline. Outputs are the
/// Core text records only. Nothing here can express an action on any machine (ADR-002 B5).
/// <para>
/// Summary after the session: the UI calls <see cref="MarkSessionEnding"/> just before it resets consent.
/// That keeps a private copy of the context buffered while consent was granted, so <see cref="SummarizeAsync"/>
/// still works once the session is over. A revoke that happens before that point has already cleared everything.
/// </para>
/// </summary>
public sealed class CopilotService : IDisposable
{
    public const int MaxBufferChars = 64 * 1024;

    private readonly IAiContextSource _source;
    private readonly IAiProvider _provider;
    private readonly ISessionTimeline _timeline;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private readonly List<AiContextItem> _buffer = new();
    private int _bufferChars;
    private List<AiContextItem>? _retained;
    private bool _ending;
    private int _busy;
    private CancellationTokenSource? _inflight;

    public CopilotService(IAiContextSource source, IAiProvider provider, ISessionTimeline timeline, Func<DateTimeOffset>? clock = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _timeline = timeline ?? throw new ArgumentNullException(nameof(timeline));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _source.ContextReceived += OnContext;
        _source.Consent.Changed += OnConsentChanged;
    }

    /// <summary>Raised when a provider call begins, so the UI can show "AI is thinking".</summary>
    public event Action<CopilotPurpose>? InvocationStarted;

    /// <summary>Raised when the call ends, whatever the outcome.</summary>
    public event Action<CopilotPurpose, CopilotStatus>? InvocationFinished;

    public bool IsBusy => Volatile.Read(ref _busy) != 0;

    /// <summary>The status of the most recent call or refused call. Informational only.</summary>
    public CopilotStatus LastStatus { get; private set; }

    public int BufferedItemCount { get { lock (_gate) return _buffer.Count; } }
    public int BufferedChars { get { lock (_gate) return _bufferChars; } }

    public void Dispose()
    {
        _source.ContextReceived -= OnContext;
        _source.Consent.Changed -= OnConsentChanged;
        CancelInflight();
    }

    /// <summary>Call just before the session's consent is reset at session end, to allow a later summary.</summary>
    public void MarkSessionEnding()
    {
        lock (_gate)
        {
            if (!_source.Consent.IsGranted) return;
            _ending = true;
            _retained = new List<AiContextItem>(_buffer);
        }
    }

    // ---- context buffer ----

    private void OnContext(AiContextItem item)
    {
        if (item == null || string.IsNullOrEmpty(item.Text)) return;
        if (!_source.Consent.Allows(item.Scope)) return;
        lock (_gate)
        {
            var text = item.Text.Length > MaxBufferChars ? item.Text[^MaxBufferChars..] : item.Text;
            var stored = text.Length == item.Text.Length ? item : item with { Text = text };
            _buffer.Add(stored);
            _bufferChars += stored.Text.Length;
            while (_bufferChars > MaxBufferChars && _buffer.Count > 1)
            {
                _bufferChars -= _buffer[0].Text.Length;
                _buffer.RemoveAt(0);
            }
        }
    }

    private void OnConsentChanged(AiConsentSnapshot snap)
    {
        if (snap.Phase == AiConsentPhase.Granted)
        {
            lock (_gate)
            {
                // A fresh grant starts a fresh session's worth of context.
                _retained = null;
                _ending = false;
            }
            return;
        }
        lock (_gate)
        {
            _buffer.Clear();
            _bufferChars = 0;
            if (!_ending) _retained = null;
        }
        CancelInflight();
    }

    private void CancelInflight()
    {
        CancellationTokenSource? cts;
        lock (_gate) cts = _inflight;
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    // ---- public operations ----

    /// <summary>Up to 5 text suggestions. Empty when there is no consent, nothing to send, the copilot is busy, or the call failed (see <see cref="LastStatus"/>).</summary>
    public async Task<IReadOnlyList<AiSuggestion>> SuggestNextStepsAsync(string? expertNote, CancellationToken ct)
    {
        if (!_source.Consent.IsGranted) return Refuse<IReadOnlyList<AiSuggestion>>(CopilotStatus.NoConsent, Array.Empty<AiSuggestion>());
        var items = Snapshot(_buffer);
        if (items.Count == 0 && string.IsNullOrWhiteSpace(expertNote))
            return Refuse<IReadOnlyList<AiSuggestion>>(CopilotStatus.NothingToSend, Array.Empty<AiSuggestion>());

        var prompt = CopilotPrompts.BuildSuggestPrompt(items, expertNote);
        var (_, completion) = await RunAsync(CopilotPurpose.Suggest, prompt, items, grantBound: true, ct).ConfigureAwait(false);
        return completion == null
            ? Array.Empty<AiSuggestion>()
            : CopilotPrompts.ParseSuggestions(completion.Text, _clock);
    }

    /// <summary>A short summary, or null when there is no buffered context, consent was revoked, the copilot is busy, or the call failed.</summary>
    public async Task<AiSummary?> SummarizeAsync(CancellationToken ct)
    {
        List<AiContextItem> items;
        bool granted;
        lock (_gate)
        {
            granted = _source.Consent.IsGranted;
            items = granted ? new List<AiContextItem>(_buffer) : _retained != null ? new List<AiContextItem>(_retained) : new();
        }
        if (items.Count == 0)
            return Refuse<AiSummary?>(granted ? CopilotStatus.NothingToSend : CopilotStatus.NoConsent, null);

        var prompt = CopilotPrompts.BuildSummaryPrompt(items);
        var (_, completion) = await RunAsync(CopilotPurpose.Summary, prompt, items, grantBound: granted, ct).ConfigureAwait(false);
        if (completion == null) return null;
        var text = CopilotPrompts.CleanSummary(completion.Text);
        return text.Length == 0 ? null : new AiSummary(Guid.NewGuid(), _clock(), text);
    }

    private T Refuse<T>(CopilotStatus status, T value)
    {
        LastStatus = status;
        return value;
    }

    private List<AiContextItem> Snapshot(List<AiContextItem> from)
    {
        lock (_gate) return new List<AiContextItem>(from);
    }

    // ---- the one place a provider is called ----

    private async Task<(CopilotStatus, AiCompletion?)> RunAsync(
        CopilotPurpose purpose, AiPrompt prompt, IReadOnlyList<AiContextItem> items, bool grantBound, CancellationToken ct)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
        {
            LastStatus = CopilotStatus.Busy;
            return (CopilotStatus.Busy, null);
        }

        var inflight = grantBound
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, _source.Consent.GrantToken)
            : CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) _inflight = inflight;

        var started = _clock();
        var status = CopilotStatus.Error;
        AiCompletion? completion = null;
        string? model = (_provider as IAiModelInfo)?.Model;
        try
        {
            InvocationStarted?.Invoke(purpose);
            try
            {
                var result = await _provider.CompleteAsync(prompt, inflight.Token).ConfigureAwait(false);
                if (inflight.IsCancellationRequested)
                    status = CopilotStatus.Cancelled; // revoked or cancelled while answering: the answer is discarded
                else
                {
                    completion = result;
                    status = CopilotStatus.Ok;
                    if (!string.IsNullOrWhiteSpace(result.Model)) model = result.Model;
                }
            }
            catch (OperationCanceledException) { status = CopilotStatus.Cancelled; }
            catch (AiProviderException e) when (e.Failure == AiProviderFailure.Timeout) { status = CopilotStatus.Timeout; }
            catch (Exception) { status = CopilotStatus.Error; }
        }
        finally
        {
            var finished = _clock();
            lock (_gate) { if (ReferenceEquals(_inflight, inflight)) _inflight = null; }
            inflight.Dispose();
            LogInvocation(purpose, prompt, items, status, model, started, finished);
            LastStatus = status;
            Volatile.Write(ref _busy, 0);
        }
        InvocationFinished?.Invoke(purpose, status);
        return (status, status == CopilotStatus.Ok ? completion : null);
    }

    private void LogInvocation(
        CopilotPurpose purpose, AiPrompt prompt, IReadOnlyList<AiContextItem> items,
        CopilotStatus status, string? model, DateTimeOffset started, DateTimeOffset finished)
    {
        var scopes = AiScopes.None;
        var redactions = 0;
        foreach (var i in items) { scopes |= i.Scope; redactions += i.RedactionCount; }
        if (scopes == AiScopes.None) scopes = _source.Consent.Snapshot.GrantedScopes;

        var outcome = status switch
        {
            CopilotStatus.Ok => "ok",
            CopilotStatus.Cancelled => "cancelled",
            CopilotStatus.Timeout => "timeout",
            _ => "error",
        };
        var purposeText = purpose == CopilotPurpose.Suggest ? "suggest" : "summary";
        var bytes = Encoding.UTF8.GetByteCount(prompt.System) + Encoding.UTF8.GetByteCount(prompt.User);
        var latency = Math.Max(0, (long)(finished - started).TotalMilliseconds);
        var inv = CultureInfo.InvariantCulture;

        var fields = new Dictionary<string, string>
        {
            ["providerKind"] = _provider.Kind.ToString(),
            ["provider"] = _provider.DisplayName,
            ["model"] = model ?? string.Empty,
            ["scope"] = scopes.ToString(),
            ["bytesSent"] = bytes.ToString(inv),
            ["contextItems"] = items.Count.ToString(inv),
            ["redactionCount"] = redactions.ToString(inv),
            ["latencyMs"] = latency.ToString(inv),
            ["outcome"] = outcome,
            ["purpose"] = purposeText,
        };
        _timeline.Append(
            SessionEventSource.Ai, SessionEventKind.AiInvocation,
            status == CopilotStatus.Ok || status == CopilotStatus.Cancelled ? SessionEventSeverity.Info : SessionEventSeverity.Warning,
            SessionEventSensitivity.Public,
            $"AI {purposeText}: {outcome}", fields);
    }
}
