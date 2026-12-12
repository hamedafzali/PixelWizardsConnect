using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Collaboration;
using PixelWizard.Protocol;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

/// <summary>The annotation toolbar as the user meets it: names with shortcuts, sizes, pressed state, reasons, keys.</summary>
public sealed class AnnotationToolbarViewTests : IDisposable
{
    private sealed class Shell : IViewerShell
    {
        public string Status { set { } }
        public void ShowLiveScreen() { }
        public void ShowConnectScreen(bool onlyFromLive) { }
        public void WriteClipboard(string text) { }
    }

    private static readonly HelloMessage Hello = new()
    {
        ProtocolVersion = ProtocolVersions.Current, Role = PeerRole.Full,
        Codecs = SupportedCodecs.Jpeg, MaxConcurrentStreams = 1,
    };

    private readonly string _settingsFile = Path.Combine(Path.GetTempPath(), "pw-tbv-" + Guid.NewGuid().ToString("N") + ".json");
    private readonly List<ViewerViewModel> _created = new();
    private readonly ChatViewModel _chat = new(() => null, () => Task.FromResult<string?>(null));

    private ViewerViewModel Vm(bool ready)
    {
        var vm = new ViewerViewModel(new Shell(), _chat, AppSettings.Load(_settingsFile), new FakeRelayConnector(), Hello);
        _created.Add(vm);
        if (ready) vm.Annotations.SetAvailability(true, true, true);
        return vm;
    }

    public void Dispose()
    {
        foreach (var v in _created) v.Dispose();
        File.Delete(_settingsFile);
    }

    private Window Show(ViewerViewModel vm)
    {
        var view = new LiveScreenView { Chat = _chat, DataContext = vm };
        var w = new Window { Content = view, Width = 1100, Height = 700 };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static List<ToggleButton> Tools(Window w) => w.GetVisualDescendants().OfType<ToggleButton>()
        .Where(t => t.Classes.Contains("Tool")).ToList();

    private static ToggleButton Tool(Window w, string name) =>
        Tools(w).Single(t => AutomationProperties.GetName(t) == name);

    [AvaloniaFact]
    public void EveryToolButton_NamesItsShortcut_IsAtLeast32Square_AndEllipseSaysToolbarOnly()
    {
        var w = Show(Vm(true));
        var tools = Tools(w);
        Assert.Equal(7, tools.Count);
        var names = tools.Select(t => AutomationProperties.GetName(t)).ToList();
        Assert.Contains("Pen, shortcut P", names);
        Assert.Contains("Arrow, shortcut A", names);
        Assert.Contains("Box (rectangle), shortcut R", names);
        Assert.Contains("Text, shortcut T", names);
        Assert.Contains("Laser pointer, shortcut L", names);
        Assert.Contains("Oval (ellipse), toolbar only", names);
        Assert.Contains("Pointer tool, shortcut Escape", names);
        Assert.All(tools, t => { Assert.True(t.MinWidth >= 32); Assert.True(t.MinHeight >= 32); });
        w.Close();
    }

    [AvaloniaFact]
    public void ChoosingATool_ShowsItPressed_AndEscapeReleasesIt()
    {
        var vm = Vm(true);
        var w = Show(vm);
        var arrow = Tool(w, "Arrow, shortcut A");
        arrow.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(AnnotationTool.Arrow, vm.Annotations.Tool);
        Assert.True(arrow.IsChecked);
        Assert.Equal(PointerRoute.Draw, vm.PointerRoute);

        vm.Annotations.Escape();
        Dispatcher.UIThread.RunJobs();
        Assert.False(arrow.IsChecked);
        w.Close();
    }

    [AvaloniaFact]
    public void WhenDrawingIsOff_ToolsAreDisabled_WithTheReasonShownAndInTheTooltip()
    {
        var vm = Vm(false);
        var w = Show(vm);
        var pen = Tool(w, "Pen, shortcut P");
        Assert.False(pen.IsEnabled);
        Assert.True(ToolTip.GetShowOnDisabled(pen));
        Assert.NotNull(ToolTip.GetTip(pen));
        var toolbar = w.GetVisualDescendants().OfType<AnnotationToolbarView>().Single();
        Assert.Contains(toolbar.GetVisualDescendants().OfType<TextBlock>(),
            t => t.IsEffectivelyVisible && t.Text == AnnotationToolbarViewModel.NotConnected);
        w.Close();
    }

    [AvaloniaFact]
    public void ToolKeyPress_SelectsTheTool_WithNoTextBoxFocused()
    {
        var vm = Vm(true);
        var w = Show(vm);
        w.KeyPressQwerty(PhysicalKey.L, RawInputModifiers.None);
        Assert.Equal(AnnotationTool.Laser, vm.Annotations.Tool);
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Assert.Equal(AnnotationTool.Pointer, vm.Annotations.Tool);
        w.Close();
    }

    [AvaloniaFact]
    public void ClearAll_ShowsAConfirmRow_BeforeAnythingIsSent()
    {
        var vm = Vm(true);
        var w = Show(vm);
        var confirm = w.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "ClearConfirm");
        Assert.False(confirm.IsEffectivelyVisible);
        vm.Annotations.RequestClearAll();
        Dispatcher.UIThread.RunJobs();
        Assert.True(confirm.IsEffectivelyVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void TextTool_OpensAnInlineBox()
    {
        var vm = Vm(true);
        var w = Show(vm);
        vm.NoteFrameDrawn();                       // a frame to anchor to (this also re-derives availability)
        vm.Annotations.SetAvailability(true, true, true);
        vm.Annotations.SetTool(AnnotationTool.Text);
        Assert.True(vm.Annotations.BeginGesture(100, 80, new ScreenRect(0, 0, 400, 300)));
        Dispatcher.UIThread.RunJobs();
        var box = w.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "FitInlineText");
        Assert.True(box.IsEffectivelyVisible);
        w.Close();
    }
}
