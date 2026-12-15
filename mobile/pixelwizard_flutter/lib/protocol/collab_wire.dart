import 'dart:typed_data';

import 'byte_io.dart';
import 'errors.dart';
import 'ticks.dart';

/// Shared bounds and primitives for the collaboration messages
/// (docs/PROTOCOL.md "Collaboration and AI messages"). Every length is checked
/// against the bytes that remain AND its stated maximum; every failure is an
/// [InvalidDataException].
abstract final class CollabLimits {
  static const int maxPoints = 4096;
  static const int maxTextBytes = 480;
  static const int maxTextChars = 120;
  static const int maxLabelBytes = 320;
  static const int maxLabelChars = 80;
  static const int maxNoteBytes = 8000;
  static const int maxNoteChars = 2000;
  static const int poseFloats = 20;
  static const int colorCount = 6;
}

/// Author / initiator role byte: 1 = host, 2 = viewer. NOT the Hello role.
enum CollabRole {
  host(1),
  viewer(2);

  const CollabRole(this.value);
  final int value;

  CollabRole get other => this == host ? viewer : host;

  static CollabRole parse(int value, String what) {
    for (final r in CollabRole.values) {
      if (r.value == value) return r;
    }
    throw InvalidDataException('$what: author role $value is not 1 or 2');
  }
}

/// FrameRef kind byte.
abstract final class RefKind {
  static const int streamFrameSequence = 1;
  static const int rtpTimestamp = 2;
}

/// 6-byte FrameRef: `[streamId][refKind][uint32 value]`.
final class WireFrameRef {
  const WireFrameRef(this.streamId, this.refKind, this.value);

  static const WireFrameRef zero = WireFrameRef(0, 0, 0);
  static const int size = 6;

  final int streamId;
  final int refKind;
  final int value;

  bool get isValidKind =>
      refKind == RefKind.streamFrameSequence || refKind == RefKind.rtpTimestamp;

  @override
  bool operator ==(Object other) =>
      other is WireFrameRef &&
      other.streamId == streamId &&
      other.refKind == refKind &&
      other.value == value;

  @override
  int get hashCode => Object.hash(streamId, refKind, value);

  @override
  String toString() => 'FrameRef($streamId/$refKind/$value)';
}

/// 16 opaque id bytes (RFC 4122 order, so they read like the canonical hex).
final class WireId {
  WireId(List<int> bytes) : bytes = Uint8List.fromList(bytes) {
    if (bytes.length != 16) {
      throw const InvalidDataException('id must be 16 bytes');
    }
  }

  /// Parses the canonical `00112233-4455-6677-8899-aabbccddeeff` form.
  factory WireId.parse(String text) {
    final hex = text.replaceAll('-', '');
    if (hex.length != 32) {
      throw const InvalidDataException('id must be 32 hex digits');
    }
    return WireId([
      for (var i = 0; i < 32; i += 2) int.parse(hex.substring(i, i + 2), radix: 16),
    ]);
  }

  final Uint8List bytes;

  @override
  bool operator ==(Object other) {
    if (other is! WireId) return false;
    for (var i = 0; i < 16; i++) {
      if (other.bytes[i] != bytes[i]) return false;
    }
    return true;
  }

  @override
  int get hashCode => Object.hashAll(bytes);

  @override
  String toString() {
    final h = [for (final b in bytes) b.toRadixString(16).padLeft(2, '0')];
    return '${h.sublist(0, 4).join()}-${h.sublist(4, 6).join()}-'
        '${h.sublist(6, 8).join()}-${h.sublist(8, 10).join()}-${h.sublist(10).join()}';
  }
}

InvalidDataException bad(String what, String why) =>
    InvalidDataException('$what: $why');

void checkRoleByte(int role, String what) {
  if (role != 1 && role != 2) throw bad(what, 'author role $role is not 1 or 2');
}

void writeId(ByteWriter w, WireId id) => w.bytes(id.bytes);

WireId readId(ByteReader r, String what) =>
    WireId(r.take(16, '$what id'));

void writeFrameRef(ByteWriter w, WireFrameRef f) => w
  ..u8(f.streamId)
  ..u8(f.refKind)
  ..u32(f.value);

WireFrameRef readFrameRef(ByteReader r, String what, {bool validate = true}) {
  r.need(WireFrameRef.size, '$what frame ref');
  final f = WireFrameRef(
      r.u8('$what streamId'), r.u8('$what refKind'), r.u32('$what value'));
  if (validate && !f.isValidKind) {
    throw bad(what, 'unknown frame ref kind ${f.refKind}');
  }
  return f;
}

/// Writes `[uint16 len][utf8]`, enforcing the byte AND code-point maximums.
void writeString16(
    ByteWriter w, String value, int maxBytes, int maxChars, String what) {
  final bytes = encodeUtf8Strict(value, what);
  if (bytes.length > maxBytes || codePointCount(value) > maxChars) {
    throw bad(what, 'exceeds $maxChars characters / $maxBytes bytes');
  }
  w
    ..u16(bytes.length)
    ..bytes(bytes);
}

String readString16(ByteReader r, int maxBytes, int maxChars, String what) {
  final len = r.u16('$what length');
  if (len > maxBytes) {
    throw bad(what, 'declared $len bytes, maximum is $maxBytes');
  }
  final text = decodeUtf8Strict(r.take(len, what), what);
  if (codePointCount(text) > maxChars) {
    throw bad(what, 'exceeds $maxChars characters');
  }
  return text;
}

void checkTicks(int ticks, String what) {
  if (ticks < 0 || ticks > maxDateTimeTicks) {
    throw bad(what, 'UtcTicks out of range');
  }
}
