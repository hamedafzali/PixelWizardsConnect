using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Ai;

namespace PixelWizard.AvaloniaClient.ViewModels;

public enum CopilotConsentKind
{
    /// <summary>Nothing asked, nothing allowed.</summary>
    Off,
    /// <summary>The request is with the other person.</summary>
    Waiting,
    Allowed,
    Declined,
    /// <summary>The other person turned it off.</summary>
    TurnedOffByOther,
    /// <summary>This expert turned it off.</summary>
    TurnedOffByYou,
    /// <summary>The session ended while it was on or asked for.</summary>
    SessionEnded,
}

/// <summary>The consent line at the top of the copilot panel: a kind for the logic and the exact words for the screen.</summary>
public sealed record CopilotConsentState(CopilotConsentKind Kind, string Text);

/// <summary>Maps the shared <see cref="AiConsentSnapshot"/> to the five states of DESIGN-SYSTEM 6b.6 (plus the session ending).</summary>
public static class CopilotConsentStateMapper
{
    public const string RevokedByHost = "Host";
    public const string RevokedByViewer = "Viewer";

    /// <param name="snapshot">The consent as it is now.</param>
    /// <param name="revokedBy">The "by" field of the latest AiConsentRevoked timeline event ("Host" or "Viewer"), or null if unknown.</param>
    public static CopilotConsentState Map(AiConsentSnapshot snapshot, string? revokedBy)
    {
        switch (snapshot.Phase)
        {
            case AiConsentPhase.Requested:
                return new(CopilotConsentKind.Waiting, "Waiting for the other person's permission");
            case AiConsentPhase.Granted:
                return new(CopilotConsentKind.Allowed, "Allowed: " + AiWording.GrantedScopes(snapshot.GrantedScopes));
        }

        return snapshot.EndReason switch
        {
            AiConsentEndReason.Denied => new(CopilotConsentKind.Declined, "Declined"),
            AiConsentEndReason.Revoked when string.Equals(revokedBy, RevokedByViewer, StringComparison.OrdinalIgnoreCase)
                => new(CopilotConsentKind.TurnedOffByYou, "Turned off by you"),
            AiConsentEndReason.Revoked when string.Equals(revokedBy, RevokedByHost, StringComparison.OrdinalIgnoreCase)
                => new(CopilotConsentKind.TurnedOffByOther, "Turned off by the other person"),
            // Revoked without a known side: say only what is known.
            AiConsentEndReason.Revoked => new(CopilotConsentKind.TurnedOffByOther, "Turned off"),
            AiConsentEndReason.SessionEnded => new(CopilotConsentKind.SessionEnded, "Off: the session ended"),
            _ => new(CopilotConsentKind.Off, "Off"),
        };
    }
}
