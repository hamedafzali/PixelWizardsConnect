import 'dart:math' as math;

import 'package:material_ui/material_ui.dart';

import '../protocol/protocol.dart';
import '../session/session.dart';
import '../theme/tokens.g.dart';

/// The six annotation colours by wire `colorIndex` (tokens annotation0..5).
const List<Color> annotationColors = [
  PwColorFixed.annotation0,
  PwColorFixed.annotation1,
  PwColorFixed.annotation2,
  PwColorFixed.annotation3,
  PwColorFixed.annotation4,
  PwColorFixed.annotation5,
];

/// Spoken and visible names for the palette (colour is never the only cue).
const List<String> annotationColorNames = [
  'Orange',
  'Cyan',
  'Magenta',
  'Yellow',
  'Lime',
  'White',
];

/// A screen-space overlay that draws annotations over a preview or a remote
/// video. It is a plain widget above the video: nothing here ever touches the
/// outgoing stream.
class AnnotationLayer extends StatelessWidget {
  const AnnotationLayer({
    super.key,
    required this.annotations,
    this.draft,
    this.draftShape = 0,
    this.draftColor = 0,
  });

  final List<Annotation> annotations;
  final List<AnnotationPoint>? draft;
  final int draftShape;
  final int draftColor;

  @override
  Widget build(BuildContext context) {
    return RepaintBoundary(
      child: CustomPaint(
        painter: _AnnotationPainter(
            annotations, draft ?? const [], draftShape, draftColor),
        child: const SizedBox.expand(),
      ),
    );
  }
}

class _AnnotationPainter extends CustomPainter {
  _AnnotationPainter(this.items, this.draft, this.draftShape, this.draftColor);

  final List<Annotation> items;
  final List<AnnotationPoint> draft;
  final int draftShape;
  final int draftColor;

  @override
  void paint(Canvas canvas, Size size) {
    for (final a in items) {
      final op = a.op;
      _shape(canvas, size, op.shape, op.colorIndex, op.points, op.text);
    }
    if (draft.isNotEmpty) {
      _shape(canvas, size, draftShape, draftColor, draft, '');
    }
  }

  Color _color(int i) => annotationColors[i.clamp(0, annotationColors.length - 1)];

  Offset _o(AnnotationPoint p, Size s) => Offset(p.x * s.width, p.y * s.height);

  void _shape(Canvas canvas, Size size, int shape, int colorIndex,
      List<AnnotationPoint> pts, String text) {
    if (pts.isEmpty) return;
    final color = _color(colorIndex);
    // A dark under-stroke keeps every colour (white, yellow) visible on any scene.
    final halo = Paint()
      ..color = const Color(0xCC000000)
      ..style = PaintingStyle.stroke
      ..strokeWidth = 7
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round;
    final ink = Paint()
      ..color = color
      ..style = PaintingStyle.stroke
      ..strokeWidth = 4
      ..strokeCap = StrokeCap.round
      ..strokeJoin = StrokeJoin.round;

    void both(void Function(Paint) draw) {
      draw(halo);
      draw(ink);
    }

    final first = _o(pts.first, size);
    final last = _o(pts.last, size);
    switch (shape) {
      case AnnotationShape.stroke:
        final path = Path()..moveTo(first.dx, first.dy);
        for (final p in pts.skip(1)) {
          final o = _o(p, size);
          path.lineTo(o.dx, o.dy);
        }
        both((p) => canvas.drawPath(path, p));
      case AnnotationShape.arrow:
        final d = last - first;
        final len = d.distance;
        if (len < 1) return;
        final angle = math.atan2(d.dy, d.dx);
        const head = 18.0;
        final path = Path()
          ..moveTo(first.dx, first.dy)
          ..lineTo(last.dx, last.dy)
          ..moveTo(last.dx, last.dy)
          ..lineTo(last.dx - head * math.cos(angle - 0.5),
              last.dy - head * math.sin(angle - 0.5))
          ..moveTo(last.dx, last.dy)
          ..lineTo(last.dx - head * math.cos(angle + 0.5),
              last.dy - head * math.sin(angle + 0.5));
        both((p) => canvas.drawPath(path, p));
      case AnnotationShape.rectangle:
        final r = Rect.fromPoints(first, last);
        both((p) => canvas.drawRect(r, p));
      case AnnotationShape.ellipse:
        final r = Rect.fromPoints(first, last);
        both((p) => canvas.drawOval(r, p));
      case AnnotationShape.text:
        if (text.isEmpty) return;
        final tp = TextPainter(
          text: TextSpan(
            text: text,
            style: TextStyle(
              color: color,
              fontSize: PwFontSize.n4,
              fontWeight: FontWeight.w700,
              shadows: const [Shadow(blurRadius: 3), Shadow(blurRadius: 6)],
            ),
          ),
          textDirection: TextDirection.ltr,
          maxLines: 3,
        )..layout(maxWidth: size.width * 0.8);
        tp.paint(canvas, first);
      case AnnotationShape.laser:
        canvas.drawCircle(last, 14, Paint()..color = color.withAlpha(90));
        canvas.drawCircle(last, 7, Paint()..color = color);
    }
  }

  @override
  bool shouldRepaint(_AnnotationPainter old) => true;
}
