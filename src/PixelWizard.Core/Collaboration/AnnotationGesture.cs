namespace PixelWizard.Core.Collaboration;

/// <summary>The viewer's active tool. Pointer is the default and is the only one that reaches the host's input.</summary>
public enum AnnotationTool : byte { Pointer = 0, Stroke, Arrow, Rectangle, Ellipse, Text, Laser }

/// <summary>Where a pointer event goes. Drawing never produces remote input.</summary>
public enum PointerRoute : byte { None = 0, Remote, Draw }

/// <summary>The three stroke widths (thin, medium, thick), in pixels on the wire.</summary>
public static class AnnotationWidths
{
    public static readonly byte[] Values = { 2, 4, 8 };
}

public static class AnnotationToolExtensions
{
    public static AnnotationShape? ToShape(this AnnotationTool tool) => tool switch
    {
        AnnotationTool.Stroke => AnnotationShape.Stroke,
        AnnotationTool.Arrow => AnnotationShape.Arrow,
        AnnotationTool.Rectangle => AnnotationShape.Rectangle,
        AnnotationTool.Ellipse => AnnotationShape.Ellipse,
        AnnotationTool.Text => AnnotationShape.Text,
        AnnotationTool.Laser => AnnotationShape.Laser,
        _ => null,
    };
}

/// <summary>What the toolbar needs from the session. Implemented over the viewer session; faked in tests.</summary>
public interface IAnnotationSink
{
    Task<ApplyResult> AddAsync(Annotation annotation);
    Task<ApplyResult> RemoveAsync(Guid id);
    Task<ApplyResult> ClearAllAsync();
}

/// <summary>
/// One drawing gesture in screen pixels, turned into a normalized <see cref="Annotation"/>. Pure: no UI, no session.
/// The caller passes the rect the remote image occupies on screen, the same mapping remote input uses.
/// </summary>
public sealed class AnnotationGesture
{
    private readonly AnnotationShape _shape;
    private readonly byte _color, _width;
    private readonly FrameRef _frame;
    private readonly Func<Guid> _newId;
    private readonly List<(float X, float Y)> _points = new();
    private ScreenRect _rect;
    private (float X, float Y)? _anchor;

    public AnnotationGesture(AnnotationShape shape, byte colorIndex, byte widthPx, FrameRef frame, Func<Guid>? newId = null)
    {
        _shape = shape; _color = colorIndex; _width = widthPx; _frame = frame;
        _newId = newId ?? Guid.NewGuid;
    }

    public bool IsActive { get; private set; }

    /// <summary>The text tool has been placed and waits for its text.</summary>
    public bool AwaitingText { get; private set; }

    /// <summary>Anchor of the pending text, normalized.</summary>
    public (float X, float Y)? TextAnchor => AwaitingText ? _anchor : null;

    /// <summary>The mark so far, for drawing a live preview. Null when nothing is in progress.</summary>
    public Annotation? Preview => IsActive && _points.Count > 0 && _shape != AnnotationShape.Text ? Build(_points) : null;

    public static (float X, float Y) Normalize(double x, double y, ScreenRect rect)
    {
        double nx = rect.Width > 0 ? (x - rect.X) / rect.Width : 0;
        double ny = rect.Height > 0 ? (y - rect.Y) / rect.Height : 0;
        return ((float)Math.Clamp(double.IsFinite(nx) ? nx : 0, 0, 1), (float)Math.Clamp(double.IsFinite(ny) ? ny : 0, 0, 1));
    }

    public bool Begin(double x, double y, ScreenRect imageRect)
    {
        if (imageRect.Width <= 0 || imageRect.Height <= 0) return false;
        _rect = imageRect;
        _points.Clear();
        var p = Normalize(x, y, imageRect);
        IsActive = true;
        if (_shape == AnnotationShape.Text)
        {
            _anchor = p;
            AwaitingText = true;
            return true;
        }
        _points.Add(p);
        return true;
    }

    public void Move(double x, double y)
    {
        if (!IsActive || AwaitingText) return;
        var p = Normalize(x, y, _rect);
        switch (_shape)
        {
            case AnnotationShape.Stroke:
            case AnnotationShape.Laser:
                if (_points.Count < CollaborationLimits.MaxPoints && _points[^1] != p) _points.Add(p);
                break;
            default:
                // Two points: start and the current end.
                if (_points.Count == 1) _points.Add(p); else _points[1] = p;
                break;
        }
    }

    /// <summary>Finishes a shape. Null for a click with no movement and for the text tool (use <see cref="CommitText"/>).</summary>
    public Annotation? End(double x, double y)
    {
        if (!IsActive || AwaitingText) return null;
        Move(x, y);
        IsActive = false;
        bool movement = _shape is AnnotationShape.Stroke or AnnotationShape.Laser
            ? _points.Count >= 2
            : _points.Count == 2 && _points[0] != _points[1];
        if (!movement) { _points.Clear(); return null; }
        var result = Build(_points);
        _points.Clear();
        return result;
    }

    /// <summary>Completes the text tool. Trims, caps at the limit, and returns null for empty text.</summary>
    public Annotation? CommitText(string text)
    {
        if (!AwaitingText || _anchor is not { } anchor) return null;
        var t = LimitText(text ?? "").Trim();
        AwaitingText = false; IsActive = false;
        if (t.Length == 0) return null;
        return new Annotation(_newId(), ParticipantRole.Viewer, _frame, AnnotationShape.Text, _color, _width, null,
            new[] { anchor }, t);
    }

    public void Cancel() { IsActive = false; AwaitingText = false; _points.Clear(); }

    /// <summary>Truncates to the text limit, counted in code points like the wire.</summary>
    public static string LimitText(string text)
    {
        if (CollaborationLimits.CharCount(text) <= CollaborationLimits.MaxTextChars) return text;
        var sb = new System.Text.StringBuilder();
        int n = 0;
        foreach (var r in text.EnumerateRunes())
        {
            if (n++ >= CollaborationLimits.MaxTextChars) break;
            sb.Append(r.ToString());
        }
        return sb.ToString();
    }

    private Annotation Build(List<(float X, float Y)> pts) =>
        new(_newId(), ParticipantRole.Viewer, _frame, _shape, _color, _width, null, pts.ToArray(), "");
}
