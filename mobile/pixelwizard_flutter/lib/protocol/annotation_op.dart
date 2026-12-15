import 'dart:typed_data';

import 'byte_io.dart';
import 'collab_wire.dart';

enum AnnotationOpKind {
  add(1),
  update(2),
  remove(3),
  clearAll(4);

  const AnnotationOpKind(this.value);
  final int value;
}

/// Annotation shapes: 1 stroke, 2 arrow, 3 rectangle, 4 ellipse, 5 text, 6 laser.
abstract final class AnnotationShape {
  static const int stroke = 1;
  static const int arrow = 2;
  static const int rectangle = 3;
  static const int ellipse = 4;
  static const int text = 5;
  static const int laser = 6;
}

/// A normalised (0..1) point on the referenced frame.
final class AnnotationPoint {
  const AnnotationPoint(this.x, this.y);
  final double x;
  final double y;

  @override
  bool operator ==(Object other) =>
      other is AnnotationPoint && other.x == x && other.y == y;

  @override
  int get hashCode => Object.hash(x, y);
}

/// AnnotationOp (type 90). Remove carries only `[op][id]`, clear-all only `[op]`.
final class AnnotationOpMessage {
  const AnnotationOpMessage({
    required this.op,
    this.id,
    this.authorRole,
    this.frame = WireFrameRef.zero,
    this.shape = 0,
    this.colorIndex = 0,
    this.widthPx = 0,
    this.ephemeral = false,
    this.pose,
    this.points = const [],
    this.text = '',
  });

  const AnnotationOpMessage.clearAll() : this(op: AnnotationOpKind.clearAll);

  AnnotationOpMessage.remove(WireId id)
      : this(op: AnnotationOpKind.remove, id: id);

  static const String _name = 'AnnotationOp';

  final AnnotationOpKind op;
  final WireId? id;
  final CollabRole? authorRole;
  final WireFrameRef frame;
  final int shape;
  final int colorIndex;
  final int widthPx;

  /// flags bit1. Shape 6 (laser) is always ephemeral on the wire.
  final bool ephemeral;

  /// 16 transform floats then 4 intrinsics, or null (flags bit0 clear).
  final List<double>? pose;
  final List<AnnotationPoint> points;
  final String text;

  Uint8List encode() {
    final w = ByteWriter()..u8(op.value);
    if (op == AnnotationOpKind.clearAll) return w.toBytes();
    final id = this.id;
    if (id == null) throw bad(_name, 'id required');
    writeId(w, id);
    if (op == AnnotationOpKind.remove) return w.toBytes();

    final role = authorRole;
    if (role == null) throw bad(_name, 'author role required');
    if (!frame.isValidKind) {
      throw bad(_name, 'unknown frame ref kind ${frame.refKind}');
    }
    _validateBody(shape, colorIndex, points.length, text, pose);

    w.u8(role.value);
    writeFrameRef(w, frame);
    w
      ..u8(shape)
      ..u8(colorIndex)
      ..u8(widthPx)
      ..u8((pose != null ? 1 : 0) | (ephemeral || shape == 6 ? 2 : 0));
    pose?.forEach(w.f32);
    w.u16(points.length);
    for (final p in points) {
      if (!_inRange(p.x) || !_inRange(p.y)) {
        throw bad(_name, 'coordinates must be finite and within 0..1');
      }
      w
        ..f32(p.x)
        ..f32(p.y);
    }
    writeString16(
        w, text, CollabLimits.maxTextBytes, CollabLimits.maxTextChars, '$_name text');
    return w.toBytes();
  }

  static bool _inRange(double v) => v.isFinite && v >= 0 && v <= 1;

  static void _validateBody(
      int shape, int color, int pointCount, String text, List<double>? pose) {
    if (shape < 1 || shape > 6) throw bad(_name, 'unknown shape $shape');
    if (color < 0 || color >= CollabLimits.colorCount) {
      throw bad(_name, 'colorIndex $color is outside the palette');
    }
    if (pointCount > CollabLimits.maxPoints) {
      throw bad(_name, '$pointCount points exceeds ${CollabLimits.maxPoints}');
    }
    if (shape == AnnotationShape.text && pointCount != 1) {
      throw bad(_name, 'a text shape has exactly one point');
    }
    if (shape == AnnotationShape.laser && pointCount < 1) {
      throw bad(_name, 'a laser has at least one point');
    }
    if (shape != AnnotationShape.text && text.isNotEmpty) {
      throw bad(_name, 'text is only allowed on the text shape');
    }
    if (pose != null && pose.length != CollabLimits.poseFloats) {
      throw bad(_name, 'pose must have 20 floats');
    }
  }

  static AnnotationOpMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final opByte = r.u8('$_name op');
    if (opByte < 1 || opByte > 4) throw bad(_name, 'unknown op $opByte');
    final op = AnnotationOpKind.values[opByte - 1];
    if (op == AnnotationOpKind.clearAll) {
      r.expectEnd(_name);
      return const AnnotationOpMessage.clearAll();
    }
    final id = readId(r, _name);
    if (op == AnnotationOpKind.remove) {
      r.expectEnd(_name);
      return AnnotationOpMessage.remove(id);
    }

    final roleByte = r.u8('$_name authorRole');
    final role = CollabRole.parse(roleByte, _name);
    final frame = readFrameRef(r, _name);
    r.need(4, '$_name shape/color/width/flags');
    final shape = r.u8('$_name shape');
    if (shape < 1 || shape > 6) throw bad(_name, 'unknown shape $shape');
    final color = r.u8('$_name colorIndex');
    if (color >= CollabLimits.colorCount) {
      throw bad(_name, 'colorIndex $color is outside the palette');
    }
    final width = r.u8('$_name widthPx');
    final flags = r.u8('$_name flags');
    if ((flags & ~3) != 0) {
      throw bad(_name, 'reserved flag bits set (0x${flags.toRadixString(16)})');
    }
    List<double>? pose;
    if ((flags & 1) != 0) {
      r.need(CollabLimits.poseFloats * 4, '$_name pose');
      pose = [for (var i = 0; i < CollabLimits.poseFloats; i++) r.f32('pose')];
    }
    final count = r.u16('$_name pointCount');
    if (count > CollabLimits.maxPoints) {
      throw bad(_name, 'pointCount $count exceeds ${CollabLimits.maxPoints}');
    }
    r.need(count * 8, '$_name points');
    final points = <AnnotationPoint>[];
    for (var i = 0; i < count; i++) {
      final x = r.f32('$_name x');
      final y = r.f32('$_name y');
      if (!_inRange(x) || !_inRange(y)) {
        throw bad(_name, 'coordinates must be finite and within 0..1');
      }
      points.add(AnnotationPoint(x, y));
    }
    if (shape == AnnotationShape.text && count != 1) {
      throw bad(_name, 'a text shape has exactly one point');
    }
    if (shape == AnnotationShape.laser && count < 1) {
      throw bad(_name, 'a laser has at least one point');
    }
    final text = readString16(
        r, CollabLimits.maxTextBytes, CollabLimits.maxTextChars, '$_name text');
    if (shape != AnnotationShape.text && text.isNotEmpty) {
      throw bad(_name, 'text is only allowed on the text shape');
    }
    r.expectEnd(_name);
    return AnnotationOpMessage(
      op: op,
      id: id,
      authorRole: role,
      frame: frame,
      shape: shape,
      colorIndex: color,
      widthPx: width,
      ephemeral: (flags & 2) != 0 || shape == AnnotationShape.laser,
      pose: pose,
      points: points,
      text: text,
    );
  }
}
