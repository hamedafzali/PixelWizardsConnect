using System;
using System.Reactive;
using PixelWizard.AvaloniaClient.Services;
using ReactiveUI;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// One calm, dismissible panel for the failures a person can act on. It never closes itself, so it can be read
/// at the person's own pace, and a newer failure replaces an older one.
/// </summary>
public sealed class FailurePanelViewModel : ReactiveObject
{
    public FailurePanelViewModel() => DismissCommand = ReactiveCommand.Create(Dismiss);

    public ReactiveCommand<Unit, Unit> DismissCommand { get; }

    private FailureNotice? _notice;
    public FailureNotice? Notice
    {
        get => _notice;
        private set
        {
            this.RaiseAndSetIfChanged(ref _notice, value);
            foreach (var n in new[] { nameof(IsVisible), nameof(Title), nameof(What), nameof(NextStep), nameof(Icon), nameof(Spoken) })
                this.RaisePropertyChanged(n);
        }
    }

    public bool IsVisible => _notice != null;
    public string Title => _notice?.Title ?? "";
    public string What => _notice?.What ?? "";
    public string NextStep => _notice?.NextStep ?? "";
    public string Spoken => _notice?.Spoken ?? "";
    /// <summary>A warning sign beside the words, so the panel never relies on colour alone.</summary>
    public string Icon => "!";

    public void Show(FailureNotice notice) => Notice = notice ?? throw new ArgumentNullException(nameof(notice));
    public void Dismiss() => Notice = null;
}
