namespace PixelWizard.AI;

/// <summary>
/// Configuration for <see cref="OpenAiCompatibleProvider"/>. Nothing is on by default: there is no built-in
/// endpoint or model, so the copilot does nothing until the expert configures both.
/// </summary>
public sealed record AiProviderOptions
{
    public const int DefaultMaxResponseBytes = 256 * 1024;

    /// <summary>Absolute http or https URI, e.g. http://localhost:11434 (Ollama) or https://api.example.org.</summary>
    public required Uri BaseUrl { get; init; }

    public required string Model { get; init; }

    /// <summary>Optional. Sent only as an Authorization Bearer header, and only over https or to a loopback host.</summary>
    public string? ApiKey { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    public int MaxResponseBytes { get; init; } = DefaultMaxResponseBytes;

    public double? Temperature { get; init; }
}
