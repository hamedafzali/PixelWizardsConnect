using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Ai;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

internal sealed class FakeHostAiSession : IHostAiSession
{
    public AiConsent Consent { get; } = new();
    public SessionTimeline TimelineImpl { get; } = new();
    public ISessionTimeline Timeline => TimelineImpl;
    public int RevokeCalls;
    public event Func<AiConsentRequest, Task<AiScopes>>? AiConsentRequested;
    public event Action<AiSummary>? AiSummaryOffered;
    public event Action? Disconnected;

    public Task RevokeAi() { RevokeCalls++; Consent.Revoke(); return Task.CompletedTask; }

    /// <summary>Like the session: the consent is Requested first, then the handler is asked.</summary>
    public Task<AiScopes> Request(AiConsentRequest request)
    {
        Assert.True(Consent.TryRequest(request));
        var handled = AiConsentRequested!(request);
        // The model shows the window on the UI thread: let that run, as the real dispatcher would.
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        return handled;
    }

    public void Grant() { Consent.TryRequest(new AiConsentRequest(AiScopes.Timeline, AiProviderKind.Local, "m")); Consent.TryDecide(true, AiScopes.Timeline); }
    public void Offer(AiSummary s) => AiSummaryOffered?.Invoke(s);
    public void Disconnect() => Disconnected?.Invoke();
    public bool HasConsentHandler => AiConsentRequested != null;
    public void ContextSent() =>
        TimelineImpl.Append(SessionEventSource.Host, SessionEventKind.AiContextSent, SessionEventSeverity.Info, SessionEventSensitivity.Public, "sent");
}

public class HostAiViewModelTests
{
    private static readonly AiConsentRequest Req = new(AiScopes.Timeline, AiProviderKind.Cloud, "api.example.org");

    private sealed class Rig
    {
        public readonly FakeHostAiSession Session = new();
        public readonly HostAiViewModel Vm = new();
        public AiConsentDialogViewModel? Dialog;
        public TaskCompletionSource WindowClosed = new();
        public Rig(bool wireDialog = true)
        {
            if (wireDialog)
                Vm.ShowDialog = d => { Dialog = d; d.Completed += () => WindowClosed.TrySetResult(); return WindowClosed.Task; };
            Vm.Attach(Session);
        }
    }

    // ── Dialog flow ───────────────────────────────────────────────────────────

    [AvaloniaFact]
    public async Task NoDialogWiredMeansDeny()
    {
        var r = new Rig(wireDialog: false);
        Assert.Equal(AiScopes.None, await r.Session.Request(Req));
    }

    [AvaloniaFact]
    public async Task AllowWithTimelineTickedGrantsTimeline()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        Assert.NotNull(r.Dialog);
        r.Dialog!.TimelineChecked = true;
        r.Dialog.Allow();
        Assert.Equal(AiScopes.Timeline, await task);
    }

    [AvaloniaFact]
    public async Task DontAllowAndEscapeAndCloseDeny()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        r.Dialog!.TimelineChecked = true;
        r.Dialog.Deny();
        Assert.Equal(AiScopes.None, await task);
    }

    [AvaloniaFact]
    public async Task AWindowThatClosesWithoutAnAnswerDenies()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        r.Dialog!.TimelineChecked = true;
        r.WindowClosed.TrySetResult(); // closed by something other than Allow
        Assert.Equal(AiScopes.None, await task);
    }

    [AvaloniaFact]
    public async Task AWindowThatFailsToShowDenies()
    {
        var r = new Rig(wireDialog: false);
        r.Vm.ShowDialog = _ => throw new InvalidOperationException("no window");
        Assert.Equal(AiScopes.None, await r.Session.Request(Req));
    }

    [AvaloniaFact]
    public async Task DisconnectWhileTheDialogIsOpenClosesItAsADeny()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        r.Dialog!.TimelineChecked = true;
        r.Session.Disconnect();
        Assert.True(r.Dialog.IsDecided);
        Assert.Equal(AiScopes.None, await task);
    }

    [AvaloniaFact]
    public async Task ConsentChangingWhileTheDialogIsOpenClosesItAsADeny()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        r.Dialog!.TimelineChecked = true;
        r.Session.Consent.Reset(); // e.g. the viewer withdrew, or the session was reset
        Assert.True(r.Dialog.IsDecided);
        Assert.Equal(AiScopes.None, await task);
    }

    [AvaloniaFact]
    public async Task ResetWhileTheDialogIsOpenDenies()
    {
        var r = new Rig();
        var task = r.Session.Request(Req);
        r.Dialog!.TimelineChecked = true;
        r.Vm.Reset();
        Assert.Equal(AiScopes.None, await task);
    }

    // ── Indicator ─────────────────────────────────────────────────────────────

    [AvaloniaFact]
    public void IndicatorIsAbsentWhileAiIsOff()
    {
        var r = new Rig();
        Assert.False(r.Vm.IsOn);
        r.Session.Consent.TryRequest(Req); // asked but not granted yet
        Assert.False(r.Vm.IsOn);
        r.Session.Consent.TryDecide(false, AiScopes.None);
        Assert.False(r.Vm.IsOn);
    }

    [AvaloniaFact]
    public void IndicatorShowsOnlyWhileGrantedAndGoesWhenItEnds()
    {
        var r = new Rig();
        r.Session.Grant();
        Assert.True(r.Vm.IsOn);
        Assert.Equal("AI assistant is on", r.Vm.StatusText);
        Assert.Contains("redacted list", r.Vm.ScopeText);
        r.Session.Consent.Revoke();
        Assert.False(r.Vm.IsOn);
    }

    [AvaloniaFact]
    public void IndicatorGoesWhenTheSessionIsReset()
    {
        var r = new Rig();
        r.Session.Grant();
        r.Vm.Reset();
        Assert.False(r.Vm.IsOn);
    }

    [AvaloniaFact]
    public void CountsOnlyContextSendsAndRestartsPerSession()
    {
        var r = new Rig();
        r.Session.Grant();
        Assert.Equal(0, r.Vm.SendCount);
        r.Session.ContextSent();
        r.Session.ContextSent();
        r.Session.TimelineImpl.Append(SessionEventSource.Host, SessionEventKind.AiConsentGranted, SessionEventSeverity.Info, SessionEventSensitivity.Public, "x");
        Assert.Equal(2, r.Vm.SendCount);
        Assert.Equal("Sent to the AI 2 times so far", r.Vm.SendCountText);

        var next = new FakeHostAiSession();
        r.Vm.Attach(next);
        Assert.Equal(0, r.Vm.SendCount);
        r.Session.ContextSent(); // the old session no longer counts
        Assert.Equal(0, r.Vm.SendCount);
        next.ContextSent();
        Assert.Equal(1, r.Vm.SendCount);
        Assert.Equal("Sent to the AI 1 time so far", r.Vm.SendCountText);
    }

    [AvaloniaFact]
    public async Task TurnOffCallsRevokeAiAndTheIndicatorGoes()
    {
        var r = new Rig();
        r.Session.Grant();
        await r.Vm.TurnOffAsync();
        Assert.Equal(1, r.Session.RevokeCalls);
        Assert.False(r.Vm.IsOn);
    }

    [AvaloniaFact]
    public async Task TurnOffCommandCallsRevokeAi()
    {
        var r = new Rig();
        r.Session.Grant();
        await r.Vm.TurnOffCommand.Execute();
        Assert.Equal(1, r.Session.RevokeCalls);
    }

    // ── Summary notice ────────────────────────────────────────────────────────

    [AvaloniaFact]
    public void NoNoticeUntilTheHelperOffersASummary()
    {
        var r = new Rig();
        Assert.False(r.Vm.HasSummaryNotice);
        Assert.False(r.Vm.IsSummaryOpen);
        Assert.Equal("", r.Vm.SummaryText);
    }

    [AvaloniaFact]
    public void TheTextIsWithheldUntilTheHostPressesOpen()
    {
        var r = new Rig();
        r.Session.Offer(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "The printer was reinstalled."));
        Assert.True(r.Vm.HasSummaryNotice);
        Assert.Equal("Your helper shared an AI-generated summary", r.Vm.SummaryNoticeText);
        Assert.False(r.Vm.IsSummaryOpen);
        Assert.Equal("", r.Vm.SummaryText); // never auto-opened

        r.Vm.OpenSummaryCommand.Execute().Subscribe();
        Assert.True(r.Vm.IsSummaryOpen);
        Assert.Equal("The printer was reinstalled.", r.Vm.SummaryText);
        Assert.Equal("AI-generated", r.Vm.SummaryLabel);
        Assert.StartsWith("AI-generated summary:", r.Vm.SummaryAutomationName);
    }

    [AvaloniaFact]
    public void DismissDropsTheNoticeWithoutEverShowingTheText()
    {
        var r = new Rig();
        r.Session.Offer(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "secret text"));
        r.Vm.DismissSummaryCommand.Execute().Subscribe();
        Assert.False(r.Vm.HasSummaryNotice);
        Assert.False(r.Vm.IsSummaryOpen);
        Assert.Equal("", r.Vm.SummaryText);
    }

    [AvaloniaFact]
    public void ANewOfferIsClosedAgainUntilOpened()
    {
        var r = new Rig();
        r.Session.Offer(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "one"));
        r.Vm.OpenSummaryCommand.Execute().Subscribe();
        r.Session.Offer(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "two"));
        Assert.True(r.Vm.HasSummaryNotice);
        Assert.Equal("", r.Vm.SummaryText);
    }

    [AvaloniaFact]
    public void TheSummaryIsForgottenWhenTheSessionEnds()
    {
        var r = new Rig();
        r.Session.Offer(new AiSummary(Guid.NewGuid(), DateTimeOffset.UtcNow, "one"));
        r.Vm.OpenSummaryCommand.Execute().Subscribe();
        r.Vm.Reset();
        Assert.False(r.Vm.HasSummaryNotice);
        Assert.False(r.Vm.IsSummaryOpen);
        Assert.Equal("", r.Vm.SummaryText);
    }
}
