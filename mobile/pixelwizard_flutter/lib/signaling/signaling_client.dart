import 'dart:async';

import 'messages.dart';
import 'session_code.dart';
import 'state_machine.dart';

/// What the client needs from a WebSocket: text frames in, text frames out.
/// Production uses the adapter in `web_socket_adapter.dart`; tests use a fake.
abstract interface class SignalSocket {
  /// Text frames from the router. Completing the stream means the socket closed.
  Stream<String> get frames;

  void send(String text);

  Future<void> close();
}

/// Opens a socket to the router's `/signal` endpoint.
typedef SignalSocketConnector = Future<SignalSocket> Function(Uri url);

/// Thrown by [SignalingClient.resume] / [SignalingClient.rejoin] when their
/// window has elapsed. The session is over.
class SignalWindowExpired implements Exception {
  const SignalWindowExpired(this.what);
  final String what;

  @override
  String toString() => 'SignalWindowExpired: $what';
}

/// Largest text frame accepted from the router.
const int maxSignalFrame = 64 * 1024;

/// How long a host that has not paired may `resume`.
const Duration defaultResumeWindow = Duration(seconds: 60);

/// How long a paired side may `rejoin` (router default).
const Duration defaultRejoinWindow = Duration(seconds: 30);

/// Signaling client over an abstract socket. The [SignalStateMachine] decides
/// what is legal; a router message that is not legal ends the session. An
/// unknown `type` is ignored.
///
/// A rejoin restores signaling only. Whether the SESSION may continue is decided
/// by the session core, which must treat [SignalRejoined] / [SignalPeerRejoined]
/// as a new connection that needs fresh host approval.
final class SignalingClient {
  SignalingClient({
    required this.url,
    required this.connector,
    this.clock = DateTime.now,
    this.resumeWindow = defaultResumeWindow,
    this.rejoinWindow = defaultRejoinWindow,
  });

  final Uri url;
  final SignalSocketConnector connector;
  final Duration resumeWindow;
  final Duration rejoinWindow;
  final DateTime Function() clock;

  final SignalStateMachine _machine = SignalStateMachine();
  final StreamController<SignalMessage> _messages =
      StreamController<SignalMessage>.broadcast();
  final StreamController<SignalState> _states =
      StreamController<SignalState>.broadcast();

  SignalSocket? _socket;
  StreamSubscription<String>? _subscription;
  DateTime? _lostAt;

  String? _code;
  String? _resumeToken;
  String? _rejoinToken;
  TurnCredentials? _turn;
  SignalError? _error;
  Object? _failure;

  /// Messages accepted from the router (including relayed ones), in order.
  Stream<SignalMessage> get messages => _messages.stream;

  /// Every state the machine enters.
  Stream<SignalState> get states => _states.stream;

  SignalState get state => _machine.state;
  SignalRole? get role => _machine.role;

  /// The session code (host: from `registered`; viewer: what it joined).
  String? get code => _code;

  /// Latest TURN credentials (`joined`, `peer-joined`, `rejoined`).
  TurnCredentials? get turn => _turn;

  /// The router's `error`, if that is what ended the session.
  SignalError? get lastError => _error;

  /// Why the client ended the session itself (bad frame, illegal message).
  Object? get failure => _failure;

  /// Host: connect and `register`.
  Future<void> startHost() => _begin(const SignalRegister());

  /// Viewer: normalise and validate [rawCode], connect and `join`.
  Future<void> startViewer(String rawCode) async {
    final normalised = normalizeCode(rawCode);
    if (!isValidCode(normalised)) {
      throw const FormatException('not a valid session code');
    }
    _code = normalised;
    await _begin(SignalJoin(normalised));
  }

  /// Host before pairing: reconnect and `resume` within [resumeWindow].
  Future<void> resume() async {
    final token = _resumeToken;
    if (token == null) {
      throw IllegalSignalTransition(_machine.state, 'resume without a token');
    }
    await _begin(SignalResume(token), window: resumeWindow);
  }

  /// Either side after pairing: reconnect and `rejoin` within [rejoinWindow].
  Future<void> rejoin() async {
    final token = _rejoinToken;
    if (token == null) {
      throw IllegalSignalTransition(_machine.state, 'rejoin without a token');
    }
    await _begin(SignalRejoin(token), window: rejoinWindow);
  }

  void sendOffer(String sdp) => _send(SignalOffer(sdp));
  void sendAnswer(String sdp) => _send(SignalAnswer(sdp));
  void sendCandidate(String candidate, {String? sdpMid, int? sdpMLineIndex}) =>
      _send(SignalCandidate(
          candidate: candidate, sdpMid: sdpMid, sdpMLineIndex: sdpMLineIndex));
  void sendEndOfCandidates() => _send(const SignalEndOfCandidates());

  /// Ends the session: tells the peer (when legal) and closes the socket.
  Future<void> bye({String? reason}) async {
    if (!_machine.isEnded) {
      try {
        _send(SignalBye(reason: reason));
      } on IllegalSignalTransition {
        _machine.end();
        _emitState();
      }
    }
    await _closeSocket();
  }

  /// Releases the socket and streams.
  Future<void> dispose() async {
    if (!_machine.isEnded) {
      _machine.end();
      _emitState();
    }
    await _closeSocket();
    await _messages.close();
    await _states.close();
  }

  void _checkWindow(Duration window, String what) {
    final lost = _lostAt;
    if (lost != null && clock().difference(lost) > window) {
      _machine.end();
      _emitState();
      throw SignalWindowExpired(what);
    }
  }

  Future<void> _open() async {
    await _closeSocket();
    final socket = await connector(url);
    _socket = socket;
    _lostAt = null;
    _subscription = socket.frames.listen(
      (text) => _onFrame(socket, text),
      onError: (Object _) => _onClosed(socket),
      onDone: () => _onClosed(socket),
      cancelOnError: true,
    );
  }

  /// Opens a socket and sends the first message. The transition is checked
  /// BEFORE anything is opened, so an illegal start touches nothing.
  Future<void> _begin(SignalMessage first, {Duration? window}) async {
    if (window != null) _checkWindow(window, first.type);
    _machine.onSend(first);
    _emitState();
    try {
      await _open();
    } on Object {
      _machine.end();
      _emitState();
      rethrow;
    }
    _write(first);
  }

  void _send(SignalMessage message) {
    _machine.onSend(message);
    _emitState();
    _write(message);
  }

  void _write(SignalMessage message) => _socket?.send(message.encode());

  void _onFrame(SignalSocket from, String text) {
    if (!identical(from, _socket) || _machine.isEnded) return;
    if (text.length > maxSignalFrame) {
      _fail(const SignalFormatException('frame too large'));
      return;
    }
    final SignalMessage? message;
    try {
      message = parseSignal(text);
    } on SignalFormatException catch (e) {
      _fail(e);
      return;
    }
    if (message == null) return; // unknown type: ignored
    try {
      _machine.onReceive(message);
    } on IllegalSignalTransition catch (e) {
      _fail(e);
      return;
    }
    _remember(message);
    _emitState();
    _messages.add(message);
    if (_machine.isEnded) unawaited(_closeSocket());
  }

  void _remember(SignalMessage message) {
    switch (message) {
      case SignalRegistered(:final code, :final resumeToken):
        _code = code;
        _resumeToken = resumeToken;
      case SignalResumed(:final code):
        _code = code;
      case SignalJoined(:final turn, :final rejoinToken):
        _turn = turn;
        _rejoinToken = rejoinToken;
      case SignalPeerJoined(:final turn, :final rejoinToken):
        _turn = turn;
        _rejoinToken = rejoinToken;
      case SignalRejoined(:final turn, :final rejoinToken):
        _turn = turn;
        _rejoinToken = rejoinToken;
      case SignalError():
        _error = message;
      default:
        break;
    }
  }

  void _fail(Object why) {
    _failure = why;
    _machine.end();
    _emitState();
    unawaited(_closeSocket());
  }

  void _onClosed(SignalSocket which) {
    if (!identical(which, _socket)) return;
    _socket = null;
    _subscription = null;
    if (_machine.isEnded) return;
    _lostAt = clock();
    _machine.onSocketLost();
    _emitState();
  }

  void _emitState() {
    if (!_states.isClosed) _states.add(_machine.state);
  }

  Future<void> _closeSocket() async {
    final socket = _socket;
    final sub = _subscription;
    _socket = null;
    _subscription = null;
    await sub?.cancel();
    await socket?.close();
  }
}
