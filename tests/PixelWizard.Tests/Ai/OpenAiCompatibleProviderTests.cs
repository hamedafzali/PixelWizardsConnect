using System.Net;
using System.Text;
using System.Text.Json;
using PixelWizard.AI;
using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.Tests.Ai;

public class OpenAiCompatibleProviderTests
{
    internal sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> Respond { get; set; } =
            (_, _) => Task.FromResult(Json(HttpStatusCode.OK, OkBody("hi")));
        public HttpRequestMessage? Last { get; private set; }
        public string? LastBody { get; private set; }
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Last = request;
            LastBody = request.Content == null ? null : await request.Content.ReadAsStringAsync(ct);
            return await Respond(request, ct);
        }
    }

    internal static string OkBody(string content) =>
        JsonSerializer.Serialize(new
        {
            model = "m1",
            choices = new[] { new { message = new { role = "assistant", content } } },
            usage = new { prompt_tokens = 11, completion_tokens = 7 },
        });

    internal static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static OpenAiCompatibleProvider Make(string url, FakeHandler h, string? key = null, int max = 256 * 1024, TimeSpan? timeout = null) =>
        new(new AiProviderOptions
        {
            BaseUrl = new Uri(url), Model = "llama3", ApiKey = key, MaxResponseBytes = max,
            Timeout = timeout ?? TimeSpan.FromSeconds(30), Temperature = 0.2,
        }, h);

    [Fact]
    public async Task RequestShape_PostsChatCompletionsWithModelAndMessages()
    {
        var h = new FakeHandler();
        var p = Make("http://localhost:11434", h);
        var r = await p.CompleteAsync(new AiPrompt("sys", "usr"), default);

        Assert.Equal(HttpMethod.Post, h.Last!.Method);
        Assert.Equal("http://localhost:11434/v1/chat/completions", h.Last.RequestUri!.ToString());
        Assert.Null(h.Last.Headers.Authorization);
        using var doc = JsonDocument.Parse(h.LastBody!);
        var root = doc.RootElement;
        Assert.Equal("llama3", root.GetProperty("model").GetString());
        Assert.False(root.GetProperty("stream").GetBoolean());
        var msgs = root.GetProperty("messages");
        Assert.Equal("system", msgs[0].GetProperty("role").GetString());
        Assert.Equal("sys", msgs[0].GetProperty("content").GetString());
        Assert.Equal("user", msgs[1].GetProperty("role").GetString());
        Assert.Equal("usr", msgs[1].GetProperty("content").GetString());
        Assert.Equal("hi", r.Text);
        Assert.Equal("m1", r.Model);
        Assert.Equal(11, r.PromptTokens);
        Assert.Equal(7, r.CompletionTokens);
    }

    [Fact]
    public async Task BaseUrlWithPathAndTrailingSlash_IsJoined()
    {
        var h = new FakeHandler();
        await Make("https://api.example.org/openai/", h).CompleteAsync(new AiPrompt("s", "u"), default);
        Assert.Equal("https://api.example.org/openai/v1/chat/completions", h.Last!.RequestUri!.ToString());
    }

    [Fact]
    public async Task ApiKey_IsSentAsBearerOverHttps()
    {
        var h = new FakeHandler();
        await Make("https://api.example.org", h, key: "sk-secret").CompleteAsync(new AiPrompt("s", "u"), default);
        Assert.Equal("Bearer", h.Last!.Headers.Authorization!.Scheme);
        Assert.Equal("sk-secret", h.Last.Headers.Authorization.Parameter);
        Assert.DoesNotContain("sk-secret", h.LastBody);
    }

    [Fact]
    public async Task ApiKey_IsAllowedOverHttpToLoopback()
    {
        var h = new FakeHandler();
        await Make("http://127.0.0.1:1234", h, key: "k").CompleteAsync(new AiPrompt("s", "u"), default);
        Assert.Equal("k", h.Last!.Headers.Authorization!.Parameter);
    }

    [Theory]
    [InlineData("http://api.example.org")]
    [InlineData("http://192.168.1.20:11434")]
    public void ApiKey_OverPlainHttpToNonLoopback_IsRefused(string url)
    {
        var ex = Assert.Throws<AiProviderException>(() => Make(url, new FakeHandler(), key: "sk-secret"));
        Assert.Equal(AiProviderFailure.Configuration, ex.Failure);
        Assert.DoesNotContain("sk-secret", ex.Message);
    }

    [Fact]
    public void PlainHttpNonLoopback_WithoutKey_IsAllowedAsCloud()
    {
        var p = Make("http://192.168.1.20:11434", new FakeHandler());
        Assert.Equal(AiProviderKind.Cloud, p.Kind);
    }

    [Theory]
    [InlineData("http://localhost:11434", AiProviderKind.Local)]
    [InlineData("http://LOCALHOST:11434", AiProviderKind.Local)]
    [InlineData("http://127.0.0.1:1", AiProviderKind.Local)]
    [InlineData("http://127.5.6.7:1", AiProviderKind.Local)]
    [InlineData("http://[::1]:8080", AiProviderKind.Local)]
    [InlineData("http://192.168.0.5:1", AiProviderKind.Cloud)]
    [InlineData("http://10.0.0.1:1", AiProviderKind.Cloud)]
    [InlineData("https://api.openai.com", AiProviderKind.Cloud)]
    [InlineData("http://localhost.evil.example", AiProviderKind.Cloud)]
    public void Kind_Classification(string url, AiProviderKind expected)
    {
        Assert.Equal(expected, Make(url, new FakeHandler()).Kind);
    }

    [Fact]
    public void DisplayName_LocalAndCloud_AreValidForConsentRequest()
    {
        var local = Make("http://localhost:11434", new FakeHandler());
        Assert.Equal("Local model (llama3)", local.DisplayName);
        var cloud = Make("https://api.example.org/x", new FakeHandler());
        Assert.Equal("api.example.org", cloud.DisplayName);
        Assert.True(new AiConsentRequest(AiScopes.Timeline, local.Kind, local.DisplayName).IsValid);
        Assert.True(new AiConsentRequest(AiScopes.Timeline, cloud.Kind, cloud.DisplayName).IsValid);
    }

    [Fact]
    public void DisplayName_IsBoundedAndSingleLine()
    {
        var p = new OpenAiCompatibleProvider(new AiProviderOptions
        {
            BaseUrl = new Uri("http://localhost:1"), Model = "a\nb" + new string('x', 200),
        }, new FakeHandler());
        Assert.True(p.DisplayName.Length <= 64);
        Assert.DoesNotContain('\n', p.DisplayName);
        Assert.True(new AiConsentRequest(AiScopes.Timeline, p.Kind, p.DisplayName).IsValid);
    }

    [Fact]
    public void InvalidConfiguration_IsRejected()
    {
        Assert.Throws<AiProviderException>(() => new OpenAiCompatibleProvider(
            new AiProviderOptions { BaseUrl = new Uri("http://localhost"), Model = "  " }));
        Assert.Throws<AiProviderException>(() => new OpenAiCompatibleProvider(
            new AiProviderOptions { BaseUrl = new Uri("ftp://localhost"), Model = "m" }));
    }

    [Fact]
    public async Task ResponseCap_AbortsLargeBody()
    {
        var h = new FakeHandler
        {
            Respond = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, OkBody(new string('a', 5000)))),
        };
        var p = Make("http://localhost:1", h, max: 1000);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.ResponseTooLarge, ex.Failure);
    }

    [Fact]
    public async Task ResponseCap_AppliesToChunkedBodyWithoutContentLength()
    {
        var h = new FakeHandler
        {
            Respond = (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new EndlessStream()),
            }),
        };
        var p = Make("http://localhost:1", h, max: 4096);
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.ResponseTooLarge, ex.Failure);
    }

    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) { Array.Fill(buffer, (byte)'a', offset, count); return count; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { buffer.Span.Fill((byte)'a'); return new(buffer.Length); }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{\"message\":{}}]}")]
    [InlineData("{\"choices\":[{\"message\":{\"content\":5}}]}")]
    public async Task MalformedBody_IsTypedError(string body)
    {
        var h = new FakeHandler { Respond = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, body)) };
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => Make("http://localhost:1", h).CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.MalformedResponse, ex.Failure);
    }

    [Fact]
    public async Task EmptyContent_IsTypedError()
    {
        var h = new FakeHandler { Respond = (_, _) => Task.FromResult(Json(HttpStatusCode.OK, OkBody("   "))) };
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => Make("http://localhost:1", h).CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.EmptyResponse, ex.Failure);
    }

    [Fact]
    public async Task NonSuccessStatus_DoesNotLeakKeyOrBody()
    {
        var h = new FakeHandler
        {
            Respond = (r, _) => Task.FromResult(Json(HttpStatusCode.Unauthorized,
                "{\"error\":\"bad key " + r.Headers.Authorization!.Parameter + "\"}")),
        };
        var p = Make("https://api.example.org", h, key: "sk-secret-123");
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.HttpStatus, ex.Failure);
        Assert.Equal(401, ex.HttpStatus);
        Assert.DoesNotContain("sk-secret-123", ex.Message);
        Assert.DoesNotContain("sk-secret-123", ex.ToString());
    }

    [Fact]
    public async Task NetworkError_IsTypedAndDoesNotLeakKeyFromInnerMessage()
    {
        var h = new FakeHandler
        {
            Respond = (_, _) => throw new HttpRequestException("failed https://x/?key=sk-secret-123"),
        };
        var p = Make("https://api.example.org", h, key: "sk-secret-123");
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.Network, ex.Failure);
        Assert.DoesNotContain("sk-secret-123", ex.ToString());
    }

    [Fact]
    public async Task Timeout_IsTypedAndCallerCancelIsNot()
    {
        var h = new FakeHandler { Respond = async (_, ct) => { await Task.Delay(Timeout.Infinite, ct); return null!; } };
        var p = Make("http://localhost:1", h, timeout: TimeSpan.FromMilliseconds(50));
        var ex = await Assert.ThrowsAsync<AiProviderException>(() => p.CompleteAsync(new AiPrompt("s", "u"), default));
        Assert.Equal(AiProviderFailure.Timeout, ex.Failure);

        using var cts = new CancellationTokenSource();
        var p2 = Make("http://localhost:1", h);
        var t = p2.CompleteAsync(new AiPrompt("s", "u"), cts.Token);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t);
    }

    [Fact]
    public void Settings_OffByDefault_AndKeyIsNeverPersisted()
    {
        var s = new AiCopilotSettings();
        Assert.False(s.Enabled);
        Assert.Null(s.ToProviderOptions());

        var on = new AiCopilotSettings { Enabled = true, BaseUrl = "http://localhost:11434", Model = "m", ApiKey = "k" };
        Assert.Null(on.ToPersisted().ApiKey);
        Assert.DoesNotContain("\"k\"", JsonSerializer.Serialize(on.ToPersisted()));
        Assert.Equal("k", on.ToProviderOptions()!.ApiKey);

        var envOnly = new AiCopilotSettings { Enabled = true, BaseUrl = "https://x.example", Model = "m" };
        Assert.Equal("fromenv", envOnly.ToProviderOptions(n => n == AiCopilotSettings.ApiKeyEnvironmentVariable ? "fromenv" : null)!.ApiKey);
        Assert.Null(new AiCopilotSettings { Enabled = true, BaseUrl = "nonsense", Model = "m" }.ToProviderOptions());
    }
}
