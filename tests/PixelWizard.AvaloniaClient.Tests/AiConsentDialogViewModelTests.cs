using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public class AiConsentDialogViewModelTests
{
    private static AiConsentDialogViewModel Vm(AiScopes scopes = AiScopes.Timeline,
        AiProviderKind kind = AiProviderKind.Local, string name = "llama3 on this computer") =>
        new(new AiConsentRequest(scopes, kind, name));

    [Fact]
    public void NothingIsTickedAndAllowIsDisabledAtTheStart()
    {
        var vm = Vm(AiScopes.Timeline | AiScopes.ScreenText);
        Assert.False(vm.TimelineChecked);
        Assert.False(vm.CanAllow);
        Assert.False(vm.IsDecided);
        Assert.Equal(AiScopes.None, vm.Decision);
        Assert.False(vm.Result.IsCompleted);
    }

    [Fact]
    public void TitleCannotBeMistakenForTheScreenShareDialog()
    {
        var vm = Vm();
        Assert.Equal("AI assistant request", vm.Title);
        Assert.DoesNotContain("Incoming", vm.Title);
    }

    [Fact]
    public async Task DenyReturnsNone()
    {
        var vm = Vm();
        vm.TimelineChecked = true;
        vm.Deny();
        Assert.Equal(AiScopes.None, await vm.Result);
    }

    [Fact]
    public async Task EscapeAndWindowCloseAreDenyEvenWithAScopeTicked()
    {
        // Both go through Deny(): the view calls it for Escape and for a Closing nobody answered.
        var vm = Vm();
        vm.TimelineChecked = true;
        vm.Deny();
        Assert.True(vm.IsDecided);
        Assert.Equal(AiScopes.None, await vm.Result);
    }

    [Fact]
    public void AllowDoesNothingUntilAScopeIsTicked()
    {
        var vm = Vm();
        vm.Allow();
        Assert.False(vm.IsDecided);
        Assert.False(vm.Result.IsCompleted);
    }

    [Fact]
    public async Task AllowWithTimelineReturnsTimeline()
    {
        var vm = Vm();
        vm.TimelineChecked = true;
        Assert.True(vm.CanAllow);
        vm.Allow();
        Assert.Equal(AiScopes.Timeline, await vm.Result);
    }

    [Fact]
    public async Task AllowNeverReturnsScreenTextEvenWhenItWasRequested()
    {
        var vm = Vm(AiScopes.Timeline | AiScopes.ScreenText);
        Assert.True(vm.ScreenTextRequested);
        vm.TimelineChecked = true;
        vm.Allow();
        Assert.Equal(AiScopes.Timeline, await vm.Result);
    }

    [Fact]
    public async Task ARequestForOnlyScreenTextCanOnlyBeDenied()
    {
        var vm = Vm(AiScopes.ScreenText);
        Assert.False(vm.TimelineRequested);
        vm.TimelineChecked = true; // not a choice offered: ignored
        Assert.False(vm.TimelineChecked);
        Assert.False(vm.CanAllow);
        vm.Allow();
        Assert.False(vm.IsDecided);
        vm.Deny();
        Assert.Equal(AiScopes.None, await vm.Result);
    }

    [Fact]
    public async Task TheFirstDecisionWinsAndLaterOnesAreIgnored()
    {
        var vm = Vm();
        vm.TimelineChecked = true;
        vm.Allow();
        vm.Deny(); // e.g. the window then closes
        Assert.Equal(AiScopes.Timeline, await vm.Result);

        var denied = Vm();
        denied.Deny();
        denied.TimelineChecked = true;
        denied.Allow();
        Assert.Equal(AiScopes.None, await denied.Result);
    }

    [Fact]
    public void CompletedFiresExactlyOnce()
    {
        var vm = Vm();
        int n = 0;
        vm.Completed += () => n++;
        vm.Deny();
        vm.Deny();
        Assert.Equal(1, n);
    }

    [Fact]
    public void LocalAndCloudAreWordedPlainly()
    {
        Assert.Equal("Your helper says the AI runs: on their computer (local)", Vm().ProviderLine);
        Assert.Equal("Your helper says the AI runs: in the cloud: api.example.org",
            Vm(kind: AiProviderKind.Cloud, name: "api.example.org").ProviderLine);
    }

    [Fact]
    public void ALocalClaimDoesNotEchoTheUntrustedName()
    {
        Assert.DoesNotContain("trust me", Vm(name: "trust me, it is local").ProviderLine);
    }

    [Fact]
    public void BothNeverSentSentencesAreShown()
    {
        var vm = Vm();
        Assert.Equal("Pictures of your screen are never sent to the AI.", vm.NeverSentPictures);
        Assert.Equal("Your mouse and keyboard are never sent, and the AI can never control your computer.", vm.NeverSentInput);
    }

    [Fact]
    public void ScreenTextIsShownAsNotAvailable()
    {
        var vm = Vm(AiScopes.Timeline | AiScopes.ScreenText);
        Assert.True(vm.ScreenTextRequested);
        Assert.Equal("Not available in this version", vm.ScreenTextUnavailable);
        Assert.False(Vm().ScreenTextRequested);
    }
}
