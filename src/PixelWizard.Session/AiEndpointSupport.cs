using System;
using System.Collections.Generic;
using System.IO;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;
using PixelWizard.Protocol;

namespace PixelWizard.Session;

/// <summary>Timeline logging shared by the host and viewer AI endpoints. Never writes AI context text or summary text.</summary>
internal static class AiLog
{
    public static void Append(ISessionTimeline timeline, SessionEventSource src, SessionEventKind kind,
        SessionEventSeverity sev, SessionEventSensitivity sens, string message, Dictionary<string, string>? fields = null)
    {
        try { timeline.Append(src, kind, sev, sens, message, fields); } catch { }
    }

    /// <summary>A dropped or refused AI message: a Warning with the type, sender and a fixed reason, never the payload.</summary>
    public static void Rejected(ISessionTimeline timeline, ParticipantRole sender, MessageType type, string reason) =>
        Append(timeline, sender == ParticipantRole.Host ? SessionEventSource.Host : SessionEventSource.Viewer,
            SessionEventKind.AiMessageRejected, SessionEventSeverity.Warning, SessionEventSensitivity.Public,
            "AI message rejected",
            new Dictionary<string, string> { ["type"] = type.ToString(), ["sender"] = sender.ToString(), ["reason"] = reason });

    public static string ScopesText(AiScopes s) => s.ToString();

    public static AiConsentRequest ToCore(AiConsentRequestMessage m) =>
        new((AiScopes)m.Scopes, (AiProviderKind)m.ProviderKind, m.ProviderName);

    public static bool IsParseFailure(Exception ex) => ex is InvalidDataException or EndOfStreamException;
}
