using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using PixelWizard.AI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

internal sealed class FakeViewerAiSession : IViewerAiSession
{
    public AiConsent Consent { get; } = new();
    public SessionTimeline TimelineImpl { get; } = new();
    public ISessionTimeline Timeline => TimelineImpl;
    public bool IsConnected { get; set; } = true;
    public List<AiConsentRequest> Requests { get; } = new();
    public bool RequestResult { get; set; } = true;
    public int RevokeCalls;
    public List<AiSummary> Shared { get; } = new();
    public bool ShareResult { get; set; } = true;
    public event Action<AiContextItem>? ContextReceived;
    public event Action? Connected;
    public event Action? Disconnected;

    public Task<bool> RequestAiConsentAsync(AiConsentRequest request)
    {
        Requests.Add(request);
        if (!RequestResult) return Task.FromResult(false);
        Assert.True(Consent.TryRequest(request));
        return Task.FromResult(true);
    }

    public Task RevokeAiAsync()
    {
        RevokeCalls++;
        if (Consent.Revoke())
            TimelineImpl.Append(SessionEventSource.Viewer, SessionEventKind.AiConsentRevoked, SessionEventSeverity.Info,
                SessionEventSensitivity.Public, "AI consent revoked", new Dictionary<string, string> { ["by"] = "Viewer" });
        return Task.CompletedTask;
    }

    public Task<bool> ShareAiSummaryAsync(AiSummary summary)
    {
        if (!IsConnected) return Task.FromResult(false);
        Shared.Add(summary);
        return Task.FromResult(ShareResult);
    }

    public void Connect() { IsConnected = true; Connected?.Invoke(); }
    public void HostGrants(AiScopes scopes = AiScopes.Timeline) => Consent.TryDecide(true, scopes);
    public void HostDenies() => Consent.TryDecide(false, AiScopes.None);
    public void HostRevokes()
    {
        if (Consent.Revoke())
            TimelineImpl.Append(SessionEventSource.Host, SessionEventKind.AiConsentRevoked, SessionEventSeverity.Info,
                SessionEventSensitivity.Public, "AI consent revoked", new Dictionary<string, string> { ["by"] = "Host" });
    }
    public void Context(string text) => ContextReceived?.Invoke(new AiContextItem(AiScopes.Timeline, 1, 0, text, DateTimeOffset.UtcNow));
    public void SessionEnds()
    {
        IsConnected = false;
        Consent.Reset();
        Disconnected?.Invoke();
    }
}

internal sealed class FakeAiProvider : IAiProvider
{
    public AiProviderKind Kind { get; init; } = AiProviderKind.Local;
    public string DisplayName => "fake";
    public int Calls;
    public Func<CancellationToken, Task<AiCompletion>>? Handler;
    public string Answer = "[{\"title\":\"Restart the spooler\",\"body\":\"It often clears a stuck queue.\",\"command\":\"net stop spooler\"}]";

    public Task<AiCompletion> CompleteAsync(AiPrompt prompt, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return Handler != null ? Handler(ct) : Task.FromResult(new AiCompletion(Answer, "m", null, null));
    }
}

public class CopilotPanelViewModelTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "pw-copilot-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<string> _clipboard = new();
    private readonly List<AiProviderOptions> _built = new();
    private readonly FakeAiProvider _provider = new();
    private readonly Dictionary<string, string> _env = new();

    public void Dispose() { try { File.Delete(_file); } catch { } }

    private (CopilotPanelViewModel Vm, FakeViewerAiSession Session) Make(bool connected = true)
    {
        var settings = AppSettings.Load(_file);
        var vm = new CopilotPanelViewModel(settings, _clipboard.Add,
            n => _env.TryGetValue(n, out var v) ? v : null,
            o => { _built.Add(o); return _provider; });
        var s = new FakeViewerAiSession { IsConnected = connected };
        vm.Attach(s);
        return (vm, s);
    }

    private async Task<(CopilotPanelViewModel Vm, FakeViewerAiSession Session)> Allowed()
    {
        var (vm, s) = Make();
        vm.Model = "model-a";
        await vm.EnableAsync();
        s.HostGrants();
        return (vm, s);
    }

    // ── Off by default, and nothing is sent before Enable ─────────────────────

    [AvaloniaFact]
    public void IsOffByDefaultAndSendsNothing()
    {
        var (vm, s) = Make();
        Assert.Equal(CopilotConsentKind.Off, vm.ConsentState.Kind);
        Assert.Equal("Off", vm.ConsentText);
        Assert.Empty(s.Requests);
        Assert.Empty(_built);
        Assert.False(vm.HasProvider);
        Assert.False(vm.CanAsk);
        Assert.False(vm.CanTurnOff);
        Assert.Equal(0, _provider.Calls);
        Assert.Equal("http://127.0.0.1:11434", vm.Endpoint);
    }

    [AvaloniaFact]
    public async Task EnableSendsExactlyOneRequestAndNothingElse()
    {
        var (vm, s) = Make();
        vm.Model = "model-a";
        await vm.EnableAsync();

        var req = Assert.Single(s.Requests);
        Assert.Equal(AiScopes.Timeline, req.Scopes);
        Assert.Equal(AiProviderKind.Local, req.ProviderKind);
        Assert.Equal("model-a on this computer", req.ProviderName);
        Assert.True(req.IsValid);
        Assert.Equal(0, _provider.Calls); // no model call before the other person allows
        Assert.Equal(CopilotConsentKind.Waiting, vm.ConsentState.Kind);
        Assert.Equal("Waiting for the other person's permission", vm.ConsentText);
        Assert.False(vm.CanAsk); // waiting is not allowed

        await vm.EnableAsync(); // a second press while waiting does nothing
        Assert.Single(s.Requests);
    }

    [AvaloniaFact]
    public async Task EnableCommandIsDisabledWhenNotConnected()
    {
        var (vm, s) = Make(connected: false);
        vm.Model = "m";
        Assert.False(vm.CanEnable);
        await vm.EnableAsync();
        Assert.Empty(s.Requests);
    }

    [AvaloniaFact]
    public async Task ACloudEndpointIsAskedAsCloudWithTheHostName()
    {
        var (vm, s) = Make();
        vm.Endpoint = "https://api.example.org/v1";
        vm.Model = "big";
        await vm.EnableAsync();
        var req = Assert.Single(s.Requests);
        Assert.Equal(AiProviderKind.Cloud, req.ProviderKind);
        Assert.Equal("api.example.org", req.ProviderName);
        Assert.Equal("https://api.example.org/", _built[0].BaseUrl.ToString()); // a pasted /v1 is not doubled
        Assert.Contains("In the cloud: api.example.org", vm.ProviderLine);
    }

    [AvaloniaFact]
    public async Task ALongModelNameStaysWithinTheLimit()
    {
        var (vm, s) = Make();
        vm.Model = new string('x', 200);
        await vm.EnableAsync();
        var req = Assert.Single(s.Requests);
        Assert.True(req.IsValid);
        Assert.EndsWith(" on this computer", req.ProviderName);
        Assert.True(req.ProviderName.Length <= AiConsentRequest.MaxProviderNameChars);
    }

    [AvaloniaFact]
    public async Task BadSettingsSayWhyAndSendNothing()
    {
        var (vm, s) = Make();
        await vm.EnableAsync(); // no model
        Assert.True(vm.HasMessage);
        vm.Model = "m";
        vm.Endpoint = "not a url";
        await vm.EnableAsync();
        Assert.Contains("http", vm.Message);
        vm.Endpoint = "ftp://example.org";
        await vm.EnableAsync();
        Assert.Empty(s.Requests);
    }

    [AvaloniaFact]
    public async Task TheKeyComesOnlyFromTheNamedEnvironmentVariableAndIsNeverStored()
    {
        var (vm, s) = Make();
        vm.Endpoint = "https://api.example.org";
        vm.Model = "m";
        vm.KeyEnvName = "PW_TEST_KEY";
        await vm.EnableAsync();
        Assert.Contains("PW_TEST_KEY", vm.Message);
        Assert.Empty(s.Requests); // an unset variable: nothing was asked

        _env["PW_TEST_KEY"] = "s3cr3t-value";
        await vm.EnableAsync();
        Assert.Single(s.Requests);
        Assert.Equal("s3cr3t-value", _built[^1].ApiKey);

        Assert.False(File.Exists(_file) && File.ReadAllText(_file).Contains("s3cr3t-value"));
        Assert.DoesNotContain("s3cr3t-value", vm.Message + vm.ProviderLine + vm.ConsentText);
        Assert.DoesNotContain(s.TimelineImpl.Snapshot(), e => e.Message.Contains("s3cr3t-value"));
    }

    [AvaloniaFact]
    public async Task EndpointAndModelAreRemembered()
    {
        var (vm, _) = Make();
        vm.Endpoint = "http://localhost:1234";
        vm.Model = "model-b";
        await vm.EnableAsync();
        var again = AppSettings.Load(_file);
        Assert.Equal("http://localhost:1234", again.AiEndpoint);
        Assert.Equal("model-b", again.AiModel);
    }

    [AvaloniaFact]
    public async Task AnUnavailableConnectionIsSaidInPlainWords()
    {
        var (vm, s) = Make();
        s.RequestResult = false;
        vm.Model = "m";
        await vm.EnableAsync();
        Assert.Single(s.Requests);
        Assert.Contains("could not be asked", vm.Message);
        Assert.False(vm.HasProvider);
        Assert.Equal(CopilotConsentKind.Off, vm.ConsentState.Kind);
    }

    // ── State line ────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task AllowedShowsTheScopeAndTheProvider()
    {
        var (vm, _) = await Allowed();
        Assert.Equal(CopilotConsentKind.Allowed, vm.ConsentState.Kind);
        Assert.StartsWith("Allowed: ", vm.ConsentText);
        Assert.Equal("On this computer (local): model-a on this computer", vm.ProviderLine);
        Assert.True(vm.CanAsk);
        Assert.False(vm.CanEditSettings);
    }

    [AvaloniaFact]
    public async Task DeclinedStopsAndAllowsTryingAgain()
    {
        var (vm, s) = Make();
        vm.Model = "m";
        await vm.EnableAsync();
        s.HostDenies();
        Assert.Equal("Declined", vm.ConsentText);
        Assert.False(vm.CanAsk);
        Assert.True(vm.CanEnable);
    }

    [AvaloniaFact]
    public async Task TheOtherPersonTurningItOffIsSaidAndKeepsShownItems()
    {
        var (vm, s) = await Allowed();
        s.Context("printer queue stuck");
        await vm.SuggestAsync();
        Assert.Single(vm.Items);

        s.HostRevokes();
        Assert.Equal("Turned off by the other person", vm.ConsentText);
        Assert.False(vm.CanAsk);
        Assert.Single(vm.Items); // what was shown stays
    }

    [AvaloniaFact]
    public async Task TurnOffByTheExpertCallsRevokeAndSaysSo()
    {
        var (vm, s) = await Allowed();
        await vm.TurnOffCommand.Execute();
        Assert.Equal(1, s.RevokeCalls);
        Assert.Equal("Turned off by you", vm.ConsentText);
    }

    [AvaloniaFact]
    public async Task CancellingARequestWhileWaitingWorks()
    {
        var (vm, s) = Make();
        vm.Model = "m";
        await vm.EnableAsync();
        Assert.True(vm.CanTurnOff);
        await vm.TurnOffAsync();
        Assert.Equal(1, s.RevokeCalls);
    }

    // ── Asking ────────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task SuggestionsAreLabelledAiGeneratedAndReadOnly()
    {
        var (vm, s) = await Allowed();
        s.Context("printer queue stuck");
        await vm.SuggestCommand.Execute();
        var item = Assert.Single(vm.Items);
        Assert.Equal("AI-generated", item.Label);
        Assert.StartsWith("AI-generated suggestion: ", item.AutomationName);
        Assert.Equal("net stop spooler", item.CommandText);
        Assert.True(item.HasCommandText);
        Assert.False(item.IsSummary);
        Assert.False(item.CanShare);
        Assert.Equal(1, _provider.Calls);
    }

    [AvaloniaFact]
    public async Task NothingToSendIsAPlainHintNotAnError()
    {
        var (vm, _) = await Allowed();
        await vm.SuggestAsync();
        Assert.Contains("nothing to look at", vm.Message);
        Assert.Equal(0, _provider.Calls);
        Assert.False(vm.HasRetry);
    }

    [AvaloniaFact]
    public async Task AFailedCallGivesAPlainCauseAndRetryAndLeavesTheSessionAlone()
    {
        var (vm, s) = await Allowed();
        s.Context("something");
        _provider.Handler = _ => throw new InvalidOperationException("boom");
        await vm.SuggestAsync();
        Assert.Contains("could not answer", vm.Message);
        Assert.DoesNotContain("boom", vm.Message);
        Assert.True(vm.HasRetry);
        Assert.True(vm.IsAllowed);
        Assert.True(s.IsConnected);
        Assert.Equal(0, s.RevokeCalls);

        _provider.Handler = null;
        await vm.RetryCommand.Execute();
        Assert.Single(vm.Items);
        Assert.Equal("", vm.Message);
        Assert.False(vm.HasRetry);
    }

    [AvaloniaFact]
    public async Task ATimeoutIsSaidAsATimeout()
    {
        var (vm, s) = await Allowed();
        s.Context("something");
        _provider.Handler = _ => throw new AiProviderException(AiProviderFailure.Timeout, "t");
        await vm.SuggestAsync();
        Assert.Contains("too long", vm.Message);
        Assert.True(vm.HasRetry);
    }

    [AvaloniaFact]
    public async Task TheLiveCallIsShownAndCanBeCancelled()
    {
        var (vm, s) = await Allowed();
        s.Context("something");
        var started = new TaskCompletionSource();
        _provider.Handler = async ct => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return null!; };
        var run = vm.SuggestAsync();
        await started.Task;
        Assert.True(vm.IsBusy);
        Assert.Contains("Asking the AI", vm.BusyText);
        Assert.False(vm.CanAsk);

        vm.CancelCommand.Execute().Subscribe();
        await run;
        Assert.False(vm.IsBusy);
        Assert.Equal("Stopped.", vm.Message);
        Assert.Empty(vm.Items);
        Assert.False(vm.HasRetry);
    }

    [AvaloniaFact]
    public async Task RevokingDuringACallStopsItAndDiscardsTheAnswer()
    {
        var (vm, s) = await Allowed();
        s.Context("something");
        var started = new TaskCompletionSource();
        _provider.Handler = async ct => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return null!; };
        var run = vm.SuggestAsync();
        await started.Task;
        s.HostRevokes();
        await run;
        Assert.Empty(vm.Items);
        Assert.Equal("Turned off by the other person", vm.ConsentText);
    }

    // ── Copy: this computer only ──────────────────────────────────────────────

    [AvaloniaFact]
    public async Task CopyUsesOnlyTheLocalClipboardCallback()
    {
        var (vm, s) = await Allowed();
        s.Context("something");
        await vm.SuggestAsync();
        var item = vm.Items[0];
        await vm.CopyCommand.Execute(item);
        Assert.Equal(new[] { "net stop spooler" }, _clipboard);
        // Nothing went to the other computer: no request, no revoke, no share.
        Assert.Single(s.Requests);
        Assert.Empty(s.Shared);
        Assert.Equal(0, s.RevokeCalls);
    }

    [Fact]
    public void ThePanelAndItsItemsHoldNoChatInputOrClipboardSyncTypes()
    {
        var banned = new[] { typeof(ChatViewModel), typeof(ChatLink), typeof(ViewerViewModel), typeof(PixelWizard.Session.ViewerSession) };
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (var t in new[] { typeof(CopilotPanelViewModel), typeof(CopilotItemViewModel), typeof(IViewerAiSession) })
        {
            var used = new List<Type>();
            foreach (var f in t.GetFields(flags)) used.Add(f.FieldType);
            foreach (var p in t.GetProperties(flags)) used.Add(p.PropertyType);
            foreach (var m in t.GetMethods(flags)) { used.Add(m.ReturnType); used.AddRange(m.GetParameters().Select(x => x.ParameterType)); }
            foreach (var c in t.GetConstructors(flags)) used.AddRange(c.GetParameters().Select(x => x.ParameterType));
            Assert.DoesNotContain(used, u => banned.Contains(u));
        }
        // The one clipboard door is a plain local-copy callback.
        var ctor = typeof(CopilotPanelViewModel).GetConstructors()[0].GetParameters();
        Assert.Contains(ctor, p => p.ParameterType == typeof(Action<string>));
    }

    // ── Summary: share and save ───────────────────────────────────────────────

    private async Task<CopilotItemViewModel> OneSummary(CopilotPanelViewModel vm, FakeViewerAiSession s)
    {
        s.Context("the printer was reinstalled");
        _provider.Answer = "The printer was reinstalled and now works.";
        await vm.SummarizeCommand.Execute();
        return Assert.Single(vm.Items);
    }

    [AvaloniaFact]
    public async Task ASummaryCanBeSharedOnlyByPressingShareWhileConnected()
    {
        var (vm, s) = await Allowed();
        var item = await OneSummary(vm, s);
        Assert.True(item.IsSummary);
        Assert.StartsWith("AI-generated summary: ", item.AutomationName);
        Assert.Empty(s.Shared); // never automatic
        Assert.True(item.CanShare);

        await vm.ShareCommand.Execute(item);
        Assert.Single(s.Shared);
        Assert.Equal(item.Summary, s.Shared[0]);
    }

    [AvaloniaFact]
    public async Task ShareIsDisabledWhenNotConnected()
    {
        var (vm, s) = await Allowed();
        var item = await OneSummary(vm, s);
        s.IsConnected = false;
        vm.Refresh();
        Assert.False(item.CanShare);

        await vm.ShareCommand.Execute(item);
        Assert.Empty(s.Shared);
        Assert.Equal("Only possible while connected", item.ShareStatus);
    }

    [AvaloniaFact]
    public async Task ASuggestionCannotBeShared()
    {
        var (vm, s) = await Allowed();
        s.Context("x");
        await vm.SuggestAsync();
        await vm.ShareCommand.Execute(vm.Items[0]);
        Assert.Empty(s.Shared);
    }

    [AvaloniaFact]
    public async Task APostSessionSummaryWorksIsLocalAndCanBeSaved()
    {
        var (vm, s) = await Allowed();
        s.Context("the printer was reinstalled");
        s.SessionEnds();
        Assert.Equal(CopilotConsentKind.SessionEnded, vm.ConsentState.Kind);
        Assert.False(vm.CanAsk);
        Assert.True(vm.CanSummarize); // a summary still works from what was allowed

        _provider.Answer = "The printer was reinstalled.";
        await vm.SummarizeCommand.Execute();
        var item = Assert.Single(vm.Items);
        Assert.False(item.CanShare);
        Assert.True(vm.HasPostSession);

        await vm.ShareCommand.Execute(item);
        Assert.Empty(s.Shared);

        string? saved = null;
        vm.SaveFileCallback = (name, text) => { saved = text; return Task.FromResult(true); };
        await vm.SaveCommand.Execute(item);
        Assert.NotNull(saved);
        Assert.Contains("AI-generated", saved);
        Assert.Contains("The printer was reinstalled.", saved);
        Assert.Equal("Saved to a file on this computer.", item.SaveStatus);
    }

    [AvaloniaFact]
    public async Task ANewSessionDropsTheOldAnswersAndService()
    {
        var (vm, s) = await Allowed();
        s.Context("x");
        await vm.SuggestAsync();
        Assert.Single(vm.Items);
        vm.Attach(new FakeViewerAiSession());
        Assert.Empty(vm.Items);
        Assert.False(vm.HasProvider);
        Assert.Equal("Off", vm.ConsentText);
    }

    [AvaloniaFact]
    public void TheFooterIsTheRequiredSentence()
    {
        var (vm, _) = Make();
        Assert.Equal("Suggestions can be wrong. Check before you act.", vm.Footer);
    }
}
