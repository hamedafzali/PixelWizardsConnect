/// The mobile Expert Viewer (ShareOnly), mirroring the .NET ViewerSession.
/// Pure Dart: the app wires a [SessionLink] and feeds messages in.
library;

import 'dart:convert';
import 'dart:typed_data';

import '../protocol/protocol.dart';
import 'collab_boards.dart';
import 'collab_session.dart';

enum ViewerPhase {
  disconnected,
  awaitingHelloAck,
  awaitingHandshakeOk,

  /// Handshake accepted; the host may not have approved yet.
  handshaken,
  ended,
}

/// Viewer-side session rules.
///
/// Safety rules:
/// * This class has no API that sends input types 20-26; a ShareOnly viewer
///   cannot control the host.
/// * Collaboration sends need both peers' feature bits and a host that has
///   approved. Approval is inferred from the first traffic after the handshake,
///   because the host sends nothing before it approves.
/// * AI messages (110-114) are ignored.
/// * A new connection or link loss resets all of this state.
final class ViewerSessionCore {
  ViewerSessionCore({
    required this.link,
    required String secret,
    this.onMedia,
    this.onHandshakeAccepted,
  }) : _secret = Uint8List.fromList(utf8.encode(secret)) {
    collab = CollabSession(
      self: CollabRole.viewer,
      link: link,
      open: _featureOpen,
    );
  }

  /// What this viewer advertises: ShareOnly, H.264, no AI.
  static const HelloMessage localHello = HelloMessage(
    role: PeerRole.shareOnly,
    codecs: Codecs.h264,
    features: PeerFeatures.annotations |
        PeerFeatures.freezeFrame |
        PeerFeatures.bookmarks,
  );

  final SessionLink link;
  final Uint8List _secret;

  /// Receives StreamFrame messages once the host streams.
  final void Function(NetworkMessage message)? onMedia;
  final void Function()? onHandshakeAccepted;

  late final CollabSession collab;

  ViewerPhase _phase = ViewerPhase.disconnected;
  HelloMessage? _peerHello;
  bool _hostApproved = false;

  ViewerPhase get phase => _phase;
  HelloMessage? get peerHello => _peerHello;
  bool get connected =>
      _phase != ViewerPhase.disconnected && _phase != ViewerPhase.ended;
  bool get handshaken => _phase == ViewerPhase.handshaken;
  bool get hostApproved => _hostApproved && handshaken;

  bool _featureOpen(int feature) =>
      hostApproved && HelloMessage.bothSupport(localHello, _peerHello, feature);

  void _reset(ViewerPhase next) {
    _phase = next;
    _peerHello = null;
    _hostApproved = false;
    collab.endpoint.reset();
  }

  /// A new transport is up: sends Hello.
  void onConnected() {
    _reset(ViewerPhase.awaitingHelloAck);
    link.send(NetworkMessage.of(MessageType.hello, localHello.encode()));
  }

  void onLinkLost() => _reset(ViewerPhase.disconnected);

  void disconnect() {
    _reset(ViewerPhase.ended);
    link.disconnect();
  }

  /// A timeline marker; [label] is at most 80 characters.
  ApplyResult sendMarker(String label, int utcTicks) =>
      collab.addMarker(label, utcTicks);

  void onMessage(NetworkMessage msg) {
    switch (_phase) {
      case ViewerPhase.disconnected || ViewerPhase.ended:
        return;
      case ViewerPhase.awaitingHelloAck:
        _onHelloAck(msg);
      case ViewerPhase.awaitingHandshakeOk:
        _onHandshakeReply(msg);
      case ViewerPhase.handshaken:
        _onPostHandshake(msg);
    }
  }

  void _onHelloAck(NetworkMessage msg) {
    if (msg.type != MessageType.helloAck) {
      disconnect(); // Includes HelloRejected.
      return;
    }
    final HelloMessage remote;
    try {
      remote = HelloMessage.decode(msg.data);
    } on InvalidDataException {
      disconnect();
      return;
    }
    if (HelloNegotiator.evaluate(localHello, remote) != null) {
      disconnect();
      return;
    }
    _peerHello = remote;
    _phase = ViewerPhase.awaitingHandshakeOk;
    link.send(NetworkMessage.of(MessageType.handshake, _secret));
  }

  void _onHandshakeReply(NetworkMessage msg) {
    if (msg.type != MessageType.handshakeOk) {
      disconnect(); // Includes HandshakeFailed.
      return;
    }
    _phase = ViewerPhase.handshaken;
    onHandshakeAccepted?.call();
  }

  void _onPostHandshake(NetworkMessage msg) {
    // The host sends nothing before it approves, so any traffic implies approval.
    _hostApproved = true;
    final type = msg.type;
    if (type == null || type.isAi || type.isInput) return;
    if (type.isCollaboration) {
      collab.receive(msg);
    } else if (type == MessageType.streamFrame) {
      onMedia?.call(msg);
    }
  }
}
