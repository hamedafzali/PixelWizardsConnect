using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>The role is a pure function of what the person is doing (DESIGN-SYSTEM 6a). Nothing else can set it.</summary>
public class SessionRoleTests
{
    [Theory]
    [InlineData(AppScreen.ModeSelection, false, SessionRole.None)]
    [InlineData(AppScreen.Host,          false, SessionRole.CalmHelper)]
    [InlineData(AppScreen.Host,          true,  SessionRole.CalmHelper)]
    [InlineData(AppScreen.ModeSelection, true,  SessionRole.CalmHelper)]
    [InlineData(AppScreen.Viewer,        false, SessionRole.ProWorkbench)]
    [InlineData(AppScreen.LiveScreen,    false, SessionRole.ProWorkbench)]
    public void ResolveFollowsWhatThePersonIsDoing(AppScreen screen, bool hosting, SessionRole expected) =>
        Assert.Equal(expected, SessionRoles.Resolve(screen, hosting));

    [AvaloniaFact]
    public void MainViewModelDerivesTheRoleFromNavigation()
    {
        using var vm = new MainViewModel(AppSettings.Load(
            Path.Combine(Path.GetTempPath(), "pw-role-" + Guid.NewGuid().ToString("N") + ".json")));
        Assert.Equal(SessionRole.None, vm.Role);
        vm.GoViewerCommand.Execute().Subscribe();
        Assert.True(vm.IsProWorkbench);
        Assert.False(vm.IsCalmHelper);
        vm.GoHostCommand.Execute().Subscribe();
        Assert.True(vm.IsCalmHelper);
        vm.BackCommand.Execute().Subscribe();
        Assert.Equal(SessionRole.None, vm.Role);
    }

    [Fact]
    public void RoleHasNoSetter() =>
        Assert.Null(typeof(MainViewModel).GetProperty(nameof(MainViewModel.Role))!.SetMethod);
}
