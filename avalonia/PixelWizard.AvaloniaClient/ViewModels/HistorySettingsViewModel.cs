using System;
using System.Reactive;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Timeline;
using ReactiveUI;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// The one plain privacy setting for saved session history: a switch (off by default) and a clear button that
/// asks first. Turning the switch off never deletes anything; deleting is always the explicit, confirmed button.
/// </summary>
public sealed class HistorySettingsViewModel : ReactiveObject
{
    private readonly AppSettings _settings;

    public HistorySettingsViewModel(AppSettings settings)
    {
        _settings = settings;
        ClearCommand   = ReactiveCommand.Create(AskToClear);
        ConfirmCommand = ReactiveCommand.Create(DoClear);
        CancelCommand  = ReactiveCommand.Create(() => { ConfirmingClear = false; });
        Refresh();
    }

    public ReactiveCommand<Unit, Unit> ClearCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelCommand { get; }

    /// <summary>"Save session history on this computer". Off by default.</summary>
    public bool PersistTimeline
    {
        get => _settings.PersistTimeline;
        set
        {
            if (_settings.PersistTimeline == value) return;
            _settings.PersistTimeline = value;
            _settings.Save();
            this.RaisePropertyChanged();
            this.RaisePropertyChanged(nameof(StatusText));
        }
    }

    private int _savedCount;
    public int SavedCount { get => _savedCount; private set => this.RaiseAndSetIfChanged(ref _savedCount, value); }

    private bool _confirmingClear;
    public bool ConfirmingClear { get => _confirmingClear; private set { this.RaiseAndSetIfChanged(ref _confirmingClear, value); this.RaisePropertyChanged(nameof(ShowClearButton)); } }

    public bool ShowClearButton => !ConfirmingClear;

    private string _resultText = "";
    public string ResultText { get => _resultText; private set => this.RaiseAndSetIfChanged(ref _resultText, value); }

    public string StatusText => PersistTimeline
        ? "A private record of each session is saved on this computer. It is never sent anywhere."
        : "Nothing is saved. Session history is kept only while the app is open.";

    public string ConfirmText => SavedCount == 1
        ? "Delete 1 saved session history? This can't be undone."
        : $"Delete {SavedCount} saved session histories? This can't be undone.";

    public void Refresh()
    {
        SavedCount = TimelineHistory.Count(_settings.TimelineDirectory);
        this.RaisePropertyChanged(nameof(ConfirmText));
    }

    private void AskToClear()
    {
        Refresh();
        ResultText = "";
        if (SavedCount == 0) { ResultText = "There is no saved history to clear."; return; }
        ConfirmingClear = true;
    }

    private void DoClear()
    {
        var r = TimelineHistory.Clear(_settings.TimelineDirectory);
        ConfirmingClear = false;
        ResultText = r.Failed == 0
            ? (r.Deleted == 0 ? "There was nothing to clear." : $"Cleared {r.Deleted} saved session {(r.Deleted == 1 ? "history" : "histories")}.")
            : $"Cleared {r.Deleted}. {r.Failed} could not be deleted; close other programs using them and try again.";
        Refresh();
    }
}
