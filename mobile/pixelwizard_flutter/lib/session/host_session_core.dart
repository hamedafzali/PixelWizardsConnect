/// The mobile Field Camera host (ShareOnly), mirroring the .NET HostSession.
/// Pure Dart: the app wires a [SessionLink] and feeds messages in.
library;

import 'dart:convert';
import 'dart:typed_data';

import '../protocol/protocol.dart';
import 'collab_session.dart';

enum HostPhase {
  /// No transport.
  disconnected,

  /// Connected; the first message must be Hello.
  awaitingHello,

  /// Hello done; the next message must be the Handshake.
  awaitingHandshake,

  /// Handshake verified; waiting for the person to approve.
  awaitingApproval,

  /// Approved: media and collaboration may flow.
  approved,

  /// Stopped, denied or disconnected by us or a protocol violation.
  ended,
}

/// Host-side session rules.
///
/// Safety rules:
/// * Before approval everything the peer sends is dropped; nothing is sent
///   except the Hello/Handshake replies.
/// * [approve] is ignored until the handshake is verified and works once per
///   connection. [mayStreamMedia] is `approved && connected`.
/// * Input types 20-26 are never processed; AI types 110-114 are dropped.
/// * Stop and disconnect always work and immediately clear [mayStreamMedia].
/// * Link loss, a new connection or a rejoin reset approval, Hello, handshake
///   and collaboration state, so every connection needs a new decision.
final class HostSessionCore {
  HostSessionCore({
    required this.link,
    required String secret,
    this.onHandshakeVerified,
  }) : _secret = Uint8List.fromList(utf8.encode(secret)) {
    collab = CollabSession(
      self: CollabRole.host,
      link: link,
      open: _featureOpen,
    );
  }

  /// What this host advertises: ShareOnly, H.264, no AI.
  static const HelloMessage localHello = HelloMessage(
    role: PeerRole.shareOnly,
    codecs: Codecs.h264,
    features: PeerFeatures.annotations |
        PeerFeatures.freezeFrame |
        PeerFeatures.bookmarks,
  );

  final SessionLink link;
  final Uint8List _secret;

  /// Raised when the viewer proved the session secret (before approval).
  final void Function()? onHandshakeVerified;

  late final CollabSession collab;

  HostPhase _phase = HostPhase.disconnected;
  HelloMessage? _peerHello;

  HostPhase get phase => _phase;
  HelloMessage? get peerHello => _peerHello;
  bool get connected =>
      _phase != HostPhase.disconnected && _phase != HostPhase.ended;
  bool get approved => _phase == HostPhase.approved;
  bool get mayStreamMedia => approved && connected;

  bool _featureOpen(int feature) =>
      mayStreamMedia && HelloMessage.bothSupport(localHello, _peerHello, feature);

  void _reset(HostPhase next) {
    _phase = next;
    _peerHello = null;
    collab.endpoint.reset();
  }

  /// A new transport is up (first connection, reconnect or rejoin).
  void onConnected() => _reset(HostPhase.awaitingHello);

  /// The transport dropped.
  void onLinkLost() => _reset(HostPhase.disconnected);

  /// The person approved. Ignored unless the handshake is verified; once only.
  bool approve() {
    if (_phase != HostPhase.awaitingApproval) return false;
    _phase = HostPhase.approved;
    return true;
  }

  /// The person denied (or consent failed closed): hang up.
  void deny() => disconnect();

  /// Stops sharing now. Always works.
  void stop() => disconnect();

  /// Hangs up now. Always works; media stops at once.
  void disconnect() {
    _reset(HostPhase.ended);
    link.disconnect();
  }

  void _protocolViolation() => disconnect();

  void _reject(HelloRejectReason reason, String text) {
    link.send(NetworkMessage.of(MessageType.helloRejected,
        HelloRejectedMessage(reason: reason, message: text).encode()));
    disconnect();
  }

  /// One message from the viewer.
  void onMessage(NetworkMessage msg) {
    switch (_phase) {
      case HostPhase.disconnected || HostPhase.ended:
        return;
      case HostPhase.awaitingHello:
        _onHello(msg);
      case HostPhase.awaitingHandshake:
        _onHandshake(msg);
      case HostPhase.awaitingApproval:
        return; // Drop everything until approved.
      case HostPhase.approved:
        _onApproved(msg);
    }
  }

  void _onHello(NetworkMessage msg) {
    if (msg.type == MessageType.handshake) {
      // A v1 peer opens with Handshake and has no Hello.
      _reject(HelloRejectReason.versionMismatch, 'protocol v1 peer');
      return;
    }
    if (msg.type != MessageType.hello) {
      _protocolViolation();
      return;
    }
    final HelloMessage remote;
    try {
      remote = HelloMessage.decode(msg.data);
    } on InvalidDataException {
      _protocolViolation();
      return;
    }
    final reason = HelloNegotiator.evaluate(localHello, remote);
    if (reason != null) {
      _reject(reason, 'incompatible peer');
      return;
    }
    _peerHello = remote;
    link.send(NetworkMessage.of(MessageType.helloAck, localHello.encode()));
    _phase = HostPhase.awaitingHandshake;
  }

  void _onHandshake(NetworkMessage msg) {
    if (msg.type != MessageType.handshake) {
      _protocolViolation();
      return;
    }
    if (!_constantTimeEquals(msg.data, _secret)) {
      link.send(NetworkMessage.of(MessageType.handshakeFailed, Uint8List(0)));
      disconnect();
      return;
    }
    link.send(NetworkMessage.of(MessageType.handshakeOk, Uint8List(0)));
    _phase = HostPhase.awaitingApproval;
    onHandshakeVerified?.call();
  }

  void _onApproved(NetworkMessage msg) {
    // Input (20-26) and AI (110-114) types fall through: never processed.
    if (msg.type?.isCollaboration ?? false) collab.receive(msg);
  }

  static bool _constantTimeEquals(Uint8List a, Uint8List b) {
    var diff = a.length ^ b.length;
    final n = a.length < b.length ? a.length : b.length;
    for (var i = 0; i < n; i++) {
      diff |= a[i] ^ b[i];
    }
    return diff == 0;
  }
}
