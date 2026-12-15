import 'messages.dart';

/// Which side of the pairing this client is.
enum SignalRole { host, viewer }

/// Where a signaling session stands. Every move between states goes through
/// [SignalStateMachine]; anything not in its tables throws
/// [IllegalSignalTransition].
enum SignalState {
  /// No socket yet.
  idle,

  /// Sent `register`, waiting for `registered`.
  registering,

  /// Sent `resume`, waiting for `resumed`.
  resuming,

  /// Host registered/resumed; no viewer yet.
  waitingForPeer,

  /// Sent `join`, waiting for `joined`.
  joining,

  /// Both sides attached: offer/answer/candidates may flow.
  paired,

  /// Paired, but the other side's socket dropped; it may come back.
  peerDropped,

  /// Host socket lost before pairing: `resume` is possible for a short window.
  resumePending,

  /// Paired socket lost: `rejoin` is possible for a short window.
  rejoinPending,

  /// Sent `rejoin`, waiting for `rejoined`.
  rejoining,

  /// Terminal. A new session needs a new client.
  ended,
}

/// A message or event that is not valid in the current state.
class IllegalSignalTransition implements Exception {
  const IllegalSignalTransition(this.state, this.what);
  final SignalState state;
  final String what;

  @override
  String toString() => 'IllegalSignalTransition: $what while ${state.name}';
}

/// The explicit signaling state machine. It validates direction (what a client
/// may send, what the router may deliver), role (only the host offers, only the
/// viewer answers) and order (relayed messages only while [SignalState.paired]).
final class SignalStateMachine {
  SignalState _state = SignalState.idle;
  SignalRole? _role;

  SignalState get state => _state;
  SignalRole? get role => _role;

  bool get isEnded => _state == SignalState.ended;

  /// Validates and applies an outgoing [message].
  SignalState onSend(SignalMessage message) {
    final next = switch (message) {
      SignalRegister() when _state == SignalState.idle => _start(
          SignalRole.host, SignalState.registering),
      SignalJoin() when _state == SignalState.idle => _start(
          SignalRole.viewer, SignalState.joining),
      SignalResume() when _state == SignalState.resumePending =>
        SignalState.resuming,
      SignalRejoin() when _state == SignalState.rejoinPending =>
        SignalState.rejoining,
      SignalOffer() when _paired && _role == SignalRole.host => _state,
      SignalAnswer() when _paired && _role == SignalRole.viewer => _state,
      SignalCandidate() || SignalEndOfCandidates() when _paired => _state,
      SignalBye() when _canSayBye => SignalState.ended,
      _ => null,
    };
    if (next == null) throw IllegalSignalTransition(_state, 'send ${message.type}');
    return _state = next;
  }

  /// Validates and applies an incoming [message].
  SignalState onReceive(SignalMessage message) {
    final next = switch (message) {
      SignalRegistered() when _state == SignalState.registering =>
        SignalState.waitingForPeer,
      SignalResumed() when _state == SignalState.resuming =>
        SignalState.waitingForPeer,
      SignalJoined() when _state == SignalState.joining => SignalState.paired,
      SignalPeerJoined() when _state == SignalState.waitingForPeer =>
        SignalState.paired,
      SignalRejoined(:final peerPresent) when _state == SignalState.rejoining =>
        peerPresent ? SignalState.paired : SignalState.peerDropped,
      SignalPeerDropped() when _paired => SignalState.peerDropped,
      SignalPeerRejoined() when _state == SignalState.peerDropped =>
        SignalState.paired,
      SignalPeerLeft() when _paired || _state == SignalState.peerDropped =>
        SignalState.ended,
      SignalOffer() when _paired && _role == SignalRole.viewer => _state,
      SignalAnswer() when _paired && _role == SignalRole.host => _state,
      SignalCandidate() || SignalEndOfCandidates() when _paired => _state,
      SignalBye() when _paired => SignalState.ended,
      SignalError() when _state != SignalState.idle && !isEnded =>
        SignalState.ended,
      _ => null,
    };
    if (next == null) {
      throw IllegalSignalTransition(_state, 'receive ${message.type}');
    }
    return _state = next;
  }

  /// The socket went away without a protocol-level end. A host that never paired
  /// may resume; a paired side may rejoin; a socket lost while still
  /// negotiating the first message is a failed session.
  SignalState onSocketLost() {
    _state = switch (_state) {
      SignalState.waitingForPeer => SignalState.resumePending,
      SignalState.paired || SignalState.peerDropped => SignalState.rejoinPending,
      SignalState.registering ||
      SignalState.resuming ||
      SignalState.joining ||
      SignalState.rejoining =>
        SignalState.ended,
      final other => other,
    };
    return _state;
  }

  /// The resume or rejoin window elapsed, or the caller gave up.
  SignalState end() => _state = SignalState.ended;

  bool get _paired => _state == SignalState.paired;

  bool get _canSayBye =>
      _state == SignalState.waitingForPeer ||
      _state == SignalState.paired ||
      _state == SignalState.peerDropped;

  SignalState _start(SignalRole role, SignalState next) {
    _role = role;
    return next;
  }
}
