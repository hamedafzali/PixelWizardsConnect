/// Turns viewer gestures into AnnotationOp messages. Pure Dart.
///
/// The viewer draws only annotations. Nothing here (or anywhere in the mobile
/// viewer) builds an input message (types 20-26); every message is sent through
/// `CollabSession`.
library;

import 'dart:math';

import '../protocol/protocol.dart';

/// Viewer tools (DESIGN-SYSTEM 6c.5). Letters are keyboard-shortcut hints only.
enum ViewerTool {
  pan('Pan', null),
  pen('Pen', 'P'),
  arrow('Arrow', 'A'),
  box('Box', 'R'),
  oval('Oval', 'E'),
  text('Text', 'T'),
  laser('Laser', 'L');

  const ViewerTool(this.label, this.shortcut);
  final String label;
  final String? shortcut;

  bool get draws => this != ViewerTool.pan;

  int? get shape => switch (this) {
        ViewerTool.pan => null,
        ViewerTool.pen => AnnotationShape.stroke,
        ViewerTool.arrow => AnnotationShape.arrow,
        ViewerTool.box => AnnotationShape.rectangle,
        ViewerTool.oval => AnnotationShape.ellipse,
        ViewerTool.text => AnnotationShape.text,
        ViewerTool.laser => AnnotationShape.laser,
      };
}

/// The six palette colours, by wire `colorIndex` (tokens annotation0..5).
const int paletteSize = CollabLimits.colorCount;

/// Longest text label a viewer may place.
const int maxAnnotationTextChars = CollabLimits.maxTextChars;

/// Stroke width in pixels sent on the wire.
const int annotationWidthPx = 4;

/// Collects one gesture at a time and produces the message to send.
final class AnnotationComposer {
  AnnotationComposer({Random? random, this.frame = const WireFrameRef(0, RefKind.rtpTimestamp, 0)})
      : _random = random ?? Random.secure();

  final Random _random;
  final WireFrameRef frame;

  ViewerTool tool = ViewerTool.pan;
  int colorIndex = 0;

  final List<AnnotationPoint> _points = [];
  AnnotationPoint? _textAnchor;

  /// The in-progress shape for local preview, or empty.
  List<AnnotationPoint> get draftPoints => List.unmodifiable(_points);
  AnnotationPoint? get textAnchor => _textAnchor;
  bool get hasDraft => _points.isNotEmpty;

  static AnnotationPoint _clamp(AnnotationPoint p) => AnnotationPoint(
      p.x.isNaN ? 0 : p.x.clamp(0.0, 1.0), p.y.isNaN ? 0 : p.y.clamp(0.0, 1.0));

  WireId newId() => WireId([for (var i = 0; i < 16; i++) _random.nextInt(256)]);

  void selectColor(int index) {
    if (index < 0 || index >= paletteSize) return;
    colorIndex = index;
  }

  void selectTool(ViewerTool t) {
    tool = t;
    cancel();
  }

  void cancel() {
    _points.clear();
    _textAnchor = null;
  }

  /// A finger went down at a normalised point. Text and Pan do not start a
  /// stroke; Text uses [placeText].
  void begin(AnnotationPoint p) {
    if (!tool.draws || tool == ViewerTool.text) return;
    _points
      ..clear()
      ..add(_clamp(p));
  }

  void update(AnnotationPoint p) {
    if (_points.isEmpty) return;
    final q = _clamp(p);
    switch (tool) {
      case ViewerTool.pen || ViewerTool.laser:
        final last = _points.last;
        final dx = q.x - last.x;
        final dy = q.y - last.y;
        // Skip sub-pixel noise and stay inside the 4096-point bound.
        if (dx * dx + dy * dy < 1e-6 || _points.length >= CollabLimits.maxPoints) {
          return;
        }
        _points.add(q);
      case ViewerTool.arrow || ViewerTool.box || ViewerTool.oval:
        if (_points.length == 1) {
          _points.add(q);
        } else {
          _points[1] = q;
        }
      default:
        break;
    }
  }

  /// The finger lifted. Returns the add message, or null when the gesture was
  /// too small to be a shape.
  AnnotationOpMessage? end() {
    final shape = tool.shape;
    final pts = List<AnnotationPoint>.of(_points);
    _points.clear();
    if (shape == null || tool == ViewerTool.text || pts.isEmpty) return null;
    final isLine = tool == ViewerTool.pen || tool == ViewerTool.laser;
    if (!isLine && pts.length < 2) return null;
    if (isLine && pts.length == 1) pts.add(pts.first);
    return _build(shape, pts, '');
  }

  /// Text tool: a tap places the anchor and opens the inline field.
  void placeText(AnnotationPoint p) {
    if (tool != ViewerTool.text) return;
    _textAnchor = _clamp(p);
  }

  /// Done in the inline field. Empty or whitespace-only text is discarded.
  AnnotationOpMessage? commitText(String text) {
    final anchor = _textAnchor;
    _textAnchor = null;
    if (anchor == null) return null;
    final t = text.trim();
    if (t.isEmpty) return null;
    final clipped = String.fromCharCodes(t.runes.take(maxAnnotationTextChars));
    return _build(AnnotationShape.text, [anchor], clipped);
  }

  AnnotationOpMessage _build(int shape, List<AnnotationPoint> pts, String text) =>
      AnnotationOpMessage(
        op: AnnotationOpKind.add,
        id: newId(),
        authorRole: CollabRole.viewer,
        frame: frame,
        shape: shape,
        colorIndex: colorIndex,
        widthPx: annotationWidthPx,
        ephemeral: shape == AnnotationShape.laser,
        points: pts,
        text: text,
      );
}
