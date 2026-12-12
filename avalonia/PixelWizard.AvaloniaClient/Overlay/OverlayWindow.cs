using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using PixelWizard.Core.Collaboration;

namespace PixelWizard.AvaloniaClient.Overlay;

/// <summary>
/// Draws one <see cref="OverlayFrame"/>: vector primitives only, every mark with a dark halo, one fixed
/// font for text, a teal frame and a fixed "Drawn by ..." label. No images, no controls, no hit testing.
/// UI thread only (Avalonia enforces this for Render).
/// </summary>
internal sealed class OverlayCanvas : Control
{
    private OverlayFrame? _frame;
    private double _scale = 1;

    public OverlayCanvas() { IsHitTestVisible = false; Focusable = false; }

    public void SetFrame(OverlayFrame? frame, double scale)
    {
        _frame = frame;
        _scale = scale <= 0 ? 1 : scale;
        InvalidateVisual();
    }

    private static Color Argb(uint v) => Color.FromUInt32(v);

    // Global physical pixels -> this window's DIPs.
    private Point Local(OverlayFrame f, (double X, double Y) p) => new((p.X - f.Screen.X) / _scale, (p.Y - f.Screen.Y) / _scale);

    private Rect LocalRect(OverlayFrame f, ScreenRect r) =>
        new((r.X - f.Screen.X) / _scale, (r.Y - f.Screen.Y) / _scale, r.Width / _scale, r.Height / _scale);

    public override void Render(DrawingContext ctx)
    {
        if (_frame is not { } f) return;
        var full = new Rect(0, 0, f.Screen.Width / _scale, f.Screen.Height / _scale);

        IDisposable? clip = null;
        if (f.Exclusion is { } ex)
        {
            var hole = new RectangleGeometry(LocalRect(f, ex));
            clip = ctx.PushGeometryClip(new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), hole));
        }

        // Thin frame around the shared screen area: marks the whole surface as "remote".
        var t = AnnotationPalette.FrameThickness;
        ctx.DrawRectangle(null, new Pen(new SolidColorBrush(Argb(AnnotationPalette.Frame)), t),
            new Rect(t / 2, t / 2, Math.Max(0, full.Width - t), Math.Max(0, full.Height - t)));

        foreach (var m in f.Marks) DrawMark(ctx, f, m);
        clip?.Dispose();

        DrawLabel(ctx, f, full);
    }

    private void DrawMark(DrawingContext ctx, OverlayFrame f, OverlayMark m)
    {
        var pts = new List<Point>(m.Points.Count);
        foreach (var p in m.Points) pts.Add(Local(f, p));
        if (pts.Count == 0) return;

        double w = m.WidthPx / _scale;
        var color = Argb(AnnotationPalette.ColorFor(m.ColorIndex));
        var halo = Argb(AnnotationPalette.Halo);
        using var _ = ctx.PushOpacity(Math.Clamp(m.Opacity, 0, 1));
        Pen Mk(double extra) => new(new SolidColorBrush(extra > 0 ? halo : color), w + extra, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        switch (m.Shape)
        {
            case AnnotationShape.Laser:
            {
                var c = pts[^1];
                ctx.DrawEllipse(new SolidColorBrush(halo), null, c, 12, 12);
                ctx.DrawEllipse(new SolidColorBrush(color), null, c, 8, 8);
                break;
            }
            case AnnotationShape.Text:
                DrawText(ctx, m.Text, pts[0], color, halo);
                break;
            default:
                foreach (var extra in new[] { AnnotationPalette.HaloExtra, 0.0 })
                    DrawGeometry(ctx, m.Shape, pts, Mk(extra));
                break;
        }
    }

    internal static void DrawGeometry(DrawingContext ctx, AnnotationShape shape, List<Point> pts, Pen pen)
    {
        switch (shape)
        {
            case AnnotationShape.Stroke:
                if (pts.Count == 1) { ctx.DrawEllipse(pen.Brush, null, pts[0], pen.Thickness / 2, pen.Thickness / 2); break; }
                var g = new StreamGeometry();
                using (var c = g.Open())
                {
                    c.BeginFigure(pts[0], false);
                    for (int i = 1; i < pts.Count; i++) c.LineTo(pts[i]);
                    c.EndFigure(false);
                }
                ctx.DrawGeometry(null, pen, g);
                break;
            case AnnotationShape.Arrow when pts.Count >= 2:
            {
                var a = pts[0]; var b = pts[^1];
                ctx.DrawLine(pen, a, b);
                var d = b - a; double len = Math.Sqrt(d.X * d.X + d.Y * d.Y);
                if (len < 1) break;
                var u = new Vector(d.X / len, d.Y / len);
                double head = Math.Max(12, pen.Thickness * 4);
                foreach (double ang in new[] { 2.6, -2.6 })
                {
                    double cos = Math.Cos(ang), sin = Math.Sin(ang);
                    var r = new Vector(u.X * cos - u.Y * sin, u.X * sin + u.Y * cos);
                    ctx.DrawLine(pen, b, b + r * head);
                }
                break;
            }
            case AnnotationShape.Rectangle when pts.Count >= 2:
                ctx.DrawRectangle(null, pen, new Rect(pts[0], pts[^1]));
                break;
            case AnnotationShape.Ellipse when pts.Count >= 2:
            {
                var r = new Rect(pts[0], pts[^1]);
                ctx.DrawEllipse(null, pen, r.Center, r.Width / 2, r.Height / 2);
                break;
            }
        }
    }

    private static readonly Typeface AnnotationFace = new(AnnotationPalette.FontFamily, FontStyle.Normal, FontWeight.SemiBold);

    internal static void DrawText(DrawingContext ctx, string text, Point at, Color color, Color halo)
    {
        if (text.Length == 0) return;
        // Plain text only: no markup, no links, one fixed face and size.
        var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            AnnotationFace, AnnotationPalette.AnnotationFontSize, new SolidColorBrush(color));
        var geo = ft.BuildGeometry(at);
        if (geo != null) ctx.DrawGeometry(null, new Pen(new SolidColorBrush(halo), 4, lineJoin: PenLineJoin.Round), geo);
        ctx.DrawText(ft, at);
    }

    private void DrawLabel(DrawingContext ctx, OverlayFrame f, Rect full)
    {
        var ft = new FormattedText(f.Label, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(AnnotationPalette.FontFamily, FontStyle.Normal, FontWeight.SemiBold), AnnotationPalette.LabelFontSize,
            new SolidColorBrush(Argb(AnnotationPalette.LabelText)));
        double padX = 8, padY = 4, margin = 6;
        double w = ft.Width + 2 * padX, h = ft.Height + 2 * padY;
        var box = new Rect(margin, full.Height - h - margin, w, h);       // bottom-left, away from the top-right badge
        if (f.Exclusion is { } ex && LocalRect(f, ex).Intersects(box))
            box = new Rect(full.Width - w - margin, full.Height - h - margin, w, h);
        ctx.DrawRectangle(new SolidColorBrush(Argb(AnnotationPalette.LabelBackground)), null, box, 6, 6);
        ctx.DrawText(ft, new Point(box.X + padX, box.Y + padY));
    }
}

/// <summary>
/// A transparent, borderless, topmost window covering one captured screen. It is never activated, has no taskbar
/// entry, and is made click-through and capture-excluded natively BEFORE its first show (see <see cref="OverlayWindowGuard"/>).
/// </summary>
internal sealed class OverlayWindow : Window
{
    private readonly OverlayCanvas _canvas = new();
    private readonly PixelRect _bounds;

    public OverlayWindow(PixelRect screenBounds)
    {
        _bounds = screenBounds;
        SystemDecorations = SystemDecorations.None;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        CanResize = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "";
        Content = _canvas;
        Position = screenBounds.Position;
    }

    public void Update(OverlayFrame frame)
    {
        double scale = RenderScaling;
        Width = _bounds.Width / scale;
        Height = _bounds.Height / scale;
        Position = _bounds.Position;
        _canvas.SetFrame(frame, scale);
    }

    public IntPtr NativeHandle => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;

    public PixelRect ScreenBounds => _bounds;
}
