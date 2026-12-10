using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.Tests.Ai;

public class AiConsentTests
{
    private static readonly AiConsentRequest Local = new(AiScopes.Timeline, AiProviderKind.Local, "Ollama (this computer)");

    [Fact]
    public void StartsOff_AllowsNothing_TokenAlreadyCancelled()
    {
        var c = new AiConsent();
        Assert.Equal(AiConsentPhase.Off, c.Snapshot.Phase);
        Assert.False(c.IsGranted);
        Assert.False(c.Allows(AiScopes.Timeline));
        Assert.True(c.GrantToken.IsCancellationRequested);
    }

    [Fact]
    public void RequestThenGrant_AllowsOnlyGrantedScope()
    {
        var c = new AiConsent();
        Assert.True(c.TryRequest(Local with { Scopes = AiScopes.Timeline | AiScopes.ScreenText }));
        Assert.False(c.Allows(AiScopes.Timeline)); // requested is not granted
        Assert.True(c.TryDecide(true, AiScopes.Timeline));
        Assert.True(c.Allows(AiScopes.Timeline));
        Assert.False(c.Allows(AiScopes.ScreenText));
        Assert.False(c.Allows(AiScopes.Timeline | AiScopes.ScreenText));
        Assert.False(c.Allows(AiScopes.None));
        Assert.False(c.GrantToken.IsCancellationRequested);
    }

    [Fact]
    public void Phase6_NeverGrantsScreenText()
    {
        var c = new AiConsent();
        c.TryRequest(Local with { Scopes = AiScopes.ScreenText });
        Assert.False(c.TryDecide(true, AiScopes.ScreenText));
        Assert.Equal(AiConsentPhase.Requested, c.Snapshot.Phase);
    }

    [Theory]
    [InlineData(true, AiScopes.None)]          // a grant must name a scope
    [InlineData(true, AiScopes.ScreenText)]    // not requested
    [InlineData(false, AiScopes.Timeline)]     // a denial carries no scopes
    public void MalformedDecision_ChangesNothing(bool granted, AiScopes scopes)
    {
        var c = new AiConsent();
        c.TryRequest(Local);
        var before = c.Snapshot;
        Assert.False(c.TryDecide(granted, scopes));
        Assert.Equal(before, c.Snapshot);
    }

    [Fact]
    public void DecisionWithoutRequest_IsRejected()
    {
        var c = new AiConsent();
        Assert.False(c.TryDecide(true, AiScopes.Timeline));
        Assert.Equal(AiConsentPhase.Off, c.Snapshot.Phase);
    }

    [Fact]
    public void Deny_ReturnsToOff()
    {
        var c = new AiConsent();
        c.TryRequest(Local);
        Assert.True(c.TryDecide(false, AiScopes.None));
        Assert.Equal(AiConsentPhase.Off, c.Snapshot.Phase);
        Assert.Null(c.Snapshot.Request);
    }

    [Fact]
    public void SecondRequestWhilePending_IsRejected()
    {
        var c = new AiConsent();
        Assert.True(c.TryRequest(Local));
        Assert.False(c.TryRequest(Local with { ProviderName = "other" }));
        Assert.Equal("Ollama (this computer)", c.Snapshot.Request!.ProviderName);
    }

    [Fact]
    public void NewRequestWhileGranted_EndsTheGrantFirst()
    {
        var c = new AiConsent();
        c.TryRequest(Local);
        c.TryDecide(true, AiScopes.Timeline);
        var token = c.GrantToken;
        Assert.True(c.TryRequest(new AiConsentRequest(AiScopes.Timeline, AiProviderKind.Cloud, "api.example.org")));
        Assert.True(token.IsCancellationRequested);
        Assert.False(c.Allows(AiScopes.Timeline));
        Assert.Equal(AiConsentPhase.Requested, c.Snapshot.Phase);
    }

    [Fact]
    public void Revoke_And_Reset_EndGrantAndCancelInFlightWork()
    {
        foreach (var end in new Action<AiConsent>[] { c => c.Revoke(), c => c.Reset() })
        {
            var c = new AiConsent();
            c.TryRequest(Local);
            c.TryDecide(true, AiScopes.Timeline);
            var token = c.GrantToken;
            end(c);
            Assert.True(token.IsCancellationRequested);
            Assert.False(c.Allows(AiScopes.Timeline));
            Assert.Equal(AiConsentPhase.Off, c.Snapshot.Phase);
        }
    }

    [Fact]
    public void Revoke_WhenOff_ReturnsFalse_AndRaisesNothing()
    {
        var c = new AiConsent();
        int raised = 0;
        c.Changed += _ => raised++;
        Assert.False(c.Revoke());
        Assert.Equal(0, raised);
    }

    [Fact]
    public void EveryTransition_RaisesChanged_AndAdvancesGeneration()
    {
        var c = new AiConsent();
        var seen = new List<AiConsentSnapshot>();
        c.Changed += seen.Add;
        c.TryRequest(Local);
        c.TryDecide(true, AiScopes.Timeline);
        c.Revoke();
        Assert.Equal(new[] { AiConsentPhase.Requested, AiConsentPhase.Granted, AiConsentPhase.Off }, seen.Select(s => s.Phase));
        Assert.Equal(new long[] { 1, 2, 3 }, seen.Select(s => s.Generation));
    }

    [Theory]
    [InlineData(AiScopes.None, AiProviderKind.Local, "x")]
    [InlineData((AiScopes)4, AiProviderKind.Local, "x")]
    [InlineData(AiScopes.Timeline, (AiProviderKind)3, "x")]
    [InlineData(AiScopes.Timeline, AiProviderKind.Local, "  ")]
    [InlineData(AiScopes.Timeline, AiProviderKind.Local, "line1\nline2")]
    public void InvalidRequest_IsRejected(AiScopes scopes, AiProviderKind kind, string name)
    {
        var c = new AiConsent();
        Assert.False(c.TryRequest(new AiConsentRequest(scopes, kind, name)));
        Assert.Equal(AiConsentPhase.Off, c.Snapshot.Phase);
    }

    [Fact]
    public void ProviderName_IsBounded()
    {
        Assert.True(new AiConsentRequest(AiScopes.Timeline, AiProviderKind.Local, new string('a', 64)).IsValid);
        Assert.False(new AiConsentRequest(AiScopes.Timeline, AiProviderKind.Local, new string('a', 65)).IsValid);
    }

    [Fact]
    public void EveryExit_ReportsWhyAndFromWhere()
    {
        var c = new AiConsent();
        var seen = new List<AiConsentSnapshot>();
        c.Changed += seen.Add;

        c.TryRequest(Local);
        Assert.Equal((AiConsentEndReason.None, AiConsentPhase.Off), (seen[^1].EndReason, seen[^1].PreviousPhase));
        c.TryDecide(false, AiScopes.None);
        Assert.Equal((AiConsentEndReason.Denied, AiConsentPhase.Requested), (seen[^1].EndReason, seen[^1].PreviousPhase));

        c.TryRequest(Local); c.TryDecide(true, AiScopes.Timeline);
        Assert.Equal((AiConsentEndReason.None, AiConsentPhase.Requested), (seen[^1].EndReason, seen[^1].PreviousPhase));
        c.TryRequest(Local);
        Assert.Equal((AiConsentEndReason.Superseded, AiConsentPhase.Granted), (seen[^1].EndReason, seen[^1].PreviousPhase));

        c.TryDecide(true, AiScopes.Timeline); c.Revoke();
        Assert.Equal((AiConsentEndReason.Revoked, AiConsentPhase.Granted), (seen[^1].EndReason, seen[^1].PreviousPhase));

        c.TryRequest(Local); c.TryDecide(true, AiScopes.Timeline); c.Reset();
        Assert.Equal((AiConsentEndReason.SessionEnded, AiConsentPhase.Granted), (seen[^1].EndReason, seen[^1].PreviousPhase));
        Assert.Equal(AiConsentEndReason.SessionEnded, c.Snapshot.EndReason);
    }
}
