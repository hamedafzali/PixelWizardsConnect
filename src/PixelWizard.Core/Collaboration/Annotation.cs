using System.Text;

namespace PixelWizard.Core.Collaboration;

public enum ParticipantRole : byte { Host = 1, Viewer = 2 }

public enum AnnotationShape : byte { Stroke = 1, Arrow = 2, Rectangle = 3, Ellipse = 4, Text = 5, Laser = 6 }

/// <summary>Limits shared by the board, the book and the wire format (ADR-002 B3).</summary>
public static class CollaborationLimits
{
    public const int PaletteSize = 6;
    public const int MaxPoints = 4096;
    public const int MaxTextChars = 120;
    public const int MaxLabelChars = 80;
    public const int MaxNoteChars = 2000;
    public const int MaxAnnotations = 1024;
    public const int MaxBookmarks = 1024;

    public static bool IsValidColorIndex(byte index) => index < PaletteSize;

    /// <summary>Counts Unicode code points (the unit the wire limits use), not UTF-16 units.</summary>
    public static int CharCount(string s)
    {
        int n = 0;
        foreach (var _ in s.EnumerateRunes()) n++;
        return n;
    }
}

/// <summary>
/// A vector annotation against a frame (never rasterized into video). Points are normalized 0..1 of the
/// referenced frame. The laser shape is ephemeral: it lives on the board for rendering but is never persisted.
/// </summary>
public sealed record Annotation(
    Guid Id,
    ParticipantRole Author,
    FrameRef Frame,
    AnnotationShape Shape,
    byte ColorIndex,
    byte WidthPx,
    Pose? Pose,
    IReadOnlyList<(float X, float Y)> Points,
    string Text)
{
    public bool IsEphemeral => Shape == AnnotationShape.Laser;

    /// <summary>Why this annotation is not acceptable, or null when well-formed.</summary>
    public string? Validate()
    {
        if (!Enum.IsDefined(Author)) return "author role";
        if (!Enum.IsDefined(Shape)) return "shape";
        if (!Frame.IsValid) return "frame ref";
        if (!CollaborationLimits.IsValidColorIndex(ColorIndex)) return "color index";
        if (Points is null || Points.Count > CollaborationLimits.MaxPoints) return "point count";
        if (Shape == AnnotationShape.Text && Points.Count != 1) return "text anchor";
        if (Shape == AnnotationShape.Laser && Points.Count < 1) return "laser points";
        foreach (var (x, y) in Points)
            if (!(float.IsFinite(x) && float.IsFinite(y) && x >= 0f && x <= 1f && y >= 0f && y <= 1f)) return "coordinate";
        var text = Text ?? "";
        if (Shape != AnnotationShape.Text && text.Length != 0) return "text on non-text shape";
        if (CollaborationLimits.CharCount(text) > CollaborationLimits.MaxTextChars) return "text length";
        if (Encoding.UTF8.GetByteCount(text) > 480) return "text bytes";
        return null;
    }
}

public readonly record struct ScreenRect(double X, double Y, double Width, double Height);

/// <summary>Maps an annotation's normalized point into a render target (ADR-001 constraint 2).</summary>
public interface IAnchorResolver
{
    (double X, double Y) Resolve(Annotation a, (float X, float Y) normalized, ScreenRect target);
}

/// <summary>The only resolver: normalized 0..1 into the target rect. Ignores <see cref="Annotation.Pose"/>.</summary>
public sealed class ScreenSpaceResolver : IAnchorResolver
{
    public (double X, double Y) Resolve(Annotation a, (float X, float Y) normalized, ScreenRect target) =>
        (target.X + normalized.X * target.Width, target.Y + normalized.Y * target.Height);
}
