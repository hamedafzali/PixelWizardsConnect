import 'dart:typed_data';

import 'byte_io.dart';
import 'errors.dart';

/// `ProtocolVersions.Current`. Compared for exact equality.
const int currentProtocolVersion = 2;

/// Hello `Role` byte. Not the collaboration author role.
enum PeerRole {
  /// Can receive and act on input messages.
  full(1),

  /// No input surface (a phone). The peer must not send input to it.
  shareOnly(2);

  const PeerRole(this.value);
  final int value;

  static PeerRole? fromValue(int value) {
    for (final r in PeerRole.values) {
      if (r.value == value) return r;
    }
    return null;
  }
}

/// Hello `Codecs` bit flags.
abstract final class Codecs {
  static const int none = 0;
  static const int jpeg = 1;
  static const int h264 = 2;
}

/// Hello `Features` bit flags. Bits 4-7 are reserved: sent as 0, ignored on
/// receipt.
abstract final class PeerFeatures {
  static const int none = 0;
  static const int annotations = 1;
  static const int freezeFrame = 2;
  static const int bookmarks = 4;
  static const int aiCopilot = 8;
  static const int known = 0x0F;
}

/// Hello / HelloAck payload: 4 fixed bytes plus an optional Features byte that is
/// written only when non-zero.
final class HelloMessage {
  const HelloMessage({
    this.protocolVersion = currentProtocolVersion,
    required this.role,
    required this.codecs,
    this.maxConcurrentStreams = 1,
    this.features = PeerFeatures.none,
  });

  final int protocolVersion;
  final PeerRole role;

  /// [Codecs] bit flags.
  final int codecs;
  final int maxConcurrentStreams;

  /// [PeerFeatures] bit flags (reserved bits already masked off).
  final int features;

  bool hasFeature(int feature) => (features & feature) == feature;

  Uint8List encode() {
    final w = ByteWriter()
      ..u8(protocolVersion)
      ..u8(role.value)
      ..u8(codecs)
      ..u8(maxConcurrentStreams);
    final f = features & PeerFeatures.known;
    if (f != 0) w.u8(f);
    return w.toBytes();
  }

  /// Parses 4 or more bytes; the fifth is Features, anything after is ignored
  /// (as in the .NET and browser decoders). An unknown role byte is rejected as
  /// malformed rather than guessed at.
  static HelloMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final version = r.u8('Hello protocolVersion');
    final roleByte = r.u8('Hello role');
    final role = PeerRole.fromValue(roleByte);
    if (role == null) {
      throw InvalidDataException('Hello: unknown role $roleByte');
    }
    final codecs = r.u8('Hello codecs');
    final streams = r.u8('Hello maxConcurrentStreams');
    final features =
        r.remaining >= 1 ? r.u8('Hello features') & PeerFeatures.known : 0;
    return HelloMessage(
      protocolVersion: version,
      role: role,
      codecs: codecs,
      maxConcurrentStreams: streams,
      features: features,
    );
  }

  /// True when both peers advertised [feature].
  static bool bothSupport(HelloMessage local, HelloMessage? remote, int feature) =>
      remote != null &&
      (local.features & remote.features & feature) == feature;
}

enum HelloRejectReason {
  versionMismatch(1),
  incompatibleCapabilities(2);

  const HelloRejectReason(this.value);
  final int value;

  static HelloRejectReason? fromValue(int value) {
    for (final r in HelloRejectReason.values) {
      if (r.value == value) return r;
    }
    return null;
  }
}

/// `[1 reason][int32 len][UTF-8 message]`.
final class HelloRejectedMessage {
  const HelloRejectedMessage({required this.reason, required this.message});

  final HelloRejectReason reason;
  final String message;

  Uint8List encode() {
    final text = encodeUtf8Strict(message, 'HelloRejected message');
    return (ByteWriter()
          ..u8(reason.value)
          ..i32(text.length)
          ..bytes(text))
        .toBytes();
  }

  static HelloRejectedMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final reasonByte = r.u8('HelloRejected reason');
    final reason = HelloRejectReason.fromValue(reasonByte);
    if (reason == null) {
      throw InvalidDataException('HelloRejected: unknown reason $reasonByte');
    }
    final length = r.i32('HelloRejected length');
    if (length < 0 || length > r.remaining) {
      throw InvalidDataException(
          'HelloRejected declared message length $length but ${r.remaining} remain');
    }
    final text =
        decodeUtf8Strict(r.take(length, 'HelloRejected message'), 'HelloRejected message');
    return HelloRejectedMessage(reason: reason, message: text);
  }
}

/// HelloNegotiator: the host's accept/reject decision.
abstract final class HelloNegotiator {
  /// Null when [remote] is acceptable to [local]; otherwise the reject reason.
  static HelloRejectReason? evaluate(HelloMessage local, HelloMessage remote) {
    if (remote.protocolVersion != local.protocolVersion) {
      return HelloRejectReason.versionMismatch;
    }
    if ((remote.codecs & local.codecs) == Codecs.none) {
      return HelloRejectReason.incompatibleCapabilities;
    }
    return null;
  }

  static bool bothSupportH264(HelloMessage local, HelloMessage remote) =>
      (local.codecs & remote.codecs & Codecs.h264) != 0;
}
