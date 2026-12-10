namespace PixelWizard.Core.Ai;

/// <summary>
/// The viewer side of ADR-002 B4: redacted context the host chose to send, plus the shared consent state.
/// Implemented by the viewer session. The copilot reads from this and nothing else.
/// </summary>
public interface IAiContextSource
{
    AiConsent Consent { get; }

    /// <summary>Raised only while consent is granted for the item's scope. Text is already redacted by the host.</summary>
    event Action<AiContextItem>? ContextReceived;
}

/// <summary>One AiContext (113) payload as received. Text is untrusted model input (prompt-injection aware).</summary>
public sealed record AiContextItem(AiScopes Scope, uint Seq, int RedactionCount, string Text, DateTimeOffset ReceivedUtc);
