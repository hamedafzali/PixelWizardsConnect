using System;
using System.Windows.Input;
using ReactiveUI;
using PixelWizard.AvaloniaClient.Services;
using PixelWizard.Core.Ai;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// One AI answer in the copilot panel: a suggestion or a summary. Text only. Every item says it is AI-generated,
/// also in its accessible name. The only thing that can be done with the text is copy it to this computer's own
/// clipboard (and, for a summary, share or save it). There is no way to run, type or send it anywhere else.
/// </summary>
public sealed class CopilotItemViewModel : ReactiveObject
{
    public const string ShareUnavailableText = "Only possible while connected";

    public CopilotItemViewModel(AiSuggestion suggestion)
    {
        Suggestion = suggestion;
        Title = suggestion.Title;
        Body = suggestion.Body;
        CommandText = suggestion.CommandText ?? "";
        CopyText = string.IsNullOrEmpty(suggestion.CommandText) ? suggestion.Body : suggestion.CommandText!;
        AutomationName = "AI-generated suggestion: " + suggestion.Title + ". " + suggestion.Body
            + (HasCommandText ? ". Command text: " + CommandText : "");
    }

    public CopilotItemViewModel(AiSummary summary)
    {
        Summary = summary;
        Title = "Summary";
        Body = summary.Text;
        CommandText = "";
        CopyText = summary.Text;
        AutomationName = "AI-generated summary: " + summary.Text;
    }

    public AiSuggestion? Suggestion { get; }
    public AiSummary? Summary { get; }
    public bool IsSummary => Summary != null;

    public string Title { get; }
    public string Body { get; }

    /// <summary>Shown read-only, so it can be read and selected, never edited or run.</summary>
    public string CommandText { get; }
    public bool HasCommandText => CommandText.Length > 0;

    /// <summary>What "Copy text" puts on this computer's clipboard: the command text if there is one, else the body.</summary>
    public string CopyText { get; }

    public string Label => AiWording.AiGeneratedLabel;
    public string AutomationName { get; }

    // Set by the panel when the item is added. Copy writes to this computer's clipboard only.
    public ICommand? CopyCommand { get; set; }
    public ICommand? ShareCommand { get; set; }
    public ICommand? SaveCommand { get; set; }

    private bool _canShare;
    /// <summary>True only for a summary while the session is connected. Set by the panel.</summary>
    public bool CanShare
    {
        get => _canShare;
        set { this.RaiseAndSetIfChanged(ref _canShare, value); this.RaisePropertyChanged(nameof(ShowShareHint)); }
    }

    /// <summary>A summary that cannot be shared right now says why, in place of a dead button.</summary>
    public bool ShowShareHint => IsSummary && !_canShare;
    public string ShareHint => ShareUnavailableText;

    private string _shareStatus = "";
    public string ShareStatus { get => _shareStatus; set { this.RaiseAndSetIfChanged(ref _shareStatus, value); this.RaisePropertyChanged(nameof(HasShareStatus)); } }
    public bool HasShareStatus => _shareStatus.Length > 0;

    private string _saveStatus = "";
    public string SaveStatus { get => _saveStatus; set { this.RaiseAndSetIfChanged(ref _saveStatus, value); this.RaisePropertyChanged(nameof(HasSaveStatus)); } }
    public bool HasSaveStatus => _saveStatus.Length > 0;

    /// <summary>The file a "Save" writes: marked as AI-generated so it stays that way outside the app.</summary>
    public string FileText => "AI-generated summary. It can be wrong. Check before you act.\n\n" + Body + "\n";
}
