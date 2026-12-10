using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Ai;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>The AI consent window wired to its view model, headless: the keys and the close button must all deny.</summary>
public class AiConsentDialogTests
{
    private static (AiConsentDialog Window, AiConsentDialogViewModel Vm) Open()
    {
        var vm = new AiConsentDialogViewModel(
            new AiConsentRequest(AiScopes.Timeline | AiScopes.ScreenText, AiProviderKind.Cloud, "api.example.org"));
        var window = new AiConsentDialog { DataContext = vm };
        window.Show();
        return (window, vm);
    }

    [AvaloniaFact]
    public void DontAllowHasFocusWhenItOpens()
    {
        var (window, _) = Open();
        var deny = window.FindControl<Button>("DenyButton")!;
        Assert.True(deny.IsDefault);
        Assert.True(deny.IsFocused);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EscapeDenies()
    {
        var (window, vm) = Open();
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(AiScopes.None, await vm.Result);
        Assert.True(vm.IsDecided);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ClosingTheWindowDenies()
    {
        var (window, vm) = Open();
        window.FindControl<CheckBox>("TimelineBox")!.IsChecked = true;
        window.Close();
        Assert.Equal(AiScopes.None, await vm.Result);
    }

    [AvaloniaFact]
    public async Task EnterDoesNotGrantEvenWithAScopeTicked()
    {
        var (window, vm) = Open();
        window.FindControl<CheckBox>("TimelineBox")!.IsChecked = true;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        // Enter hits the focused default button, which is "Don't allow".
        Assert.Equal(AiScopes.None, await vm.Result);
        window.Close();
    }
}
