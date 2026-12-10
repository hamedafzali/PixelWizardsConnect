using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>
/// The viewer's half of the AI copilot protocol. It mirrors the host's <see cref="AiConsent"/>: a request is applied
/// locally and sent, and only the host's 111 can grant. Context (113) is accepted only while the local consent allows
/// its scope; otherwise it is discarded and a Warning is logged without the text. The context text is never logged
/// here: the copilot records its own AiInvocation entries later.
/// </summary>
internal sealed class ViewerAiEndpoint
{
    private readonly ISessionTimeline _timeline;
    private readonly Func<bool> _available;
    private readonly Func<NetworkMessage, Task> _send;
    private readonly Action<AiContextItem> _onContext;
    private readonly object _gate = new();

    public ViewerAiEndpoint(ISessionTimeline timeline, Func<bool> available, Func<NetworkMessage, Task> send, Action<AiContextItem> onContext)
    {
        _timeline = timeline;
        _available = available;
        _send = send;
        _onContext = onContext;
    }

    public AiConsent Consent { get; } = new();

    public void Reset()
    {
        lock (_gate) Consent.Reset();
    }

    private void Reject(MessageType type, string reason) => AiLog.Rejected(_timeline, ParticipantRole.Host, type, reason);

    private static NetworkMessage Msg(MessageType type, byte[] data) => new() { Type = type, Data = data };

    /// <summary>Applies the request locally, then sends it. False when AI is not available or the request was refused locally.</summary>
    public async Task<bool> RequestAsync(AiConsentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_available()) return false;
        byte[] data;
        try
        {
            data = new AiConsentRequestMessage
            {
                Scopes = (byte)request.Scopes, ProviderKind = (byte)request.ProviderKind, ProviderName = request.ProviderName
            }.Serialize();
        }
        catch (System.IO.InvalidDataException) { return false; }

        lock (_gate)
        {
            if (!Consent.TryRequest(request)) return false;
        }
        AiLog.Append(_timeline, SessionEventSource.Viewer, SessionEventKind.AiConsentRequested, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "AI consent requested", new Dictionary<string, string>
            {
                ["scopes"] = AiLog.ScopesText(request.Scopes),
                ["providerKind"] = request.ProviderKind.ToString(),
                ["provider"] = request.ProviderName,
            });
        try
        {
            await _send(Msg(MessageType.AiConsentRequest, data)).ConfigureAwait(false);
            return true;
        }
        catch
        {
            lock (_gate) Consent.Reset(); // never leave a pending request the host cannot have seen
            return false;
        }
    }

    /// <summary>Withdraws the request or ends copilot use: applied locally first, then the host is told.</summary>
    public async Task RevokeAsync()
    {
        bool changed;
        lock (_gate) changed = Consent.Revoke();
        if (changed) LogRevoked(ParticipantRole.Viewer);
        if (!_available()) return;
        try { await _send(Msg(MessageType.AiConsentRevoked, AiConsentRevokedMessage.Serialize())).ConfigureAwait(false); }
        catch { }
    }

    private void LogRevoked(ParticipantRole by) =>
        AiLog.Append(_timeline, by == ParticipantRole.Host ? SessionEventSource.Host : SessionEventSource.Viewer,
            SessionEventKind.AiConsentRevoked, SessionEventSeverity.Info, SessionEventSensitivity.Public,
            "AI consent revoked", new Dictionary<string, string> { ["by"] = by.ToString() });

    /// <summary>Handles one AI message from the host. Never throws for bad input.</summary>
    public void Receive(NetworkMessage msg)
    {
        try
        {
            switch (MessageDispatch.ClassifyCollaboration(msg.Type))
            {
                case CollaborationDispatchAction.AiConsentDecision:
                    ReceiveDecision(AiConsentDecisionMessage.Deserialize(msg.Data));
                    break;
                case CollaborationDispatchAction.AiConsentRevoked:
                    AiConsentRevokedMessage.Validate(msg.Data);
                    bool changed;
                    lock (_gate) changed = Consent.Revoke();
                    if (changed) LogRevoked(ParticipantRole.Host);
                    break;
                case CollaborationDispatchAction.AiContext:
                    ReceiveContext(AiContextMessage.Deserialize(msg.Data));
                    break;
                default:
                    // 110 and 114 only ever travel viewer -> host: from the host they are malformed.
                    Reject(msg.Type, "wrong direction");
                    break;
            }
        }
        catch (Exception ex) when (AiLog.IsParseFailure(ex))
        {
            Reject(msg.Type, "malformed");
        }
    }

    private void ReceiveDecision(AiConsentDecisionMessage m)
    {
        var scopes = (AiScopes)m.ScopesGranted;
        bool applied;
        lock (_gate) applied = Consent.TryDecide(m.Granted, scopes);
        if (!applied) { Reject(MessageType.AiConsentDecision, "decision does not match the open request"); return; }
        AiLog.Append(_timeline, SessionEventSource.Host, m.Granted ? SessionEventKind.AiConsentGranted : SessionEventKind.AiConsentDenied,
            SessionEventSeverity.Info, SessionEventSensitivity.Public, m.Granted ? "AI consent granted" : "AI consent denied",
            new Dictionary<string, string> { ["scopes"] = AiLog.ScopesText(scopes) });
    }

    private void ReceiveContext(AiContextMessage m)
    {
        var scope = (AiScopes)m.Scope;
        // Checked at arrival, against the viewer's own consent state: no consent for this scope means discard.
        if (!Consent.Allows(scope))
        {
            AiLog.Append(_timeline, SessionEventSource.Host, SessionEventKind.AiMessageRejected, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, "AI context discarded", new Dictionary<string, string>
                {
                    ["type"] = nameof(MessageType.AiContext),
                    ["scope"] = AiLog.ScopesText(scope),
                    ["reason"] = "no consent for this scope",
                });
            return;
        }
        try { _onContext(new AiContextItem(scope, m.Seq, m.RedactionCount, m.Text, DateTimeOffset.UtcNow)); } catch { }
    }

    /// <summary>
    /// Offers a summary to the host. False, and nothing sent, unless AI is available. Consent is not required: the text
    /// is the viewer's own and the host decides whether to open it. Only the id and size are logged.
    /// </summary>
    public async Task<bool> ShareSummaryAsync(AiSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (!_available()) return false;
        byte[] data;
        try { data = new AiSummaryOfferMessage { Id = summary.Id, Text = summary.Text ?? "" }.Serialize(); }
        catch (System.IO.InvalidDataException) { return false; }
        AiLog.Append(_timeline, SessionEventSource.Viewer, SessionEventKind.AiSummaryShared, SessionEventSeverity.Info,
            SessionEventSensitivity.Personal, "AI summary shared", new Dictionary<string, string>
            {
                ["id"] = summary.Id.ToString(),
                ["bytes"] = (data.Length - 20).ToString(CultureInfo.InvariantCulture),
            });
        try { await _send(Msg(MessageType.AiSummaryOffer, data)).ConfigureAwait(false); return true; }
        catch { return false; }
    }
}
