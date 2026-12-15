import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

import 'fakes.dart';

class Rig {
  Rig() {
    host = HostSessionCore(
        link: link, secret: secret, onHandshakeVerified: () => verified++);
  }
  final FakeLink link = FakeLink();
  late final HostSessionCore host;
  int verified = 0;

  void toHandshaken() {
    host
      ..onConnected()
      ..onMessage(helloMsg())
      ..onMessage(handshakeMsg());
  }

  void toApproved() {
    toHandshaken();
    host.approve();
  }
}

void main() {
  group('Hello phase', () {
    test('Hello gets a HelloAck advertising ShareOnly / H264 / no AI', () {
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(helloMsg());
      expect(r.link.types, [MessageType.helloAck]);
      final ack = HelloMessage.decode(r.link.sent.single.data);
      expect(ack.role, PeerRole.shareOnly);
      expect(ack.codecs, Codecs.h264);
      expect(ack.features,
          PeerFeatures.annotations | PeerFeatures.freezeFrame | PeerFeatures.bookmarks);
      expect(ack.features & PeerFeatures.aiCopilot, 0);
      expect(r.host.phase, HostPhase.awaitingHandshake);
    });

    test('a v1 peer (first message Handshake) is rejected as incompatible', () {
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(handshakeMsg());
      expect(r.link.types, [MessageType.helloRejected]);
      expect(r.link.disconnects, 1);
      expect(r.host.connected, isFalse);
    });

    test('a non-Hello first message disconnects', () {
      for (final t in [MessageType.ping, MessageType.annotationOp, MessageType.mouseMove]) {
        final r = Rig();
        r.host
          ..onConnected()
          ..onMessage(empty(t));
        expect(r.link.disconnects, 1, reason: '$t');
        expect(r.link.sent, isEmpty);
      }
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(NetworkMessage(
            typeValue: 250, timestampTicks: 0, data: Uint8List(0)));
      expect(r.link.disconnects, 1);
    });

    test('a malformed Hello disconnects', () {
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(NetworkMessage.of(MessageType.hello, Uint8List.fromList([2, 2])));
      expect(r.link.disconnects, 1);
    });

    test('failed negotiation sends HelloRejected then disconnects', () {
      for (final bad in [
        helloMsg(version: 1),
        helloMsg(codecs: Codecs.jpeg),
      ]) {
        final r = Rig();
        r.host
          ..onConnected()
          ..onMessage(bad);
        expect(r.link.types, [MessageType.helloRejected]);
        expect(r.link.disconnects, 1);
      }
    });
  });

  group('Handshake phase', () {
    test('the right secret gives HandshakeOk and raises handshakeVerified', () {
      final r = Rig()..toHandshaken();
      expect(r.link.types.last, MessageType.handshakeOk);
      expect(r.verified, 1);
      expect(r.host.phase, HostPhase.awaitingApproval);
    });

    test('a wrong secret sends HandshakeFailed and disconnects', () {
      for (final s in ['wrong', '', 'session-secreT', 'session-secret!']) {
        final r = Rig();
        r.host
          ..onConnected()
          ..onMessage(helloMsg())
          ..onMessage(handshakeMsg(s));
        expect(r.link.types.last, MessageType.handshakeFailed, reason: s);
        expect(r.link.disconnects, 1);
        expect(r.verified, 0);
      }
    });

    test('anything else disconnects', () {
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(helloMsg())
        ..onMessage(empty(MessageType.ping));
      expect(r.link.disconnects, 1);
    });
  });

  group('approval', () {
    test('approve is ignored before the handshake', () {
      final r = Rig();
      expect(r.host.approve(), isFalse);
      r.host.onConnected();
      expect(r.host.approve(), isFalse);
      r.host.onMessage(helloMsg());
      expect(r.host.approve(), isFalse);
      expect(r.host.mayStreamMedia, isFalse);
    });

    test('approve is once-only per connection', () {
      final r = Rig()..toHandshaken();
      expect(r.host.mayStreamMedia, isFalse);
      expect(r.host.approve(), isTrue);
      expect(r.host.mayStreamMedia, isTrue);
      expect(r.host.approve(), isFalse);
    });

    test('before approval everything is dropped and nothing is sent', () {
      final r = Rig()..toHandshaken();
      final sentBefore = r.link.sent.length;
      for (final m in [
        annotationFrom(CollabRole.viewer, 1),
        empty(MessageType.ping),
        empty(MessageType.mouseClick),
        empty(MessageType.aiContext),
      ]) {
        r.host.onMessage(m);
      }
      expect(r.host.collab.endpoint.annotations.count, 0);
      expect(r.link.sent.length, sentBefore);
      expect(r.link.disconnects, 0);
      expect(r.host.collab.addAnnotation(arrow(2, CollabRole.host)),
          ApplyResult.rejectedUnavailable);
      expect(r.link.sent.length, sentBefore);
    });

    test('stop and disconnect immediately end media, always', () {
      final r = Rig()..toApproved();
      expect(r.host.mayStreamMedia, isTrue);
      r.host.stop();
      expect(r.host.mayStreamMedia, isFalse);
      expect(r.link.disconnects, 1);
      final r2 = Rig();
      r2.host.disconnect(); // even with no connection
      expect(r2.link.disconnects, 1);
    });

    test('deny hangs up', () {
      final r = Rig()..toHandshaken();
      r.host.deny();
      expect(r.host.mayStreamMedia, isFalse);
      expect(r.link.disconnects, 1);
    });
  });

  group('rejoin resets state (fail closed)', () {
    test('link loss clears approval, hello, handshake and boards', () {
      final r = Rig()..toApproved();
      r.host.onMessage(annotationFrom(CollabRole.viewer, 1));
      expect(r.host.collab.endpoint.annotations.count, 1);
      r.host.onLinkLost();
      expect(r.host.mayStreamMedia, isFalse);
      expect(r.host.approved, isFalse);
      expect(r.host.peerHello, isNull);
      expect(r.host.collab.endpoint.annotations.count, 0);
    });

    test('a new connection needs a new Hello, handshake and approval', () {
      final r = Rig()..toApproved();
      r.host.onLinkLost();
      r.host.onConnected();
      expect(r.host.approved, isFalse);
      expect(r.host.approve(), isFalse);
      r.host.onMessage(handshakeMsg()); // v1-style open is rejected again
      expect(r.link.disconnects, 1);
    });

    test('onConnected on a live approved session revokes approval', () {
      final r = Rig()..toApproved();
      r.host.onConnected();
      expect(r.host.mayStreamMedia, isFalse);
      expect(r.host.phase, HostPhase.awaitingHello);
    });
  });

  group('input and AI', () {
    test('input types 20-26 are never processed, even when approved', () {
      final r = Rig()..toApproved();
      final sent = r.link.sent.length;
      for (var t = 20; t <= 26; t++) {
        r.host.onMessage(NetworkMessage(
            typeValue: t, timestampTicks: 0, data: Uint8List.fromList([1, 2, 3])));
      }
      expect(r.link.sent.length, sent);
      expect(r.link.disconnects, 0);
      expect(r.host.collab.endpoint.annotations.count, 0);
    });

    test('AI types 110-114 are dropped', () {
      final r = Rig()..toApproved();
      for (var t = 110; t <= 114; t++) {
        r.host.onMessage(NetworkMessage(
            typeValue: t, timestampTicks: 0, data: Uint8List.fromList([1])));
      }
      expect(r.link.sent.length, 2); // HelloAck + HandshakeOk only
    });
  });

  group('collaboration', () {
    test('accepted when approved and both Hellos advertise the bit', () {
      final r = Rig()..toApproved();
      r.host.onMessage(annotationFrom(CollabRole.viewer, 1));
      expect(r.host.collab.endpoint.annotations.count, 1);
      expect(r.host.collab.endpoint.annotations.get(wid(1))!.author, CollabRole.viewer);
    });

    test('a bit the viewer did not advertise is not accepted or sent', () {
      final r = Rig();
      r.host
        ..onConnected()
        ..onMessage(helloMsg(features: PeerFeatures.freezeFrame))
        ..onMessage(handshakeMsg())
        ..approve();
      r.host.onMessage(annotationFrom(CollabRole.viewer, 1));
      expect(r.host.collab.endpoint.annotations.count, 0);
      final before = r.link.sent.length;
      expect(r.host.collab.addAnnotation(arrow(2, CollabRole.host)),
          ApplyResult.rejectedUnavailable);
      expect(r.host.collab.setFreeze(
          on: true, frame: const WireFrameRef(1, RefKind.streamFrameSequence, 9)),
          ApplyResult.applied);
      expect(r.link.sent.length, before + 1);
    });

    test('an authorRole that disagrees with the sender is dropped', () {
      final r = Rig()..toApproved();
      r.host.onMessage(annotationFrom(CollabRole.host, 1));
      expect(r.host.collab.endpoint.annotations.count, 0);
      expect(r.host.collab.endpoint.rejectedCount, 1);
      expect(r.link.disconnects, 0);
    });

    test('the viewer cannot update or remove the host annotation; host can remove any', () {
      final r = Rig()..toApproved();
      expect(r.host.collab.addAnnotation(arrow(1, CollabRole.host)), ApplyResult.applied);
      r.host.onMessage(NetworkMessage.of(MessageType.annotationOp,
          AnnotationOpMessage.remove(wid(1)).encode()));
      expect(r.host.collab.endpoint.annotations.count, 1);
      r.host.onMessage(annotationFrom(CollabRole.viewer, 2));
      expect(r.host.collab.removeAnnotation(wid(2)), ApplyResult.applied);
      expect(r.host.collab.endpoint.annotations.count, 1);
    });

    test('clear-all from the viewer clears everything', () {
      final r = Rig()..toApproved();
      r.host.collab.addAnnotation(arrow(1, CollabRole.host));
      r.host.onMessage(NetworkMessage.of(
          MessageType.annotationOp, const AnnotationOpMessage.clearAll().encode()));
      expect(r.host.collab.endpoint.annotations.count, 0);
    });

    test('malformed collaboration payloads never throw or disconnect', () {
      final r = Rig()..toApproved();
      r.host.onMessage(NetworkMessage.of(
          MessageType.annotationOp, Uint8List.fromList([9, 9, 9])));
      expect(r.link.disconnects, 0);
      expect(r.host.collab.endpoint.rejectedCount, 1);
    });

    test('host markers are capped at 80 characters', () {
      final r = Rig()..toApproved();
      expect(r.host.collab.addMarker('a' * 80, 1), ApplyResult.applied);
      expect(r.host.collab.addMarker('a' * 81, 1), ApplyResult.rejectedMalformed);
      expect(r.link.types.last, MessageType.timelineMarker);
    });
  });
}
