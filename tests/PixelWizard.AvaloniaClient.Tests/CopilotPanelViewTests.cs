using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>The panel view loads against its model (compiled bindings) and shows the always-visible state line and footer.</summary>
public class CopilotPanelViewTests
{
    [AvaloniaFact]
    public void ThePanelRendersOffWithTheStateLineAndTheFooter()
    {
        var file = Path.Combine(Path.GetTempPath(), "pw-copilot-view-" + Guid.NewGuid().ToString("N") + ".json");
        var vm = new CopilotPanelViewModel(AppSettings.Load(file), _ => { });
        vm.Attach(new FakeViewerAiSession());
        var view = new CopilotPanelView { DataContext = vm };
        var window = new Window { Content = view };
        window.Show();

        var texts = view.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
        Assert.Contains("Off", texts);
        Assert.Contains("Suggestions can be wrong. Check before you act.", texts);
        window.Close();
    }
}
