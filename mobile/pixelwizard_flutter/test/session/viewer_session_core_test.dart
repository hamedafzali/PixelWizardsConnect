import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

import 'fakes.dart';

class Rig {
  Rig() {
    viewer = ViewerSessionCore(
        link: link, secret: secret, onMedia: media.add);
  }
  final FakeLink link = FakeLink();
  final List<NetworkMessage> media = [];
  late final ViewerSessionCore viewer;

  void toHandshaken({int hostFeatures = 7}) {
    viewer
      ..onConnected()
      ..onMessage(helloMsg(type: MessageType.helloAck, features: hostFeatures))
      ..onMessage(empty(MessageType.handshakeOk));
  }

  /// Handshaken and the host has approved (first traffic arrived).
  void toApproved({int hostFeatures = 7}) {
    toHandshaken(hostFeatures: hostFeatures);
    viewer.onMessage(empty(MessageType.streamFrame));
  }
}

void main() {
  test('connect sends a ShareOnly Hello with the collaboration features', () {
    final r = Rig();
    r.viewer.onConnected();
    final hello = HelloMessage.decode(r.link.sent.single.data);
    expect(r.link.types, [MessageType.hello]);
    expect(hello.role, PeerRole.shareOnly);
    expect(hello.features, 7);
    expect(hello.features & PeerFeatures.aiCopilot, 0);
  });

  test('HelloAck then the secret handshake', () {
    final r = Rig()..toHandshaken();
    expect(r.link.types,
        [MessageType.hello, MessageType.handshake]);
    expect(String.fromCharCodes(r.link.sent.last.data), secret);
    expect(r.viewer.handshaken, isTrue);
  });

  test('HelloRejected, HandshakeFailed and odd replies disconnect', () {
    final a = Rig();
    a.viewer
      ..onConnected()
      ..onMessage(helloMsg(type: MessageType.helloRejected));
    expect(a.link.disconnects, 1);

    final b = Rig();
    b.viewer
      ..onConnected()
      ..onMessage(helloMsg(type: MessageType.helloAck))
      ..onMessage(empty(MessageType.handshakeFailed));
    expect(b.link.disconnects, 1);

    final c = Rig();
    c.viewer
      ..onConnected()
      ..onMessage(helloMsg(type: MessageType.helloAck, version: 1));
    expect(c.link.disconnects, 1);
  });

  group('collaboration gating', () {
    test('nothing is sent before the host has approved', () {
      final r = Rig()..toHandshaken();
      final before = r.link.sent.length;
      expect(r.viewer.collab.addAnnotation(arrow(1, CollabRole.viewer)),
          ApplyResult.rejectedUnavailable);
      expect(r.viewer.sendMarker('look', 1), ApplyResult.rejectedUnavailable);
      expect(r.link.sent.length, before);
    });

    test('first post-handshake traffic means the host approved', () {
      final r = Rig()..toApproved();
      expect(r.viewer.hostApproved, isTrue);
      expect(r.viewer.collab.addAnnotation(arrow(1, CollabRole.viewer)),
          ApplyResult.applied);
      expect(r.link.types.last, MessageType.annotationOp);
      expect(r.media.length, 1);
    });

    test('a feature the host did not advertise is never sent', () {
      final r = Rig()..toApproved(hostFeatures: PeerFeatures.freezeFrame);
      final before = r.link.sent.length;
      expect(r.viewer.collab.addAnnotation(arrow(1, CollabRole.viewer)),
          ApplyResult.rejectedUnavailable);
      expect(r.viewer.sendMarker('x', 1), ApplyResult.rejectedUnavailable);
      expect(r.link.sent.length, before);
      expect(
          r.viewer.collab.setFreeze(
              on: true,
              frame: const WireFrameRef(1, RefKind.streamFrameSequence, 3)),
          ApplyResult.applied);
    });

    test('inbound collaboration needs the shared bit too', () {
      final r = Rig()..toApproved(hostFeatures: PeerFeatures.freezeFrame);
      r.viewer.onMessage(annotationFrom(CollabRole.host, 1));
      expect(r.viewer.collab.endpoint.annotations.count, 0);
    });

    test('a marker label is limited to 80 characters', () {
      final r = Rig()..toApproved();
      expect(r.viewer.sendMarker('a' * 80, 1), ApplyResult.applied);
      expect(r.viewer.sendMarker('a' * 81, 1), ApplyResult.rejectedMalformed);
      expect(r.link.types.last, MessageType.timelineMarker);
    });

    test('ownership: the viewer cannot remove a host annotation', () {
      final r = Rig()..toApproved();
      r.viewer.onMessage(annotationFrom(CollabRole.host, 5));
      expect(r.viewer.collab.endpoint.annotations.count, 1);
      expect(r.viewer.collab.removeAnnotation(wid(5)), ApplyResult.rejectedNotAuthor);
      // The host may remove anything it likes.
      r.viewer.collab.addAnnotation(arrow(6, CollabRole.viewer));
      r.viewer.onMessage(NetworkMessage.of(
          MessageType.annotationOp, AnnotationOpMessage.remove(wid(6)).encode()));
      expect(r.viewer.collab.endpoint.annotations.get(wid(6)), isNull);
    });
  });

  test('AI and input messages are ignored', () {
    final r = Rig()..toApproved();
    final sent = r.link.sent.length;
    for (var t = 110; t <= 114; t++) {
      r.viewer.onMessage(NetworkMessage(
          typeValue: t, timestampTicks: 0, data: Uint8List.fromList([1])));
    }
    for (var t = 20; t <= 26; t++) {
      r.viewer.onMessage(NetworkMessage(
          typeValue: t, timestampTicks: 0, data: Uint8List.fromList([1])));
    }
    expect(r.link.sent.length, sent);
    expect(r.link.disconnects, 0);
    expect(r.media.length, 1);
  });

  test('a rejoin resets approval and collaboration state', () {
    final r = Rig()..toApproved();
    r.viewer.collab.addAnnotation(arrow(1, CollabRole.viewer));
    r.viewer.onLinkLost();
    expect(r.viewer.hostApproved, isFalse);
    expect(r.viewer.collab.endpoint.annotations.count, 0);
    r.viewer.onConnected();
    expect(r.viewer.collab.addAnnotation(arrow(2, CollabRole.viewer)),
        ApplyResult.rejectedUnavailable);
  });
}
