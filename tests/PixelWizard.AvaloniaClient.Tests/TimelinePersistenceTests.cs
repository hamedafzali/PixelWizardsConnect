using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.AvaloniaClient.ViewModels;
using PixelWizard.AvaloniaClient.Views;
using PixelWizard.Core.Timeline;
using Xunit;

namespace PixelWizard.AvaloniaClient.Tests;

public sealed class TimelinePersistenceTests : IDisposable
{
    // A private folder per test: the timeline folder sits beside the settings file.
    private readonly string _root = Path.Combine(Path.GetTempPath(), "pw-persist-" + Guid.NewGuid().ToString("N"));
    private string SettingsFile => Path.Combine(_root, "settings.json");

    public TimelinePersistenceTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private static void Event(ISessionTimeline t, string msg = "hello") =>
        t.Append(SessionEventSource.System, SessionEventKind.Connected, SessionEventSeverity.Info, SessionEventSensitivity.Public, msg);

    [Fact]
    public void PersistenceIsOffByDefaultAndSurvivesASaveAndLoad()
    {
        var s = AppSettings.Load(SettingsFile);
        Assert.False(s.PersistTimeline);
        Assert.Equal(Path.Combine(_root, "timeline"), s.TimelineDirectory);

        s.PersistTimeline = true;
        s.Save();
        Assert.True(AppSettings.Load(SettingsFile).PersistTimeline);
    }

    [Fact]
    public void NothingIsWrittenWhileItIsOff()
    {
        var s = AppSettings.Load(SettingsFile);
        var t = new SessionTimeline();
        Assert.Null(TimelinePersistence.AttachIfEnabled(s, t));
        Event(t);
        Assert.False(Directory.Exists(s.TimelineDirectory));
    }

    [Fact]
    public void WhenOnEventsAreWrittenAsJsonLinesInTheTimelineFolder()
    {
        var s = AppSettings.Load(SettingsFile);
        s.PersistTimeline = true;
        var t = new SessionTimeline();
        Assert.NotNull(TimelinePersistence.AttachIfEnabled(s, t));
        Event(t, "first");
        var files = Directory.GetFiles(s.TimelineDirectory, "*.jsonl");
        Assert.Single(files);
        Assert.Equal(t.SessionId.ToString("N") + ".jsonl", Path.GetFileName(files[0]));
        Assert.Contains("first", File.ReadAllText(files[0]));
    }

    [Fact]
    public void SecretEventsAreRedactedBeforeTheyReachTheDisk()
    {
        var s = AppSettings.Load(SettingsFile);
        s.PersistTimeline = true;
        var t = new SessionTimeline();
        TimelinePersistence.AttachIfEnabled(s, t);
        t.Append(SessionEventSource.System, SessionEventKind.Approved, SessionEventSeverity.Info, SessionEventSensitivity.Secret, "hunter2");
        Assert.DoesNotContain("hunter2", File.ReadAllText(Directory.GetFiles(s.TimelineDirectory)[0]));
    }

    [Fact]
    public void TurningItOffDoesNotDeleteWhatWasSaved()
    {
        var s = AppSettings.Load(SettingsFile);
        s.PersistTimeline = true;
        var t = new SessionTimeline();
        TimelinePersistence.AttachIfEnabled(s, t);
        Event(t);
        var vm = new HistorySettingsViewModel(s) { PersistTimeline = false };
        Assert.False(AppSettings.Load(SettingsFile).PersistTimeline);
        Assert.Single(Directory.GetFiles(s.TimelineDirectory));
    }

    [Fact]
    public void ClearAsksFirstAndOnlyDeletesAfterConfirm()
    {
        var s = AppSettings.Load(SettingsFile);
        s.PersistTimeline = true;
        var t = new SessionTimeline();
        TimelinePersistence.AttachIfEnabled(s, t);
        Event(t);
        var vm = new HistorySettingsViewModel(s);

        vm.ClearCommand.Execute().Subscribe();
        Assert.True(vm.ConfirmingClear);
        Assert.Contains("Delete 1 saved session history", vm.ConfirmText);
        Assert.Single(Directory.GetFiles(s.TimelineDirectory));

        vm.CancelCommand.Execute().Subscribe();
        Assert.False(vm.ConfirmingClear);
        Assert.Single(Directory.GetFiles(s.TimelineDirectory));

        vm.ClearCommand.Execute().Subscribe();
        vm.ConfirmCommand.Execute().Subscribe();
        Assert.Empty(Directory.GetFiles(s.TimelineDirectory));
        Assert.Contains("Cleared 1", vm.ResultText);
        Assert.False(vm.ConfirmingClear);
    }

    [Fact]
    public void ClearWithNothingSavedSaysSoAndDoesNotAsk()
    {
        var vm = new HistorySettingsViewModel(AppSettings.Load(SettingsFile));
        vm.ClearCommand.Execute().Subscribe();
        Assert.False(vm.ConfirmingClear);
        Assert.Equal("There is no saved history to clear.", vm.ResultText);
    }

    [AvaloniaFact]
    public void TheStartScreenShowsAnUncheckedToggleAndTheConfirmFlow()
    {
        var s = AppSettings.Load(SettingsFile);
        var t = new SessionTimeline();
        s.PersistTimeline = true;
        TimelinePersistence.AttachIfEnabled(s, t);
        Event(t);
        s.PersistTimeline = false;

        var vm = new HistorySettingsViewModel(s);
        var view = new HistorySettingsView { DataContext = vm };
        var w = new Window { Content = view, Width = 600, Height = 500 };
        w.Show();
        Dispatcher.UIThread.RunJobs();

        var toggle = w.GetVisualDescendants().OfType<CheckBox>().Single();
        Assert.False(toggle.IsChecked);
        Assert.Equal("Save session history on this computer", toggle.Content);
        Assert.True(toggle.Bounds.Height >= 44);

        var clear = w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Clear timeline history"));
        Assert.True(clear.IsEffectivelyVisible);
        clear.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();

        var keep = w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Keep it"));
        var del = w.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Yes, delete it"));
        Assert.True(keep.IsEffectivelyVisible && del.IsEffectivelyVisible);
        Assert.True(keep.IsDefault);
        Assert.False(clear.IsEffectivelyVisible);
        Assert.Single(Directory.GetFiles(s.TimelineDirectory));

        del.Command!.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(Directory.GetFiles(s.TimelineDirectory));
        w.Close();
    }
}
