import 'dart:typed_data';

import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

class FakeLink implements SessionLink {
  final List<NetworkMessage> sent = [];
  int disconnects = 0;

  @override
  void send(NetworkMessage message) => sent.add(message);

  @override
  void disconnect() => disconnects++;

  List<MessageType?> get types => [for (final m in sent) m.type];
}

const String secret = 'session-secret';

WireId wid(int n) => WireId([...List.filled(15, 0), n]);

NetworkMessage helloMsg({
  int version = currentProtocolVersion,
  PeerRole role = PeerRole.shareOnly,
  int codecs = Codecs.h264,
  int features = PeerFeatures.annotations |
      PeerFeatures.freezeFrame |
      PeerFeatures.bookmarks,
  MessageType type = MessageType.hello,
}) =>
    NetworkMessage.of(
        type,
        HelloMessage(
                protocolVersion: version,
                role: role,
                codecs: codecs,
                features: features)
            .encode());

NetworkMessage handshakeMsg([String s = secret]) => NetworkMessage.of(
    MessageType.handshake, Uint8List.fromList(s.codeUnits));

NetworkMessage empty(MessageType t) => NetworkMessage.of(t, Uint8List(0));

AnnotationOpMessage arrow(int n, CollabRole author) => AnnotationOpMessage(
      op: AnnotationOpKind.add,
      id: wid(n),
      authorRole: author,
      frame: const WireFrameRef(1, RefKind.streamFrameSequence, 5),
      shape: AnnotationShape.arrow,
      widthPx: 2,
      points: const [AnnotationPoint(0.1, 0.1), AnnotationPoint(0.5, 0.5)],
    );

NetworkMessage annotationFrom(CollabRole author, int n) =>
    NetworkMessage.of(MessageType.annotationOp, arrow(n, author).encode());
