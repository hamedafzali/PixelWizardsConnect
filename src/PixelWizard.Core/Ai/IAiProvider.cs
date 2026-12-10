namespace PixelWizard.Core.Ai;

/// <summary>
/// A text-in, text-out model endpoint (ADR-002 B4), configured by the expert on the viewer. Implementations
/// live outside Core. Nothing here can express an action on any machine (ADR-002 B5): the only output is text.
/// </summary>
public interface IAiProvider
{
    AiProviderKind Kind { get; }

    /// <summary>Shown to the host in the consent prompt, e.g. "Ollama (this computer)" or "api.example.org".</summary>
    string DisplayName { get; }

    Task<AiCompletion> CompleteAsync(AiPrompt prompt, CancellationToken cancellationToken);
}

public sealed record AiPrompt(string System, string User);

public sealed record AiCompletion(string Text, string Model, int? PromptTokens, int? CompletionTokens);
