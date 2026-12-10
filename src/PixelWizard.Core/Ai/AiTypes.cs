namespace PixelWizard.Core.Ai;

/// <summary>What the host may let an AI see (ADR-002 B4). Raw pixels are not a scope and never will be in Phase 6.</summary>
[Flags]
public enum AiScopes : byte
{
    None = 0,
    /// <summary>The host's redacted session timeline.</summary>
    Timeline = 1,
    /// <summary>On-screen text extracted and redacted on the host. On the wire, but never granted in Phase 6.</summary>
    ScreenText = 2,
}

/// <summary>Where AI text goes; shown to the host in the AI consent prompt.</summary>
public enum AiProviderKind : byte
{
    Local = 1,
    Cloud = 2,
}

/// <summary>A viewer's request for AI consent. <see cref="ProviderName"/> is untrusted display text on the host.</summary>
public sealed record AiConsentRequest(AiScopes Scopes, AiProviderKind ProviderKind, string ProviderName)
{
    public const AiScopes KnownScopes = AiScopes.Timeline | AiScopes.ScreenText;
    public const int MaxProviderNameChars = 64;

    /// <summary>At least one known scope, a known kind, and a non-empty, single-line, bounded name.</summary>
    public bool IsValid =>
        Scopes != AiScopes.None && (Scopes & ~KnownScopes) == 0 &&
        (ProviderKind == AiProviderKind.Local || ProviderKind == AiProviderKind.Cloud) &&
        !string.IsNullOrWhiteSpace(ProviderName) && ProviderName.Length <= MaxProviderNameChars &&
        !ProviderName.Any(char.IsControl);
}

public enum AiConsentPhase { Off, Requested, Granted }

/// <summary>Why the most recent transition left Requested or Granted. Lets the copilot tell a revoke (forget
/// everything now) from a session end (a post-session summary may still use what was granted).</summary>
public enum AiConsentEndReason { None, Denied, Revoked, Superseded, SessionEnded }

/// <summary>An immutable view of <see cref="AiConsent"/>. <see cref="Generation"/> changes on every transition.
/// <see cref="EndReason"/> is set on a transition out of Requested/Granted and None otherwise.</summary>
public sealed record AiConsentSnapshot(AiConsentPhase Phase, AiConsentRequest? Request, AiScopes GrantedScopes, long Generation,
    AiConsentEndReason EndReason = AiConsentEndReason.None, AiConsentPhase PreviousPhase = AiConsentPhase.Off);
