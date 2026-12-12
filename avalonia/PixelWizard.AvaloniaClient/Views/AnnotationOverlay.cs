using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PixelWizard.AvaloniaClient.Overlay;
using PixelWizard.Core.Collaboration;

namespace PixelWizard.AvaloniaClient.Views;

/// <summary>
/// Draws the shared annotation board over the remote picture: vector marks with the palette colours and a dark halo,
/// positioned by <see cref="ScreenSpaceResolver"/> against the rect the image really occupies. It never takes input
/// (not hit-testable) and only draws on the UI thread.
/// </summary>
internal sealed class AnnotationOverlay : Control
{
    private static readonly ScreenSpaceResolver Resolver = new();

    public AnnotationOverlay() { IsHitTestVisible = false; Focusable = false; }

    /// <summary>The image this overlay sits exactly on top of.</summary>
    public Image? Target { get; set; }

    /// <summary>Marks to draw, read on every render. Set by the view; the overlay holds no state of its own.</summary>
    public Func<IReadOnlyList<Annotation>>? Marks { get; set; }

    /// <summary>The mark being drawn right now, if any.</summary>
    public Func<Annotation?>? Preview { get; set; }

    /// <summary>Where the remote image sits inside <paramref name="img"/> (uniform fit), in the control's own coordinates.</summary>
    internal static ScreenRect ImageRect(Image img)
    {
        if (img.Source == null || img.Bounds.Width <= 0 || img.Bounds.Height <= 0) return default;
        double srcW = img.Source.Size.Width, srcH = img.Source.Size.Height;
        if (srcW <= 0 || srcH <= 0) return default;
        double scale = Math.Min(img.Bounds.Width / srcW, img.Bounds.Height / srcH);
        double w = srcW * scale, h = srcH * scale;
        return new ScreenRect((img.Bounds.Width - w) / 2, (img.Bounds.Height - h) / 2, w, h);
    }

    public override void Render(DrawingContext ctx)
    {
        if (Target is not { } img) return;
        var rect = ImageRect(img);
        if (rect.Width <= 0 || rect.Height <= 0) return;
        using var clip = ctx.PushClip(new Rect(rect.X, rect.Y, rect.Width, rect.Height));
        if (Marks?.Invoke() is { } marks)
            foreach (var m in marks) DrawMark(ctx, m, rect);
        if (Preview?.Invoke() is { } p) DrawMark(ctx, p, rect);
    }

    private static void DrawMark(DrawingContext ctx, Annotation m, ScreenRect rect)
    {
        var pts = new List<Point>(m.Points.Count);
        foreach (var n in m.Points)
        {
            var (x, y) = Resolver.Resolve(m, n, rect);
            pts.Add(new Point(x, y));
        }
        if (pts.Count == 0) return;

        var color = Color.FromUInt32(AnnotationPalette.ColorFor(m.ColorIndex));
        var halo = Color.FromUInt32(AnnotationPalette.Halo);
        double w = m.WidthPx;
        Pen Mk(double extra) => new(new SolidColorBrush(extra > 0 ? halo : color), w + extra, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        switch (m.Shape)
        {
            case AnnotationShape.Laser:
                ctx.DrawEllipse(new SolidColorBrush(halo), null, pts[^1], 12, 12);
                ctx.DrawEllipse(new SolidColorBrush(color), null, pts[^1], 8, 8);
                break;
            case AnnotationShape.Text:
                OverlayCanvas.DrawText(ctx, m.Text, pts[0], color, halo);
                break;
            default:
                foreach (var extra in new[] { AnnotationPalette.HaloExtra, 0.0 })
                    OverlayCanvas.DrawGeometry(ctx, m.Shape, pts, Mk(extra));
                break;
        }
    }
}
