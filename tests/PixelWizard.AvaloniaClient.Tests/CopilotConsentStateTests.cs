using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class CopilotConsentStateTests
{
    private static readonly AiConsentRequest Req = new(AiScopes.Timeline, AiProviderKind.Local, "m on this computer");

    private static CopilotConsentState Map(AiConsent c, string? by = null) => CopilotConsentStateMapper.Map(c.Snapshot, by);

    [Fact]
    public void FreshConsentIsOff()
    {
        var s = Map(new AiConsent());
        Assert.Equal(CopilotConsentKind.Off, s.Kind);
        Assert.Equal("Off", s.Text);
    }

    [Fact]
    public void RequestedIsWaiting()
    {
        var c = new AiConsent();
        c.TryRequest(Req);
        var s = Map(c);
        Assert.Equal(CopilotConsentKind.Waiting, s.Kind);
        Assert.Equal("Waiting for the other person's permission", s.Text);
    }

    [Fact]
    public void GrantedShowsThePlainScopeSentence()
    {
        var c = new AiConsent();
        c.TryRequest(Req);
        c.TryDecide(true, AiScopes.Timeline);
        var s = Map(c);
        Assert.Equal(CopilotConsentKind.Allowed, s.Kind);
        Assert.StartsWith("Allowed: ", s.Text);
        Assert.Contains("redacted list", s.Text);
    }

    [Fact]
    public void DeniedIsDeclined()
    {
        var c = new AiConsent();
        c.TryRequest(Req);
        c.TryDecide(false, AiScopes.None);
        var s = Map(c);
        Assert.Equal(CopilotConsentKind.Declined, s.Kind);
        Assert.Equal("Declined", s.Text);
    }

    [Theory]
    [InlineData("Host", CopilotConsentKind.TurnedOffByOther, "Turned off by the other person")]
    [InlineData("Viewer", CopilotConsentKind.TurnedOffByYou, "Turned off by you")]
    [InlineData(null, CopilotConsentKind.TurnedOffByOther, "Turned off")]
    public void RevokedNamesWhoStoppedIt(string? by, CopilotConsentKind kind, string text)
    {
        var c = new AiConsent();
        c.TryRequest(Req);
        c.TryDecide(true, AiScopes.Timeline);
        c.Revoke();
        Assert.Equal(AiConsentEndReason.Revoked, c.Snapshot.EndReason);
        var s = Map(c, by);
        Assert.Equal(kind, s.Kind);
        Assert.Equal(text, s.Text);
    }

    [Fact]
    public void SupersededThenRequestedIsWaiting()
    {
        var c = new AiConsent();
        c.TryRequest(Req);
        c.TryRequest(Req);
        Assert.Equal(CopilotConsentKind.Waiting, Map(c).Kind);
    }

    [Fact]
    public void EveryEndReasonMapsToSomething()
    {
        foreach (var reason in Enum.GetValues<AiConsentEndReason>())
        {
            var snap = new AiConsentSnapshot(AiConsentPhase.Off, null, AiScopes.None, 1, reason, AiConsentPhase.Granted);
            Assert.False(string.IsNullOrWhiteSpace(CopilotConsentStateMapper.Map(snap, null).Text));
        }
    }
}
