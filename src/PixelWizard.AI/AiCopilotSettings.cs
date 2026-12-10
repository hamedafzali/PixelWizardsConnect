namespace PixelWizard.AI;

/// <summary>
/// The per-user copilot settings the viewer UI persists. Off by default. This library only defines the shape;
/// storage is the UI layer's job.
/// <para>
/// The API key is never written to a plain JSON settings file. Persist only <see cref="Enabled"/>,
/// <see cref="BaseUrl"/> and <see cref="Model"/> (see <see cref="ToPersisted"/>). Take the key from the
/// <see cref="ApiKeyEnvironmentVariable"/> environment variable (see <see cref="ResolveApiKey"/>), or keep what
/// the user typed in memory for the running process only.
/// </para>
/// </summary>
public sealed record AiCopilotSettings
{
    public const string ApiKeyEnvironmentVariable = "PIXELWIZARD_AI_API_KEY";

    public bool Enabled { get; init; }
    public string? BaseUrl { get; init; }
    public string? Model { get; init; }

    /// <summary>In memory only. Never persisted.</summary>
    public string? ApiKey { get; init; }

    /// <summary>A copy that is safe to serialize: the key is removed.</summary>
    public AiCopilotSettings ToPersisted() => this with { ApiKey = null };

    /// <summary>The in-memory key if set, otherwise the environment variable, otherwise null.</summary>
    public string? ResolveApiKey(Func<string, string?>? env = null)
    {
        if (!string.IsNullOrEmpty(ApiKey)) return ApiKey;
        var v = (env ?? Environment.GetEnvironmentVariable)(ApiKeyEnvironmentVariable);
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    /// <summary>
    /// Provider options when enabled and fully configured with a valid absolute http(s) URL; otherwise null
    /// (the copilot does nothing).
    /// </summary>
    public AiProviderOptions? ToProviderOptions(Func<string, string?>? env = null)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(Model) || string.IsNullOrWhiteSpace(BaseUrl)) return null;
        if (!Uri.TryCreate(BaseUrl.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;
        return new AiProviderOptions { BaseUrl = uri, Model = Model.Trim(), ApiKey = ResolveApiKey(env) };
    }
}
