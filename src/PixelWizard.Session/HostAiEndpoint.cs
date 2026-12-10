using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// The host's half of the AI copilot protocol (ADR-002 B4, PROTOCOL.md 110-114). It owns the host's single
/// <see cref="AiConsent"/>. The session decides whether AI is available at all (approved, connected, both Hellos
/// advertise AiCopilot) and only then hands messages here; this class never touches the transport itself.
///
/// Safety rules kept here:
///  * Anything other than an explicit, applied grant is a deny: no handler, a throwing handler and an empty
///    result all deny. The result is clamped to what was requested and what Phase 6 can grant.
///  * The decision sent back is the one <see cref="AiConsent"/> actually applied.
///  * A decision for a prompt that was revoked, reset or superseded while the dialog was open is dropped.
///  * It knows nothing about input, the clipboard or the screen.
/// </summary>
internal sealed class HostAiEndpoint
{
    private readonly ISessionTimeline _timeline;
    private readonly Func<bool> _available;
    private readonly Func<NetworkMessage, Task> _send;
    private readonly Func<Func<AiConsentRequest, Task<AiScopes>>?> _consentHandler;
    private readonly Action<AiSummary> _onSummary;
    private readonly Action _onGranted;
    // All consent mutations go through this gate so a decision can be matched to the exact prompt it answers.
    private readonly object _gate = new();

    public HostAiEndpoint(ISessionTimeline timeline, Func<bool> available, Func<NetworkMessage, Task> send,
        Func<Func<AiConsentRequest, Task<AiScopes>>?> consentHandler, Action<AiSummary> onSummary, Action onGranted)
    {
        _onGranted = onGranted;
        _timeline = timeline;
        _available = available;
        _send = send;
        _consentHandler = consentHandler;
        _onSummary = onSummary;
    }

    public AiConsent Consent { get; } = new();

    /// <summary>Forget everything: every connect, disconnect and stop.</summary>
    public void Reset()
    {
        lock (_gate) Consent.Reset();
    }

    private void Reject(MessageType type, string reason) => AiLog.Rejected(_timeline, ParticipantRole.Viewer, type, reason);

    private static NetworkMessage Msg(MessageType type, byte[] data) => new() { Type = type, Data = data };

    /// <summary>Handles one AI message from the viewer. Never throws for bad input.</summary>
    public void Receive(NetworkMessage msg)
    {
        try
        {
            switch (MessageDispatch.ClassifyCollaboration(msg.Type))
            {
                case CollaborationDispatchAction.AiConsentRequest:
                    ReceiveRequest(AiConsentRequestMessage.Deserialize(msg.Data));
                    break;
                case CollaborationDispatchAction.AiConsentRevoked:
                    AiConsentRevokedMessage.Validate(msg.Data);
                    ReceiveRevoked();
                    break;
                case CollaborationDispatchAction.AiSummaryOffer:
                    ReceiveSummary(AiSummaryOfferMessage.Deserialize(msg.Data));
                    break;
                default:
                    // 111 and 113 only ever travel host -> viewer: from the viewer they are malformed.
                    Reject(msg.Type, "wrong direction");
                    break;
            }
        }
        catch (Exception ex) when (AiLog.IsParseFailure(ex))
        {
            Reject(msg.Type, "malformed");
        }
    }

    private void ReceiveRequest(AiConsentRequestMessage m)
    {
        var request = AiLog.ToCore(m);
        long generation;
        lock (_gate)
        {
            if (!request.IsValid) { Reject(MessageType.AiConsentRequest, "invalid request"); return; }
            if (!Consent.TryRequest(request)) { Reject(MessageType.AiConsentRequest, "a consent prompt is already open"); return; }
            generation = Consent.Snapshot.Generation;
        }
        AiLog.Append(_timeline, SessionEventSource.Viewer, SessionEventKind.AiConsentRequested, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "AI consent requested", new Dictionary<string, string>
            {
                ["scopes"] = AiLog.ScopesText(request.Scopes),
                ["providerKind"] = request.ProviderKind.ToString(),
                ["provider"] = request.ProviderName,
            });
        _ = DecideAsync(request, generation);
    }

    private async Task DecideAsync(AiConsentRequest request, long generation)
    {
        AiScopes chosen = AiScopes.None;
        try
        {
            var handler = _consentHandler();
            if (handler != null) chosen = await handler(request).ConfigureAwait(false);
        }
        catch
        {
            chosen = AiScopes.None; // a throwing UI hook is a deny
        }

        chosen &= request.Scopes & AiConsent.GrantableScopes;
        bool grant = chosen != AiScopes.None;
        lock (_gate)
        {
            // Revoked, reset or superseded while the prompt was open: the answer belongs to a prompt that no longer exists.
            if (Consent.Snapshot.Generation != generation) return;
            if (!Consent.TryDecide(grant, grant ? chosen : AiScopes.None)) return;
        }

        AiLog.Append(_timeline, SessionEventSource.Host, grant ? SessionEventKind.AiConsentGranted : SessionEventKind.AiConsentDenied,
            SessionEventSeverity.Info, SessionEventSensitivity.Public, grant ? "AI consent granted" : "AI consent denied",
            new Dictionary<string, string> { ["scopes"] = AiLog.ScopesText(grant ? chosen : AiScopes.None) });

        if (!_available()) return;
        try
        {
            await _send(Msg(MessageType.AiConsentDecision,
                new AiConsentDecisionMessage { Granted = grant, ScopesGranted = (byte)(grant ? chosen : AiScopes.None) }.Serialize()))
                .ConfigureAwait(false);
        }
        catch
        {
            // The transport reports its own errors; the local state is already authoritative.
        }
        // Only after 111 is on the wire (the viewer discards context until it has seen the grant).
        if (grant) { try { _onGranted(); } catch { } }
    }

    private void ReceiveRevoked()
    {
        bool changed;
        lock (_gate) changed = Consent.Revoke();
        if (changed) LogRevoked(ParticipantRole.Viewer);
    }

    private void LogRevoked(ParticipantRole by) =>
        AiLog.Append(_timeline, by == ParticipantRole.Host ? SessionEventSource.Host : SessionEventSource.Viewer,
            SessionEventKind.AiConsentRevoked, SessionEventSeverity.Info, SessionEventSensitivity.Public,
            "AI consent revoked", new Dictionary<string, string> { ["by"] = by.ToString() });

    /// <summary>The host withdraws consent: applied locally first (so it takes effect at once), then the viewer is told.</summary>
    public async Task RevokeAsync()
    {
        bool changed;
        lock (_gate) changed = Consent.Revoke();
        if (changed) LogRevoked(ParticipantRole.Host);
        if (!_available()) return;
        try { await _send(Msg(MessageType.AiConsentRevoked, AiConsentRevokedMessage.Serialize())).ConfigureAwait(false); }
        catch { }
    }

    private void ReceiveSummary(AiSummaryOfferMessage m)
    {
        // No consent is needed: the text is the viewer's own and the host decides whether to open it.
        // It is never displayed here and its text is never logged.
        AiLog.Append(_timeline, SessionEventSource.Viewer, SessionEventKind.AiSummaryShared, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "AI summary offered", new Dictionary<string, string>
            {
                ["id"] = m.Id.ToString(),
                ["bytes"] = System.Text.Encoding.UTF8.GetByteCount(m.Text).ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
        try { _onSummary(new AiSummary(m.Id, DateTimeOffset.UtcNow, m.Text)); } catch { }
    }
}
