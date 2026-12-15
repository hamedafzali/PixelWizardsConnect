using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading.Tasks;
using PixelWizard.Core.Collaboration;
using ReactiveUI;

namespace PixelWizard.AvaloniaClient.ViewModels;

/// <summary>
/// The expert's annotation toolbar (DESIGN-SYSTEM 6b.1): tool, colour, width, undo, clear all, and the drawing
/// gesture. It only ever talks to <see cref="IAnnotationSink"/>; it has no path to the host's input, and while a
/// drawing tool is active <see cref="Route"/> says pointer events are drawn, never sent to the host.
/// </summary>
public sealed class AnnotationToolbarViewModel : ReactiveObject
{
    /// <summary>One colour button: palette index, the colour, a spoken name and whether it is the current colour.</summary>
    public sealed class Swatch : ReactiveObject
    {
        private readonly Action<int>? _select;
        public Swatch(int index, uint argb, string name, Action<int>? select = null)
        {
            Index = index; Name = name; _select = select;
            Brush = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.FromUInt32(argb));
        }
        public int Index { get; }
        public string Name { get; }
        public Avalonia.Media.IBrush Brush { get; }
        /// <summary>"Orange, colour 1, shortcut 1" or the same plus ", selected".</summary>
        public string AccessibleName =>
            $"{char.ToUpperInvariant(Name[0])}{Name[1..]}, colour {Index + 1}, shortcut {Index + 1}{(_selected ? ", selected" : "")}";
        private bool _selected;
        public bool IsSelected
        {
            get => _selected;
            internal set
            {
                if (_selected == value) return;
                _selected = value;
                this.RaisePropertyChanged(nameof(IsSelected));
                this.RaisePropertyChanged(nameof(IsChecked));
                this.RaisePropertyChanged(nameof(AccessibleName));
            }
        }
        /// <summary>Two-way state for the toggle button: checking selects the colour, unchecking is ignored (one of a group; the view snaps the control back).</summary>
        public bool IsChecked
        {
            get => _selected;
            set { if (value) _select?.Invoke(Index); }
        }
    }

    private static readonly string[] ColorNames = { "orange", "cyan", "magenta", "yellow", "lime", "white" };

    public IReadOnlyList<Swatch> Swatches { get; }

    public const string WaitingForApproval = "Waiting for the other person to approve";
    public const string NotSupported = "The other side does not support drawing";
    public const string NotConnected = "Not connected";
    /// <summary>How long a laser stays on the board before it is removed.</summary>
    public static readonly TimeSpan LaserLifetime = TimeSpan.FromSeconds(2);

    private readonly IAnnotationSink _sink;
    private readonly Func<FrameRef?> _frame;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly List<Guid> _mine = new();
    private AnnotationGesture? _gesture;
    private Annotation? _undelivered;

    public AnnotationToolbarViewModel(IAnnotationSink sink, Func<FrameRef?> currentFrame, Func<TimeSpan, Task>? delay = null)
    {
        Swatches = Enumerable.Range(0, CollaborationLimits.PaletteSize)
            .Select(i => new Swatch(i, PixelWizard.AvaloniaClient.Overlay.AnnotationPalette.ColorFor((byte)i), ColorNames[i], SelectColor)).ToArray();
        _sink = sink;
        _frame = currentFrame;
        _delay = delay ?? (t => Task.Delay(t));
        Swatches[0].IsSelected = true;
        SelectToolCommand = ReactiveCommand.Create<AnnotationTool>(SetTool);
        SelectColorCommand = ReactiveCommand.Create<int>(i => SelectColor(i));
        StepWidthDownCommand = ReactiveCommand.Create(() => StepWidth(-1));
        StepWidthUpCommand = ReactiveCommand.Create(() => StepWidth(+1));
        UndoCommand = ReactiveCommand.CreateFromTask(UndoAsync);
        ClearAllCommand = ReactiveCommand.Create(RequestClearAll);
        ConfirmClearAllCommand = ReactiveCommand.CreateFromTask(ConfirmClearAllAsync);
        CancelClearAllCommand = ReactiveCommand.Create(CancelClearAll);
        CommitTextCommand = ReactiveCommand.CreateFromTask(CommitTextAsync);
        CancelTextCommand = ReactiveCommand.Create(CancelText);
        RetryCommand = ReactiveCommand.CreateFromTask(RetryAsync);
    }

    public ReactiveCommand<AnnotationTool, Unit> SelectToolCommand { get; }
    public ReactiveCommand<int, Unit> SelectColorCommand { get; }
    public ReactiveCommand<Unit, Unit> StepWidthDownCommand { get; }
    public ReactiveCommand<Unit, Unit> StepWidthUpCommand { get; }
    public ReactiveCommand<Unit, Unit> UndoCommand { get; }
    public ReactiveCommand<Unit, Unit> ClearAllCommand { get; }
    public ReactiveCommand<Unit, Unit> ConfirmClearAllCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelClearAllCommand { get; }
    public ReactiveCommand<Unit, Unit> CommitTextCommand { get; }
    public ReactiveCommand<Unit, Unit> CancelTextCommand { get; }
    public ReactiveCommand<Unit, Unit> RetryCommand { get; }

    // ── Availability ──────────────────────────────────────────────────────────

    private bool _connected, _approved, _featureAdvertised;

    /// <summary>Drawing needs a live session, the host's approval and the host advertising annotations.</summary>
    public bool CanDraw => _connected && _approved && _featureAdvertised;

    /// <summary>Why drawing is off, in the spec's words. Null when it is on.</summary>
    public string? DisabledReason =>
        !_connected ? NotConnected
        : !_approved ? WaitingForApproval
        : !_featureAdvertised ? NotSupported
        : null;

    public void SetAvailability(bool connected, bool approved, bool featureAdvertised)
    {
        if (_connected == connected && _approved == approved && _featureAdvertised == featureAdvertised) return;
        _connected = connected; _approved = approved; _featureAdvertised = featureAdvertised;
        if (!CanDraw)
        {
            _gesture?.Cancel(); _gesture = null;
            ClearAllConfirmPending = false;
            SetTool(AnnotationTool.Pointer);
            this.RaisePropertyChanged(nameof(Preview));
            this.RaisePropertyChanged(nameof(IsTextEntry));
        }
        this.RaisePropertyChanged(nameof(CanDraw));
        this.RaisePropertyChanged(nameof(DisabledReason));
        this.RaisePropertyChanged(nameof(Route));
    }

    // ── Tool, colour, width ───────────────────────────────────────────────────

    private AnnotationTool _tool = AnnotationTool.Pointer;
    public AnnotationTool Tool => _tool;

    public void SetTool(AnnotationTool tool)
    {
        if (tool != AnnotationTool.Pointer && !CanDraw) return;
        if (tool == _tool) return;
        _gesture?.Cancel(); _gesture = null;
        _tool = tool;
        this.RaisePropertyChanged(nameof(Preview));
        this.RaisePropertyChanged(nameof(IsTextEntry));
        this.RaisePropertyChanged(nameof(Tool));
        this.RaisePropertyChanged(nameof(Route));
        this.RaisePropertyChanged(nameof(IsDrawingToolActive));
        this.RaisePropertyChanged(nameof(StatusLine));
        foreach (var n in new[] { nameof(IsPointerTool), nameof(IsStrokeTool), nameof(IsArrowTool), nameof(IsRectangleTool),
                     nameof(IsEllipseTool), nameof(IsTextTool), nameof(IsLaserTool) })
            this.RaisePropertyChanged(n);
    }

    public bool IsDrawingToolActive => _tool != AnnotationTool.Pointer;

    /// <summary>"Arrow tool, Esc for pointer" etc., for the status line while a tool is active.</summary>
    public string StatusLine => _tool == AnnotationTool.Pointer ? "" : _tool + " tool, Esc for pointer";

    // Two-way flags for the toolbar's toggle buttons. Setting one off returns to the pointer.
    public bool IsPointerTool { get => _tool == AnnotationTool.Pointer; set { if (value) SetTool(AnnotationTool.Pointer); } }
    public bool IsStrokeTool { get => _tool == AnnotationTool.Stroke; set => Toggle(AnnotationTool.Stroke, value); }
    public bool IsArrowTool { get => _tool == AnnotationTool.Arrow; set => Toggle(AnnotationTool.Arrow, value); }
    public bool IsRectangleTool { get => _tool == AnnotationTool.Rectangle; set => Toggle(AnnotationTool.Rectangle, value); }
    public bool IsEllipseTool { get => _tool == AnnotationTool.Ellipse; set => Toggle(AnnotationTool.Ellipse, value); }
    public bool IsTextTool { get => _tool == AnnotationTool.Text; set => Toggle(AnnotationTool.Text, value); }
    public bool IsLaserTool { get => _tool == AnnotationTool.Laser; set => Toggle(AnnotationTool.Laser, value); }

    private void Toggle(AnnotationTool tool, bool on)
    {
        if (on) SetTool(tool);
        else if (_tool == tool) SetTool(AnnotationTool.Pointer);
    }

    private int _colorIndex;
    /// <summary>0..5, an index into the fixed palette. It travels on the wire as an index.</summary>
    public int ColorIndex => _colorIndex;

    public void SelectColor(int index)
    {
        if (index < 0 || index >= CollaborationLimits.PaletteSize || index == _colorIndex) return;
        _colorIndex = index;
        foreach (var sw in Swatches) sw.IsSelected = sw.Index == index;
        this.RaisePropertyChanged(nameof(ColorIndex));
    }

    private int _widthIndex = 1;
    /// <summary>0 thin, 1 medium, 2 thick.</summary>
    public int WidthIndex => _widthIndex;
    public byte WidthPx => AnnotationWidths.Values[_widthIndex];
    public string WidthName => _widthIndex switch { 0 => "thin", 1 => "medium", _ => "thick" };

    public void StepWidth(int delta)
    {
        int next = Math.Clamp(_widthIndex + delta, 0, AnnotationWidths.Values.Length - 1);
        if (next == _widthIndex) return;
        _widthIndex = next;
        this.RaisePropertyChanged(nameof(WidthIndex));
        this.RaisePropertyChanged(nameof(WidthPx));
        this.RaisePropertyChanged(nameof(WidthName));
    }

    // ── Routing ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Pointer tool: events go to the host as remote input, as before. A drawing tool with drawing allowed: events are
    /// drawn and never sent. A drawing tool that cannot draw: nothing at all.
    /// </summary>
    public PointerRoute Route => _tool == AnnotationTool.Pointer ? PointerRoute.Remote
        : CanDraw ? PointerRoute.Draw : PointerRoute.None;

    /// <summary>Esc: back to the pointer. Closes a pending confirm or text box first. Never ends the session.</summary>
    public void Escape()
    {
        if (ClearAllConfirmPending) { CancelClearAll(); return; }
        if (IsTextEntry) { CancelText(); return; }
        SetTool(AnnotationTool.Pointer);
    }

    // ── Gesture ───────────────────────────────────────────────────────────────

    public Annotation? Preview => _gesture?.Preview;

    /// <summary>Starts a mark. Returns false when no mark was started (wrong route or no frame yet).</summary>
    public bool BeginGesture(double x, double y, ScreenRect imageRect)
    {
        if (Route != PointerRoute.Draw || IsTextEntry) return false;
        var shape = _tool.ToShape();
        if (shape is not { } s) return false;
        if (_frame() is not { } frame) { Notice = "Nothing to draw on yet"; return false; }
        var g = new AnnotationGesture(s, (byte)_colorIndex, WidthPx, frame);
        if (!g.Begin(x, y, imageRect)) return false;
        _gesture = g;
        Notice = null;
        this.RaisePropertyChanged(nameof(Preview));
        this.RaisePropertyChanged(nameof(IsTextEntry));
        this.RaisePropertyChanged(nameof(TextAnchor));
        return true;
    }

    public void MoveGesture(double x, double y)
    {
        if (_gesture is not { IsActive: true }) return;
        _gesture.Move(x, y);
        this.RaisePropertyChanged(nameof(Preview));
    }

    /// <summary>Finishes the mark and sends it. The text tool instead keeps its text box open and returns null.</summary>
    public async Task<ApplyResult?> EndGestureAsync(double x, double y)
    {
        if (_gesture is not { } g) return null;
        if (g.AwaitingText) return null;
        var a = g.End(x, y);
        _gesture = null;
        this.RaisePropertyChanged(nameof(Preview));
        return a == null ? null : await SendAsync(a);
    }

    /// <summary>Drops a mark in progress, for example when the pointer capture is lost.</summary>
    public void CancelGesture()
    {
        if (_gesture is { AwaitingText: true }) return;
        _gesture?.Cancel(); _gesture = null;
        this.RaisePropertyChanged(nameof(Preview));
    }

    // ── Text ──────────────────────────────────────────────────────────────────

    public bool IsTextEntry => _gesture is { AwaitingText: true };
    public (float X, float Y)? TextAnchor => _gesture?.TextAnchor;

    private string _pendingText = "";
    /// <summary>The text being typed. Input beyond 120 characters is dropped.</summary>
    public string PendingText
    {
        get => _pendingText;
        set
        {
            var limited = AnnotationGesture.LimitText(value ?? "");
            this.RaiseAndSetIfChanged(ref _pendingText, limited);
            this.RaisePropertyChanged(nameof(TextCounter));
            this.RaisePropertyChanged(nameof(TextCounterVisible));
            this.RaisePropertyChanged(nameof(TextCounterWarning));
        }
    }

    public const int TextCounterFrom = 100;
    public const int TextWarnFrom = 110;
    public int TextLength => CollaborationLimits.CharCount(_pendingText);
    public bool TextCounterVisible => IsTextEntry && TextLength >= TextCounterFrom;
    public bool TextCounterWarning => TextLength >= TextWarnFrom;
    public string TextCounter => $"{TextLength}/{CollaborationLimits.MaxTextChars}";

    public async Task CommitTextAsync()
    {
        if (_gesture is not { AwaitingText: true } g) return;
        var a = g.CommitText(_pendingText);
        _gesture = null;
        PendingText = "";
        this.RaisePropertyChanged(nameof(IsTextEntry));
        this.RaisePropertyChanged(nameof(TextAnchor));
        if (a != null) await SendAsync(a);
    }

    public void CancelText()
    {
        _gesture?.Cancel(); _gesture = null;
        PendingText = "";
        this.RaisePropertyChanged(nameof(IsTextEntry));
        this.RaisePropertyChanged(nameof(TextAnchor));
    }

    // ── Sending, undo, clear ──────────────────────────────────────────────────

    private string? _notice;
    /// <summary>An inline error, for example "Not delivered".</summary>
    public string? Notice
    {
        get => _notice;
        private set { this.RaiseAndSetIfChanged(ref _notice, value); this.RaisePropertyChanged(nameof(HasNotice)); }
    }
    public bool HasNotice => _notice != null;
    public bool HasUndelivered => _undelivered != null;

    public async Task<ApplyResult> SendAsync(Annotation a)
    {
        if (!CanDraw) { Notice = DisabledReason; return ApplyResult.Rejected_Unavailable; }
        if (a.Validate() != null) { Notice = "That mark can't be sent"; return ApplyResult.Rejected_Malformed; }
        var result = await _sink.AddAsync(a);
        if (result == ApplyResult.Applied)
        {
            _undelivered = null;
            Notice = null;
            if (a.IsEphemeral) _ = FadeLaserAsync(a.Id);
            else _mine.Add(a.Id);
        }
        else
        {
            _undelivered = a;
            Notice = "Not delivered. Try again";
        }
        this.RaisePropertyChanged(nameof(HasUndelivered));
        return result;
    }

    public async Task RetryAsync()
    {
        if (_undelivered is { } a) await SendAsync(a);
    }

    private async Task FadeLaserAsync(Guid id)
    {
        try { await _delay(LaserLifetime); await _sink.RemoveAsync(id); } catch { /* a faded laser that is already gone is fine */ }
    }

    /// <summary>Removes the last annotation this viewer authored. Ids the other side already removed are skipped.</summary>
    public async Task UndoAsync()
    {
        while (_mine.Count > 0)
        {
            var id = _mine[^1];
            _mine.RemoveAt(_mine.Count - 1);
            var r = await _sink.RemoveAsync(id);
            if (r == ApplyResult.Applied) return;
            if (r != ApplyResult.Rejected_Unknown) { Notice = "Couldn't undo"; return; }
        }
    }

    public int UndoDepth => _mine.Count;

    /// <summary>Forget own marks that are no longer on the board (the host removed or cleared them).</summary>
    public void Reconcile(IEnumerable<Guid> present)
    {
        var set = present as HashSet<Guid> ?? present.ToHashSet();
        _mine.RemoveAll(id => !set.Contains(id));
    }

    private bool _clearPending;
    /// <summary>Clear all is broadcast to the host, so it asks first.</summary>
    public bool ClearAllConfirmPending { get => _clearPending; private set => this.RaiseAndSetIfChanged(ref _clearPending, value); }

    public void RequestClearAll() { if (CanDraw) ClearAllConfirmPending = true; }
    public void CancelClearAll() => ClearAllConfirmPending = false;

    public async Task ConfirmClearAllAsync()
    {
        if (!ClearAllConfirmPending) return;
        ClearAllConfirmPending = false;
        if (!CanDraw) return;
        var r = await _sink.ClearAllAsync();
        if (r == ApplyResult.Applied) _mine.Clear();
        else Notice = "Couldn't clear";
    }
}
