/// Signaling JSON envelope v1 (docs/SIGNALING.md). Pure Dart.
library;

import 'dart:convert';

/// Envelope version this build speaks.
const int signalVersion = 1;

/// Router error codes (the `code` of an `error` message). Unknown codes are kept
/// as strings.
abstract final class SignalErrorCode {
  static const String badMessage = 'bad-message';
  static const String unsupportedVersion = 'unsupported-version';
  static const String codeUnknown = 'code-unknown';
  static const String codeUsed = 'code-used';
  static const String rateLimited = 'rate-limited';
  static const String tooLarge = 'too-large';
  static const String timeout = 'timeout';
  static const String resumeRejected = 'resume-rejected';
  static const String rejoinRejected = 'rejoin-rejected';
  static const String internal = 'internal';
}

/// A message that violates the envelope or the field rules of its type.
class SignalFormatException implements Exception {
  const SignalFormatException(this.message);
  final String message;

  @override
  String toString() => 'SignalFormatException: $message';
}

/// TURN credentials issued by the router at pairing.
final class TurnCredentials {
  const TurnCredentials({
    required this.urls,
    required this.username,
    required this.credential,
  });

  final List<String> urls;
  final String username;
  final String credential;

  static const int _maxUrls = 8;

  Map<String, Object?> toJson() => {
        'urls': urls,
        'username': username,
        'credential': credential,
      };

  /// ICE servers as the WebRTC stack wants them. Anything unexpected is dropped
  /// (only turn/turns/stun/stuns URLs, at most 8, bounded lengths); returns an
  /// empty list when nothing usable is left.
  List<Map<String, Object?>> toIceServers() {
    final ok = urls
        .where((u) =>
            u.length <= 256 &&
            RegExp(r'^(turns?|stuns?):', caseSensitive: false).hasMatch(u))
        .take(_maxUrls)
        .toList();
    if (ok.isEmpty) return const [];
    return [
      {
        'urls': ok,
        'username':
            username.length > 256 ? username.substring(0, 256) : username,
        'credential':
            credential.length > 512 ? credential.substring(0, 512) : credential,
      },
    ];
  }
}

/// One signaling message. [toJson] is the full envelope.
sealed class SignalMessage {
  const SignalMessage();

  /// The `type` string on the wire.
  String get type;

  Map<String, Object?> get _fields => const {};

  Map<String, Object?> toJson() =>
      {'v': signalVersion, 'type': type, ..._fields};

  String encode() => jsonEncode(toJson());
}

// Client -> router (first message on a socket).

final class SignalRegister extends SignalMessage {
  const SignalRegister();
  @override
  String get type => 'register';
}

final class SignalResume extends SignalMessage {
  const SignalResume(this.resumeToken);
  final String resumeToken;
  @override
  String get type => 'resume';
  @override
  Map<String, Object?> get _fields => {'resumeToken': resumeToken};
}

final class SignalJoin extends SignalMessage {
  const SignalJoin(this.code);
  final String code;
  @override
  String get type => 'join';
  @override
  Map<String, Object?> get _fields => {'code': code};
}

final class SignalRejoin extends SignalMessage {
  const SignalRejoin(this.rejoinToken);
  final String rejoinToken;
  @override
  String get type => 'rejoin';
  @override
  Map<String, Object?> get _fields => {'rejoinToken': rejoinToken};
}

// Router -> client.

final class SignalRegistered extends SignalMessage {
  const SignalRegistered({required this.code, required this.resumeToken});
  final String code;
  final String resumeToken;
  @override
  String get type => 'registered';
  @override
  Map<String, Object?> get _fields =>
      {'code': code, 'resumeToken': resumeToken};
}

final class SignalResumed extends SignalMessage {
  const SignalResumed(this.code);
  final String code;
  @override
  String get type => 'resumed';
  @override
  Map<String, Object?> get _fields => {'code': code};
}

final class SignalJoined extends SignalMessage {
  const SignalJoined({this.turn, this.rejoinToken});
  final TurnCredentials? turn;
  final String? rejoinToken;
  @override
  String get type => 'joined';
  @override
  Map<String, Object?> get _fields => {
        if (turn != null) 'turn': turn!.toJson(),
        if (rejoinToken != null) 'rejoinToken': rejoinToken,
      };
}

final class SignalPeerJoined extends SignalMessage {
  const SignalPeerJoined({this.turn, this.rejoinToken});
  final TurnCredentials? turn;
  final String? rejoinToken;
  @override
  String get type => 'peer-joined';
  @override
  Map<String, Object?> get _fields => {
        if (turn != null) 'turn': turn!.toJson(),
        if (rejoinToken != null) 'rejoinToken': rejoinToken,
      };
}

final class SignalPeerLeft extends SignalMessage {
  const SignalPeerLeft();
  @override
  String get type => 'peer-left';
}

final class SignalRejoined extends SignalMessage {
  const SignalRejoined({
    required this.rejoinToken,
    required this.peerPresent,
    this.turn,
  });
  final String rejoinToken;

  /// True when the other side is attached now (no peer-rejoined will follow).
  final bool peerPresent;
  final TurnCredentials? turn;
  @override
  String get type => 'rejoined';
  @override
  Map<String, Object?> get _fields => {
        'rejoinToken': rejoinToken,
        if (turn != null) 'turn': turn!.toJson(),
        'peerPresent': peerPresent,
      };
}

final class SignalPeerDropped extends SignalMessage {
  const SignalPeerDropped();
  @override
  String get type => 'peer-dropped';
}

final class SignalPeerRejoined extends SignalMessage {
  const SignalPeerRejoined();
  @override
  String get type => 'peer-rejoined';
}

final class SignalError extends SignalMessage {
  const SignalError({required this.code, this.message});
  final String code;
  final String? message;
  @override
  String get type => 'error';
  @override
  Map<String, Object?> get _fields =>
      {'code': code, if (message != null) 'message': message};
}

// Relayed verbatim between the peers.

final class SignalOffer extends SignalMessage {
  const SignalOffer(this.sdp);
  final String sdp;
  @override
  String get type => 'offer';
  @override
  Map<String, Object?> get _fields => {'sdp': sdp};
}

final class SignalAnswer extends SignalMessage {
  const SignalAnswer(this.sdp);
  final String sdp;
  @override
  String get type => 'answer';
  @override
  Map<String, Object?> get _fields => {'sdp': sdp};
}

final class SignalCandidate extends SignalMessage {
  const SignalCandidate({
    required this.candidate,
    this.sdpMid,
    this.sdpMLineIndex,
  });
  final String candidate;
  final String? sdpMid;
  final int? sdpMLineIndex;
  @override
  String get type => 'candidate';
  @override
  Map<String, Object?> get _fields => {
        'candidate': candidate,
        'sdpMid': sdpMid,
        'sdpMLineIndex': sdpMLineIndex,
      };
}

final class SignalEndOfCandidates extends SignalMessage {
  const SignalEndOfCandidates();
  @override
  String get type => 'end-of-candidates';
}

final class SignalBye extends SignalMessage {
  const SignalBye({this.reason});
  final String? reason;
  @override
  String get type => 'bye';
  @override
  Map<String, Object?> get _fields => {if (reason != null) 'reason': reason};
}

/// Parses one text frame. Returns null for a well-formed envelope whose `type`
/// this build does not know (ignored, forward compatible). Throws
/// [SignalFormatException] for bad JSON, a wrong `v`, or bad fields of a known
/// type.
SignalMessage? parseSignal(String text) {
  final Object? root;
  try {
    root = jsonDecode(text);
  } on FormatException {
    throw const SignalFormatException('not valid JSON');
  }
  if (root is! Map<String, Object?>) {
    throw const SignalFormatException('envelope is not an object');
  }
  final v = root['v'];
  if (v is! int) throw const SignalFormatException('v missing or not an integer');
  final type = root['type'];
  if (type is! String || type.isEmpty) {
    throw const SignalFormatException('type missing');
  }
  if (v != signalVersion) {
    throw SignalFormatException('unsupported version $v');
  }
  final Map<String, Object?> fields = root;
  String str(String name) {
    final value = fields[name];
    if (value is! String) throw SignalFormatException('$type: $name must be a string');
    return value;
  }

  String? optStr(String name) {
    final value = fields[name];
    if (value == null) return null;
    if (value is! String) throw SignalFormatException('$type: $name must be a string');
    return value;
  }

  TurnCredentials? turn() {
    final t = fields['turn'];
    if (t == null) return null;
    if (t is! Map<String, Object?>) {
      throw SignalFormatException('$type: turn must be an object');
    }
    final urls = t['urls'];
    final user = t['username'];
    final cred = t['credential'];
    if (urls is! List<Object?> ||
        urls.any((Object? u) => u is! String) ||
        user is! String ||
        cred is! String) {
      throw SignalFormatException('$type: malformed turn credentials');
    }
    return TurnCredentials(
        urls: [for (final u in urls) u! as String],
        username: user,
        credential: cred);
  }

  switch (type) {
    case 'register':
      return const SignalRegister();
    case 'resume':
      return SignalResume(str('resumeToken'));
    case 'join':
      return SignalJoin(str('code'));
    case 'rejoin':
      return SignalRejoin(str('rejoinToken'));
    case 'registered':
      return SignalRegistered(code: str('code'), resumeToken: str('resumeToken'));
    case 'resumed':
      return SignalResumed(str('code'));
    case 'joined':
      return SignalJoined(turn: turn(), rejoinToken: optStr('rejoinToken'));
    case 'peer-joined':
      return SignalPeerJoined(turn: turn(), rejoinToken: optStr('rejoinToken'));
    case 'peer-left':
      return const SignalPeerLeft();
    case 'rejoined':
      final present = fields['peerPresent'];
      if (present is! bool) {
        throw const SignalFormatException('rejoined: peerPresent must be a boolean');
      }
      return SignalRejoined(
          rejoinToken: str('rejoinToken'), peerPresent: present, turn: turn());
    case 'peer-dropped':
      return const SignalPeerDropped();
    case 'peer-rejoined':
      return const SignalPeerRejoined();
    case 'error':
      return SignalError(code: str('code'), message: optStr('message'));
    case 'offer':
      return SignalOffer(str('sdp'));
    case 'answer':
      return SignalAnswer(str('sdp'));
    case 'candidate':
      final idx = fields['sdpMLineIndex'];
      if (idx != null && idx is! int) {
        throw const SignalFormatException('candidate: sdpMLineIndex must be an integer');
      }
      return SignalCandidate(
          candidate: str('candidate'),
          sdpMid: optStr('sdpMid'),
          sdpMLineIndex: idx as int?);
    case 'end-of-candidates':
      return const SignalEndOfCandidates();
    case 'bye':
      return SignalBye(reason: optStr('reason'));
    default:
      return null;
  }
}
