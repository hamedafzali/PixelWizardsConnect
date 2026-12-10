namespace PixelWizard.Core.Ai;

/// <summary>
/// The per-session AI consent state machine (ADR-002 B4), used identically on host and viewer so both
/// sides agree on what is allowed. Off by default. Consent is never remembered: <see cref="Reset"/> runs
/// at every session start and end.
/// <code>
///   Off       --TryRequest--&gt;          Requested
///   Requested --TryDecide(true, s)--&gt;  Granted(s)   s non-empty, s ⊆ requested, s ⊆ GrantableScopes
///   Requested --TryDecide(false)--&gt;    Off
///   Granted   --TryRequest--&gt;          Requested    (a new request, e.g. another provider, ends the grant first)
///   Requested --TryRequest--&gt;          rejected     (one prompt at a time)
///   any       --Revoke / Reset--&gt;      Off
/// </code>
/// Every exit from Granted cancels <see cref="GrantToken"/>, so in-flight AI work stops at once.
/// Screen-share approval is a precondition that the session enforces; this class does not know about it.
/// </summary>
public sealed class AiConsent
{
    /// <summary>Phase 6 grants Timeline only. ScreenText needs on-host text extraction, which does not exist yet.</summary>
    public const AiScopes GrantableScopes = AiScopes.Timeline;

    private readonly object _gate = new();
    private AiConsentPhase _phase = AiConsentPhase.Off;
    private AiConsentRequest? _request;
    private AiScopes _granted;
    private long _generation;
    private AiConsentEndReason _endReason;
    private AiConsentPhase _previous;
    private CancellationTokenSource _grantCts = CreateCancelled();

    /// <summary>Raised after every transition, outside the lock.</summary>
    public event Action<AiConsentSnapshot>? Changed;

    public AiConsentSnapshot Snapshot
    {
        get { lock (_gate) return Snap(); }
    }

    public bool IsGranted
    {
        get { lock (_gate) return _phase == AiConsentPhase.Granted; }
    }

    /// <summary>Cancelled whenever the current grant ends (or already cancelled when nothing is granted).</summary>
    public CancellationToken GrantToken
    {
        get { lock (_gate) return _grantCts.Token; }
    }

    /// <summary>True only while granted and every bit of <paramref name="scope"/> was granted. None is never allowed.</summary>
    public bool Allows(AiScopes scope)
    {
        lock (_gate)
            return _phase == AiConsentPhase.Granted && scope != AiScopes.None && (scope & ~_granted) == 0;
    }

    public bool TryRequest(AiConsentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.IsValid) return false;
        AiConsentSnapshot snap;
        lock (_gate)
        {
            if (_phase == AiConsentPhase.Requested) return false;
            EndGrant();
            Begin(_phase == AiConsentPhase.Granted ? AiConsentEndReason.Superseded : AiConsentEndReason.None);
            _phase = AiConsentPhase.Requested;
            _request = request;
            _granted = AiScopes.None;
            snap = Advance();
        }
        Changed?.Invoke(snap);
        return true;
    }

    /// <summary>Applies the host's decision. Anything not matching the open request is rejected and changes nothing.</summary>
    public bool TryDecide(bool granted, AiScopes scopes)
    {
        AiConsentSnapshot snap;
        lock (_gate)
        {
            if (_phase != AiConsentPhase.Requested || _request == null) return false;
            if (granted)
            {
                if (scopes == AiScopes.None || (scopes & ~_request.Scopes) != 0 || (scopes & ~GrantableScopes) != 0)
                    return false;
                Begin(AiConsentEndReason.None);
                _phase = AiConsentPhase.Granted;
                _granted = scopes;
                _grantCts = new CancellationTokenSource();
            }
            else
            {
                if (scopes != AiScopes.None) return false;
                Begin(AiConsentEndReason.Denied);
                _phase = AiConsentPhase.Off;
                _request = null;
                _granted = AiScopes.None;
            }
            snap = Advance();
        }
        Changed?.Invoke(snap);
        return true;
    }

    /// <summary>Either side withdraws. Returns false if already Off.</summary>
    public bool Revoke() => ToOff(AiConsentEndReason.Revoked);

    /// <summary>Session start/end: the consent ends (reported as <see cref="AiConsentEndReason.SessionEnded"/>).</summary>
    public void Reset() => ToOff(AiConsentEndReason.SessionEnded);

    private bool ToOff(AiConsentEndReason reason)
    {
        AiConsentSnapshot snap;
        lock (_gate)
        {
            if (_phase == AiConsentPhase.Off) return false;
            EndGrant();
            Begin(reason);
            _phase = AiConsentPhase.Off;
            _request = null;
            _granted = AiScopes.None;
            snap = Advance();
        }
        Changed?.Invoke(snap);
        return true;
    }

    private void EndGrant()
    {
        if (!_grantCts.IsCancellationRequested) _grantCts.Cancel();
        _grantCts.Dispose();
        _grantCts = CreateCancelled();
    }

    private AiConsentSnapshot Advance()
    {
        _generation++;
        return Snap();
    }

    private void Begin(AiConsentEndReason reason)
    {
        _previous = _phase;
        _endReason = reason;
    }

    private AiConsentSnapshot Snap() => new(_phase, _request, _granted, _generation, _endReason, _previous);

    private static CancellationTokenSource CreateCancelled()
    {
        var cts = new CancellationTokenSource();
        cts.Cancel();
        return cts;
    }
}
