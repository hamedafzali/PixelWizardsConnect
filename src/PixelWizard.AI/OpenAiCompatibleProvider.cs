using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using PixelWizard.Core.Ai;

namespace PixelWizard.AI;

/// <summary>
/// POST {BaseUrl}/v1/chat/completions against any OpenAI-compatible server (Ollama, LM Studio, llama.cpp,
/// hosted APIs). Text in, text out. Never logs prompts, answers or the key.
/// </summary>
public sealed class OpenAiCompatibleProvider : IAiProvider, IAiModelInfo, IDisposable
{
    private const int MaxDisplayName = AiConsentRequest.MaxProviderNameChars;

    private readonly AiProviderOptions _options;
    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly Uri _endpoint;

    public OpenAiCompatibleProvider(AiProviderOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.BaseUrl is null || !options.BaseUrl.IsAbsoluteUri ||
            (options.BaseUrl.Scheme != Uri.UriSchemeHttp && options.BaseUrl.Scheme != Uri.UriSchemeHttps))
            throw new AiProviderException(AiProviderFailure.Configuration, "The AI endpoint must be an absolute http or https URL.");
        if (string.IsNullOrWhiteSpace(options.Model))
            throw new AiProviderException(AiProviderFailure.Configuration, "The AI model name is required.");
        if (options.MaxResponseBytes <= 0 || options.Timeout <= TimeSpan.Zero)
            throw new AiProviderException(AiProviderFailure.Configuration, "The AI timeout and response limit must be positive.");

        var loopback = IsLoopback(options.BaseUrl);
        var hasKey = !string.IsNullOrEmpty(options.ApiKey);
        if (hasKey && options.BaseUrl.Scheme == Uri.UriSchemeHttp && !loopback)
            throw new AiProviderException(AiProviderFailure.Configuration,
                "Refusing to send an API key over plain http to a non-local host. Use https.");

        _options = options;
        Kind = loopback ? AiProviderKind.Local : AiProviderKind.Cloud;
        DisplayName = BuildDisplayName(options, loopback);
        var baseText = options.BaseUrl.GetLeftPart(UriPartial.Path).TrimEnd('/');
        _endpoint = new Uri(baseText + "/v1/chat/completions");
        _ownsClient = handler is null;
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            // The timeout is enforced per call with a linked token so it can be told apart from a caller cancel.
            Timeout = System.Threading.Timeout.InfiniteTimeSpan,
        };
    }

    public AiProviderKind Kind { get; }
    public string DisplayName { get; }
    public string Model => _options.Model;

    public static bool IsLoopback(Uri uri)
    {
        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var ip)) return IPAddress.IsLoopback(ip);
        return false;
    }

    private static string BuildDisplayName(AiProviderOptions o, bool loopback)
    {
        var raw = loopback ? $"Local model ({o.Model.Trim()})" : o.BaseUrl.Host;
        var sb = new StringBuilder();
        foreach (var c in raw) sb.Append(char.IsControl(c) ? ' ' : c);
        var s = sb.ToString().Trim();
        if (s.Length > MaxDisplayName) s = s[..MaxDisplayName].TrimEnd();
        return s.Length == 0 ? "AI model" : s;
    }

    public async Task<AiCompletion> CompleteAsync(AiPrompt prompt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        using var timeoutCts = new CancellationTokenSource(_options.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        try
        {
            return await SendAsync(prompt, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && timeoutCts.IsCancellationRequested)
        {
            throw new AiProviderException(AiProviderFailure.Timeout, "The AI endpoint did not answer in time.");
        }
    }

    private async Task<AiCompletion> SendAsync(AiPrompt prompt, CancellationToken token)
    {
        var body = new Dictionary<string, object?>
        {
            ["model"] = _options.Model,
            ["messages"] = new object[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = prompt.System },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = prompt.User },
            },
            ["stream"] = false,
        };
        if (_options.Temperature is { } t) body["temperature"] = t;

        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(_options.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // Do not forward the inner message: it can contain the URL.
            throw new AiProviderException(AiProviderFailure.Network, "Could not reach the AI endpoint.");
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
                throw new AiProviderException(AiProviderFailure.HttpStatus, $"The AI endpoint returned HTTP {status}.", status);

            var bytes = await ReadCappedAsync(response, token).ConfigureAwait(false);
            return Parse(bytes, status);
        }
    }

    private async Task<byte[]> ReadCappedAsync(HttpResponseMessage response, CancellationToken token)
    {
        var cap = _options.MaxResponseBytes;
        if (response.Content.Headers.ContentLength is { } len && len > cap)
            throw TooLarge();
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        int n;
        while ((n = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            if (ms.Length + n > cap) throw TooLarge();
            ms.Write(buffer, 0, n);
        }
        return ms.ToArray();
    }

    private static AiProviderException TooLarge() =>
        new(AiProviderFailure.ResponseTooLarge, "The AI response was larger than the allowed limit.");

    private AiCompletion Parse(byte[] bytes, int status)
    {
        try
        {
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Malformed(status);
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array ||
                choices.GetArrayLength() == 0) throw Malformed(status);
            var first = choices[0];
            string? text;
            if (first.ValueKind == JsonValueKind.Object && first.TryGetProperty("message", out var msg) &&
                msg.ValueKind == JsonValueKind.Object && msg.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
                text = content.GetString();
            else throw Malformed(status);

            if (string.IsNullOrWhiteSpace(text))
                throw new AiProviderException(AiProviderFailure.EmptyResponse, "The AI endpoint returned an empty answer.", status);

            string model = _options.Model;
            if (root.TryGetProperty("model", out var m) && m.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(m.GetString()))
                model = Clean(m.GetString()!, 100);

            int? promptTokens = null, completionTokens = null;
            if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                if (usage.TryGetProperty("prompt_tokens", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pi)) promptTokens = pi;
                if (usage.TryGetProperty("completion_tokens", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci)) completionTokens = ci;
            }
            return new AiCompletion(text, model, promptTokens, completionTokens);
        }
        catch (JsonException)
        {
            throw Malformed(status);
        }
    }

    private static string Clean(string s, int max)
    {
        var sb = new StringBuilder();
        foreach (var c in s) { if (!char.IsControl(c)) sb.Append(c); if (sb.Length >= max) break; }
        return sb.ToString();
    }

    private static AiProviderException Malformed(int status) =>
        new(AiProviderFailure.MalformedResponse, "The AI endpoint returned an unreadable answer.", status);

    public void Dispose()
    {
        if (_ownsClient) _http.Dispose();
    }
}
