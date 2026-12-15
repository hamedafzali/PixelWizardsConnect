import 'dart:typed_data';

import 'byte_io.dart';
import 'errors.dart';
import 'message_type.dart';
import 'ticks.dart';

/// Size of the fixed frame header: type(1) + ticks(8) + inner length(4).
const int networkHeaderSize = 13;

/// Sanity cap on one frame (and on the TCP outer length), matching the 64 MiB
/// reassembly cap.
const int maxFrameSize = 64 * 1024 * 1024;

/// One logical message: `[type][int64 ticks][int32 len][data]`.
///
/// [type] is null when the type byte is not known to this build; the receiver
/// must then skip the message ([isUnknown]) and carry on.
final class NetworkMessage {
  NetworkMessage({
    required this.typeValue,
    required this.timestampTicks,
    required this.data,
  }) : type = MessageType.fromValue(typeValue);

  /// Builds a message of a known [type]. [ticks] defaults to now.
  factory NetworkMessage.of(MessageType type, Uint8List data, {int? ticks}) =>
      NetworkMessage(
        typeValue: type.value,
        timestampTicks: ticks ?? nowTicks(),
        data: data,
      );

  /// The raw type byte as received.
  final int typeValue;

  /// The recognised type, or null for an unknown one.
  final MessageType? type;

  /// `DateTime.Ticks` timestamp (0001-01-01 epoch, 100 ns).
  final int timestampTicks;

  final Uint8List data;

  bool get isUnknown => type == null;

  /// `[type][ticks][len][data]` (the data-channel frame, no outer length).
  Uint8List encode() {
    if (typeValue < 0 || typeValue > 255) {
      throw const InvalidDataException('message type out of range');
    }
    final w = ByteWriter()
      ..u8(typeValue)
      ..i64(timestampTicks)
      ..i32(data.length)
      ..bytes(data);
    return w.toBytes();
  }

  /// Parses one reassembled frame.
  ///
  /// Throws [InvalidDataException] for a frame shorter than the header or an
  /// inner length that is negative or overruns the buffer (the unrecoverable
  /// "malformed inner length" outcome). An unrecognised type byte is NOT an
  /// error: the result has `type == null`.
  static NetworkMessage decode(Uint8List frame) {
    final r = ByteReader(frame);
    final typeValue = r.u8('NetworkMessage type');
    final ticks = r.i64('NetworkMessage timestamp');
    final length = r.i32('NetworkMessage length');
    if (length < 0 || length > r.remaining) {
      throw InvalidDataException(
          'NetworkMessage declared $length byte(s) but ${r.remaining} remain');
    }
    // Like the .NET and browser decoders, bytes after the declared payload are
    // ignored.
    return NetworkMessage(
      typeValue: typeValue,
      timestampTicks: ticks,
      data: r.take(length, 'NetworkMessage data'),
    );
  }

  /// `[int32 outer length][frame]` for the TCP transport (unused on WebRTC).
  Uint8List encodeTcp() {
    final frame = encode();
    return (ByteWriter()
          ..i32(frame.length)
          ..bytes(frame))
        .toBytes();
  }

  /// Decodes exactly one TCP unit. The outer length must be positive and match
  /// the bytes that follow; a frame shorter than the header is then an
  /// [InvalidDataException].
  static NetworkMessage decodeTcp(Uint8List unit) {
    final r = ByteReader(unit);
    final outer = r.i32('outer length');
    _checkOuter(outer);
    if (outer != r.remaining) {
      throw InvalidDataException(
          'outer length $outer does not match the ${r.remaining} byte(s) that follow');
    }
    return decode(r.take(outer, 'frame'));
  }
}

void _checkOuter(int outer) {
  if (outer <= 0 || outer > maxFrameSize) {
    throw FramingException('bad outer length $outer; stream sync is lost');
  }
}

/// Incremental TCP stream parser: feed arbitrary byte chunks, get whole
/// messages. A bad outer length throws [FramingException] and the stream must
/// be closed.
final class TcpFrameReader {
  final BytesBuilder _buffer = BytesBuilder();

  /// Bytes buffered but not yet forming a whole frame.
  int get pendingBytes => _buffer.length;

  List<NetworkMessage> add(Uint8List chunk) {
    _buffer.add(chunk);
    final out = <NetworkMessage>[];
    final bytes = _buffer.toBytes();
    var offset = 0;
    while (bytes.length - offset >= 4) {
      final outer = ByteData.sublistView(bytes, offset, offset + 4)
          .getInt32(0, Endian.little);
      _checkOuter(outer);
      if (bytes.length - offset - 4 < outer) break;
      out.add(NetworkMessage.decode(
          Uint8List.sublistView(bytes, offset + 4, offset + 4 + outer)));
      offset += 4 + outer;
    }
    _buffer
      ..clear()
      ..add(Uint8List.sublistView(bytes, offset));
    return out;
  }
}
