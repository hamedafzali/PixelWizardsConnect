using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia.Threading;
using PixelWizard.Core.Timeline;
using ReactiveUI;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>One timeline line. Severity is an icon and a word, never colour alone.</summary>
public sealed class TimelineRowViewModel
{
    public TimelineRowViewModel(SessionEvent e)
    {
        Seq = e.Seq;
        Time = e.UtcTime.ToLocalTime().ToString("HH:mm:ss");
        Message = e.Message;
        IsError = e.Severity == SessionEventSeverity.Error;
        IsMarker = e.Kind is SessionEventKind.TimelineMarker or SessionEventKind.BookmarkAdded;
        (Icon, SeverityText) = e.Severity switch
        {
            SessionEventSeverity.Error => ("✕", "Error"),
            SessionEventSeverity.Warning => ("!", "Warning"),
            _ => (IsMarker ? "★" : "•", IsMarker ? "Bookmark" : "Info"),
        };
        Automation = $"{Time} {SeverityText}: {Message}";
    }

    public long Seq { get; }
    public string Time { get; }
    public string Icon { get; }
    public string SeverityText { get; }
    public string Message { get; }
    public bool IsError { get; }
    public bool IsMarker { get; }
    public string Automation { get; }
}

/// <summary>
/// The expert's timeline and bookmarks pane (Pro Workbench). Read only: it mirrors the session timeline
/// and can filter it to errors, but never edits it. Events can arrive on any thread; rows change on the UI thread.
/// </summary>
public sealed class TimelinePaneViewModel : ReactiveObject
{
    public const int MaxRows = 500;

    private readonly Action<Action> _post;
    private readonly List<TimelineRowViewModel> _all = new();
    private ISessionTimeline? _timeline;

    public TimelinePaneViewModel(Action<Action>? post = null)
    {
        _post = post ?? (a => Dispatcher.UIThread.Post(a));
    }

    public ObservableCollection<TimelineRowViewModel> Rows { get; } = new();

    private bool _isOpen;
    public bool IsOpen { get => _isOpen; set => this.RaiseAndSetIfChanged(ref _isOpen, value); }

    private bool _errorsOnly;
    public bool ErrorsOnly
    {
        get => _errorsOnly;
        set { if (_errorsOnly != value) { this.RaiseAndSetIfChanged(ref _errorsOnly, value); Rebuild(); } }
    }

    private string _hiddenText = "";
    /// <summary>Says how much the filter is hiding, so a filtered list is never mistaken for the whole story.</summary>
    public string HiddenText { get => _hiddenText; private set => this.RaiseAndSetIfChanged(ref _hiddenText, value); }

    public bool IsEmpty => Rows.Count == 0;

    public void Toggle() => IsOpen = !IsOpen;
    public void ToggleErrorsOnly() => ErrorsOnly = !ErrorsOnly;

    public void Attach(ISessionTimeline timeline)
    {
        Detach();
        _timeline = timeline;
        timeline.Appended += OnAppended;
        foreach (var e in timeline.Snapshot()) AddRow(e);
        Rebuild();
    }

    public void Detach()
    {
        if (_timeline != null) _timeline.Appended -= OnAppended;
        _timeline = null;
        _all.Clear();
        Rebuild();
    }

    private void OnAppended(SessionEvent e) => _post(() =>
    {
        if (_timeline == null) return;
        AddRow(e);
        Rebuild();
    });

    private void AddRow(SessionEvent e)
    {
        _all.Add(new TimelineRowViewModel(e));
        if (_all.Count > MaxRows) _all.RemoveAt(0);
    }

    private void Rebuild()
    {
        var shown = ErrorsOnly ? _all.Where(r => r.IsError).ToList() : _all;
        Rows.Clear();
        foreach (var r in shown) Rows.Add(r);
        var hidden = _all.Count - shown.Count;
        HiddenText = hidden > 0 ? $"{hidden} other event{(hidden == 1 ? "" : "s")} hidden" : "";
        this.RaisePropertyChanged(nameof(IsEmpty));
    }
}
