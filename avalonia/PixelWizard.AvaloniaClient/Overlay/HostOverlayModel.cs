using PixelWizard.Core.Collaboration;
using PixelWizard.Core.Timeline;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>What the overlay needs from the host session. HostSession is adapted to this so the model is testable without a transport.</summary>
public interface IOverlaySession
{
    AnnotationBoard Annotations { get; }
    FreezeState Freeze { get; }
    bool IsApproved { get; }
    ISessionTimeline Timeline { get; }
    event Action AnnotationsChanged;
    event Action<FreezeState> FreezeChanged;
    event Action Disconnected;
    Task<ApplyResult> ClearAllAnnotations();
    Task<ApplyResult> SetFreeze(bool on, FrameRef? frame = null);
}

/// <summary>One drawable mark in target-rect coordinates. Plain data: the view picks the fixed style.</summary>
public sealed record OverlayMark(
    Guid Id, AnnotationShape Shape, byte ColorIndex, double WidthPx,
    IReadOnlyList<(double X, double Y)> Points, string Text, double Opacity);

/// <summary>Everything one overlay window draws for one captured screen.</summary>
public sealed record OverlayFrame(ScreenRect Screen, IReadOnlyList<OverlayMark> Marks, ScreenRect? Exclusion, string Label);

/// <summary>
/// Maps the host's annotation board to render primitives. Holds the host-local hide toggle (it never touches
/// the shared board). Contains no input path of any kind. Thread-safe; <see cref="Changed"/> may fire on any
/// thread, so the view must hop to the UI thread before drawing.
/// </summary>
public sealed class HostOverlayModel : IDisposable
{
    /// <summary>Marks never reach within this distance of the viewing badge.</summary>
    public const double BadgeMargin = 8;
    public const string DefaultHelperName = "your helper";
    public const string FrozenText = "Helper froze the picture";
    public static readonly TimeSpan LaserHold = TimeSpan.FromMilliseconds(1500);
    public static readonly TimeSpan LaserFade = TimeSpan.FromMilliseconds(1000);

    private readonly object _gate = new();
    private readonly IAnchorResolver _resolver;
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<Guid, DateTime> _laserSeen = new();
    private IOverlaySession? _session;
    private bool _visible = true;
    private ScreenRect? _badge;
    private string _helperName = DefaultHelperName;

    public HostOverlayModel(IAnchorResolver? resolver = null, Func<DateTime>? utcNow = null)
    {
        _resolver = resolver ?? new ScreenSpaceResolver();
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public event Action? Changed;

    /// <summary>
    /// True while the consent dialog is open. Consent precedes approval, so no annotation can exist then; this
    /// is a second guard (ADR-002 B3): while it returns true nothing is built, so nothing is drawn over the dialog.
    /// </summary>
    public Func<bool>? IsConsentOpen { get; set; }

    private IOverlaySession? Session { get { lock (_gate) return _session; } }

    /// <summary>True while a session is attached and still approved: the overlay may exist. Otherwise it is closed.</summary>
    public bool IsActive => Session is { IsApproved: true };

    /// <summary>Host-local. Default visible; reset to visible whenever a session ends.</summary>
    public bool IsVisible { get { lock (_gate) return _visible; } }

    public string HelperName
    {
        get { lock (_gate) return _helperName; }
        set { lock (_gate) _helperName = string.IsNullOrWhiteSpace(value) ? DefaultHelperName : value.Trim(); Raise(); }
    }

    /// <summary>The viewing badge, in the same coordinate space as the screens passed to <see cref="Build"/>.</summary>
    public ScreenRect? BadgeBounds
    {
        get { lock (_gate) return _badge; }
        set { lock (_gate) _badge = value; Raise(); }
    }

    /// <summary>The "Helper is drawing" indicator: marks exist, whether or not the host has hidden them.</summary>
    public bool HelperIsDrawing => Session is { IsApproved: true } s && s.Annotations.Count > 0;

    public bool IsFrozen => Session is { IsApproved: true } s && s.Freeze.IsFrozen;

    /// <summary>Text for the freeze indicator in the badge area, or null when not frozen.</summary>
    public string? FreezeIndicatorText
    {
        get
        {
            if (Session is not { IsApproved: true } s) return null;
            var f = s.Freeze;
            if (!f.IsFrozen) return null;
            return f.Initiator == ParticipantRole.Host ? "Picture is frozen" : FrozenText;
        }
    }

    /// <summary>True while any laser mark exists, so the view keeps redrawing to run the fade.</summary>
    public bool HasLaser => Session is { } s && s.Annotations.Snapshot().Any(a => a.IsEphemeral);

    /// <summary>Starts following an approved session. Any previous one is dropped first, and the hide toggle starts visible.</summary>
    public void Attach(IOverlaySession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        Detach();
        lock (_gate) { _session = session; _visible = true; _laserSeen.Clear(); }
        session.AnnotationsChanged += OnBoard;
        session.FreezeChanged += OnFreeze;
        session.Disconnected += Reset;
        Raise();
    }

    /// <summary>Disconnect, stop or a new approval: forget the session, show again by default, and let the view close.</summary>
    public void Reset()
    {
        Detach();
        lock (_gate) { _visible = true; _laserSeen.Clear(); }
        Raise();
    }

    public void Dispose() => Detach();

    private void Detach()
    {
        IOverlaySession? old;
        lock (_gate) { old = _session; _session = null; }
        if (old == null) return;
        old.AnnotationsChanged -= OnBoard;
        old.FreezeChanged -= OnFreeze;
        old.Disconnected -= Reset;
    }

    private void OnBoard() => Raise();
    private void OnFreeze(FreezeState _) => Raise();
    private void Raise() => Changed?.Invoke();

    /// <summary>Stops drawing on this screen only. The shared board is untouched and the viewer sees nothing change on its copy.</summary>
    public void Hide() => SetVisible(false);
    public void Show() => SetVisible(true);

    private void SetVisible(bool visible)
    {
        IOverlaySession? s;
        lock (_gate)
        {
            if (_visible == visible) return;
            _visible = visible;
            s = _session;
        }
        try
        {
            s?.Timeline.Append(SessionEventSource.Host, SessionEventKind.OverlayVisibilityChanged, SessionEventSeverity.Info,
                SessionEventSensitivity.Public, visible ? "Drawings shown on the host screen" : "Drawings hidden on the host screen");
        }
        catch { /* the timeline must never break the UI */ }
        Raise();
    }

    /// <summary>Records a Warning on the attached session's timeline (for example, native overlay protections that failed).</summary>
    public void LogWarning(string message)
    {
        try
        {
            Session?.Timeline.Append(SessionEventSource.Host, SessionEventKind.HandlerError, SessionEventSeverity.Warning,
                SessionEventSensitivity.Public, message);
        }
        catch { /* the timeline must never break the UI */ }
    }

    /// <summary>Removes every annotation, for both peers (HostSession logs it and sends the clear-all).</summary>
    public Task<ApplyResult> ClearAll() =>
        Session is { } s ? s.ClearAllAnnotations() : Task.FromResult(ApplyResult.Rejected_Unavailable);

    /// <summary>The host ends a shared freeze.</summary>
    public Task<ApplyResult> Unfreeze() =>
        Session is { } s ? s.SetFreeze(false) : Task.FromResult(ApplyResult.Rejected_Unavailable);

    /// <summary>
    /// The frames to draw, one per captured screen rect. Empty when there is no approved session, the host hid
    /// the drawings, or there is nothing to draw (so no frame or label lingers on an empty screen).
    /// </summary>
    public IReadOnlyList<OverlayFrame> Build(IReadOnlyList<ScreenRect> screens)
    {
        IOverlaySession? s; bool visible; ScreenRect? badge; string name;
        lock (_gate) { s = _session; visible = _visible; badge = _badge; name = _helperName; }
        if (s is not { IsApproved: true } || !visible) return Array.Empty<OverlayFrame>();
        if (IsConsentOpen?.Invoke() == true) return Array.Empty<OverlayFrame>();

        var snapshot = s.Annotations.Snapshot();
        if (snapshot.Count == 0) return Array.Empty<OverlayFrame>();

        var now = _utcNow();
        var live = new List<(Annotation A, double Opacity)>(snapshot.Count);
        lock (_gate)
        {
            var present = new HashSet<Guid>();
            foreach (var a in snapshot)
            {
                if (!a.IsEphemeral) { live.Add((a, 1)); continue; }
                present.Add(a.Id);
                if (!_laserSeen.TryGetValue(a.Id, out var first)) _laserSeen[a.Id] = first = now;
                var age = now - first;
                if (age >= LaserHold + LaserFade) continue;
                live.Add((a, age <= LaserHold ? 1 : 1 - (age - LaserHold).TotalMilliseconds / LaserFade.TotalMilliseconds));
            }
            foreach (var id in _laserSeen.Keys.Where(k => !present.Contains(k)).ToList()) _laserSeen.Remove(id);
        }
        if (live.Count == 0) return Array.Empty<OverlayFrame>();

        var label = $"Drawn by {name}";
        var frames = new List<OverlayFrame>(screens.Count);
        foreach (var screen in screens)
        {
            ScreenRect? exclusion = badge is { } b ? Inflate(b, BadgeMargin) : null;
            if (exclusion is { } e && !Intersects(e, screen)) exclusion = null;

            var marks = new List<OverlayMark>(live.Count);
            foreach (var (a, opacity) in live)
            {
                var pts = new List<(double X, double Y)>(a.Points.Count);
                foreach (var p in a.Points) pts.Add(_resolver.Resolve(a, p, screen));
                if (exclusion is { } ex && pts.Count > 0 && pts.TrueForAll(p => Contains(ex, p))) continue; // entirely under the badge
                marks.Add(new OverlayMark(a.Id, a.Shape, a.ColorIndex, Math.Clamp((double)a.WidthPx, 1, 16), pts, a.Text ?? "", opacity));
            }
            frames.Add(new OverlayFrame(screen, marks, exclusion, label));
        }
        return frames;
    }

    public static ScreenRect Inflate(ScreenRect r, double by) => new(r.X - by, r.Y - by, r.Width + 2 * by, r.Height + 2 * by);

    public static bool Contains(ScreenRect r, (double X, double Y) p) =>
        p.X >= r.X && p.X <= r.X + r.Width && p.Y >= r.Y && p.Y <= r.Y + r.Height;

    private static bool Intersects(ScreenRect a, ScreenRect b) =>
        a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height;
}
