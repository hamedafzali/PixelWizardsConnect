import 'dart:typed_data';

import 'byte_io.dart';
import 'errors.dart';

/// `StreamKind`: what the pixels are for, not identity (that is `streamId`).
abstract final class StreamKind {
  static const int screen = 1;
  static const int camera = 2;
  static const int overlay = 3;
}

/// Hostile-input caps for decoded images (mirrors the browser viewer): a JPEG can
/// claim any dimensions.
const int maxImageBytes = 32 * 1024 * 1024;
const int maxRegionSide = 16384;

/// StreamFrame (type 80), Media plane:
/// `[streamId][kind][uint32 seq][int64 captureTicks][x][y][w][h][int32 len][image]`.
final class StreamFrameMessage {
  const StreamFrameMessage({
    required this.streamId,
    required this.kind,
    required this.sequenceNumber,
    required this.captureTimestampTicks,
    required this.x,
    required this.y,
    required this.width,
    required this.height,
    required this.imageData,
  });

  static const String _name = 'StreamFrame';

  final int streamId;
  final int kind;
  final int sequenceNumber;
  final int captureTimestampTicks;
  final int x;
  final int y;
  final int width;
  final int height;
  final Uint8List imageData;

  Uint8List encode() => (ByteWriter()
        ..u8(streamId)
        ..u8(kind)
        ..u32(sequenceNumber)
        ..i64(captureTimestampTicks)
        ..i32(x)
        ..i32(y)
        ..i32(width)
        ..i32(height)
        ..i32(imageData.length)
        ..bytes(imageData))
      .toBytes();

  static StreamFrameMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final streamId = r.u8('$_name streamId');
    final kind = r.u8('$_name kind');
    final seq = r.u32('$_name sequence');
    final ticks = r.i64('$_name captureTicks');
    final x = r.i32('$_name x');
    final y = r.i32('$_name y');
    final width = r.i32('$_name width');
    final height = r.i32('$_name height');
    final length = r.i32('$_name image length');
    if (length < 0 || length > r.remaining) {
      throw InvalidDataException(
          '$_name declared image length $length but ${r.remaining} remain');
    }
    if (length > maxImageBytes) {
      throw const InvalidDataException('StreamFrame image too large');
    }
    if (x < 0 ||
        y < 0 ||
        width <= 0 ||
        height <= 0 ||
        width > maxRegionSide ||
        height > maxRegionSide ||
        x + width > maxRegionSide * 2 ||
        y + height > maxRegionSide * 2) {
      throw const InvalidDataException('StreamFrame image region out of range');
    }
    return StreamFrameMessage(
      streamId: streamId,
      kind: kind,
      sequenceNumber: seq,
      captureTimestampTicks: ticks,
      x: x,
      y: y,
      width: width,
      height: height,
      imageData: r.take(length, '$_name image'),
    );
  }
}
