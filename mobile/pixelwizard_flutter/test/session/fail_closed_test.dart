// fake_async comes with flutter_test (a transitive dependency of the test
// toolchain), so it is always resolvable here.
// ignore_for_file: depend_on_referenced_packages

import 'dart:async';
import 'dart:typed_data';

import 'package:fake_async/fake_async.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

import 'fakes.dart';

/// Resolves a decide() future inside a fakeAsync zone.
bool? _resolve(FakeAsync async, Future<bool> f) {
  bool? out;
  unawaited(f.then((v) => out = v));
  async.flushMicrotasks();
  return out;
}

HostSessionCore _host(FakeLink link) =>
    HostSessionCore(link: link, secret: secret);

void _toHandshaken(HostSessionCore h) => h
  ..onConnected()
  ..onMessage(helloMsg())
  ..onMessage(handshakeMsg());

void _toApproved(HostSessionCore h) {
  _toHandshaken(h);
  expect(h.approve(), isTrue);
}

void main() {
  group('ConsentGate under a fake clock', () {
    test('a decider that never completes is denied exactly at the timeout', () {
      fakeAsync((async) {
        final gate = ConsentGate(
          decider: () => Completer<bool?>().future,
          timeout: const Duration(seconds: 30),
        );
        bool? result;
        unawaited(gate.decide().then((v) => result = v));
        async.elapse(const Duration(seconds: 29, milliseconds: 999));
        expect(result, isNull, reason: 'still waiting for the person');
        async.elapse(const Duration(milliseconds: 1));
        expect(result, isFalse);
      });
    });

    test('the default timeout is 30 seconds', () {
      expect(ConsentGate().timeout, const Duration(seconds: 30));
    });

    test(
      'an answer that arrives after the timeout does not turn into approval',
      () {
        fakeAsync((async) {
          final late = Completer<bool?>();
          final gate = ConsentGate(
            decider: () => late.future,
            timeout: const Duration(seconds: 5),
          );
          bool? result;
          unawaited(gate.decide().then((v) => result = v));
          async.elapse(const Duration(seconds: 5));
          expect(result, isFalse);
          late.complete(true);
          async.flushMicrotasks();
          expect(result, isFalse);
        });
      },
    );

    test('a decider that throws after the timeout is harmless', () {
      fakeAsync((async) {
        final late = Completer<bool?>();
        final gate = ConsentGate(
          decider: () => late.future,
          timeout: const Duration(seconds: 1),
        );
        final f = gate.decide();
        async.elapse(const Duration(seconds: 1));
        expect(_resolve(async, f), isFalse);
        late.completeError(StateError('boom'));
        async.flushMicrotasks(); // must not surface an unhandled error
      });
    });

    test(
      'a decider that answers true in time is approved and the timer is gone',
      () {
        fakeAsync((async) {
          final gate = ConsentGate(
            decider: () async => true,
            timeout: const Duration(seconds: 5),
          );
          expect(_resolve(async, gate.decide()), isTrue);
          expect(async.pendingTimers, isEmpty);
        });
      },
    );

    test('a decider that returns a null future value is denied', () {
      fakeAsync((async) {
        final gate = ConsentGate(decider: () async => null);
        expect(_resolve(async, gate.decide()), isFalse);
      });
    });

    test('a synchronous throw and an async error are both denials', () {
      fakeAsync((async) {
        expect(
          _resolve(
            async,
            ConsentGate(decider: () => throw StateError('sync')).decide(),
          ),
          isFalse,
        );
        expect(
          _resolve(
            async,
            ConsentGate(decider: () => Future<bool?>.error(Exception('x')))
                .decide(),
          ),
          isFalse,
        );
        expect(async.pendingTimers, isEmpty);
      });
    });
  });

  group('ConsentGate called more than once', () {
    test('every call asks the person again and gets its own answer', () async {
      var asked = 0;
      final answers = [true, false, true];
      final gate = ConsentGate(
        decider: () async {
          asked++;
          return answers.removeAt(0);
        },
      );
      expect(await gate.decide(), isTrue);
      expect(await gate.decide(), isFalse);
      expect(await gate.decide(), isTrue);
      expect(asked, 3);
    });

    test('concurrent calls are independent: one timing out does not deny the other', () async {
      final first = Completer<bool?>();
      final second = Completer<bool?>();
      final pending = [first, second];
      final gate = ConsentGate(
        decider: () => pending.removeAt(0).future,
        timeout: const Duration(milliseconds: 200),
      );
      final a = gate.decide();
      final b = gate.decide();
      second.complete(true);
      expect(await b, isTrue);
      first.complete(false);
      expect(await a, isFalse);
    });

    test('a denial is not sticky: the next call can approve', () async {
      final answers = <bool?>[null, true];
      final gate = ConsentGate(decider: () async => answers.removeAt(0));
      expect(await gate.decide(), isFalse);
      expect(await gate.decide(), isTrue);
    });

    test('a short real-clock timeout also denies (no fake clock)', () async {
      final gate = ConsentGate(
        decider: () => Completer<bool?>().future,
        timeout: const Duration(milliseconds: 10),
      );
      expect(await gate.decide(), isFalse);
    });
  });

  group('host approve() ordering', () {
    test('approve before any connection is a no-op', () {
      final link = FakeLink();
      final h = _host(link);
      expect(h.approve(), isFalse);
      expect(h.phase, HostPhase.disconnected);
      expect(h.mayStreamMedia, isFalse);
    });

    test(
      'approve in every pre-handshake phase is a no-op and keeps the phase',
      () {
        final h = _host(FakeLink());
        h.onConnected();
        expect(h.approve(), isFalse);
        expect(h.phase, HostPhase.awaitingHello);
        h.onMessage(helloMsg());
        expect(h.approve(), isFalse);
        expect(h.phase, HostPhase.awaitingHandshake);
        expect(h.mayStreamMedia, isFalse);
      },
    );

    test('a second approve returns false and changes nothing', () {
      final link = FakeLink();
      final h = _host(link);
      _toApproved(h);
      final sent = link.sent.length;
      expect(h.approve(), isFalse);
      expect(h.approve(), isFalse);
      expect(h.approved, isTrue);
      expect(link.sent.length, sent);
    });

    test('approve after stop() does not resurrect the session', () {
      final link = FakeLink();
      final h = _host(link);
      _toHandshaken(h);
      h.stop();
      expect(h.approve(), isFalse);
      expect(h.phase, HostPhase.ended);
      expect(h.mayStreamMedia, isFalse);
    });

    test('approve after an approved stop() is also refused', () {
      final h = _host(FakeLink());
      _toApproved(h);
      h.stop();
      expect(h.approve(), isFalse);
      expect(h.mayStreamMedia, isFalse);
    });

    test('approve after deny, link loss and a wrong secret is refused', () {
      for (final end in <void Function(HostSessionCore)>[
        (h) => h.deny(),
        (h) => h.onLinkLost(),
        (h) => h.disconnect(),
      ]) {
        final h = _host(FakeLink());
        _toHandshaken(h);
        end(h);
        expect(h.approve(), isFalse);
        expect(h.mayStreamMedia, isFalse);
      }
      final h = _host(FakeLink());
      h
        ..onConnected()
        ..onMessage(helloMsg())
        ..onMessage(handshakeMsg('wrong'));
      expect(h.approve(), isFalse);
      expect(h.phase, HostPhase.ended);
    });

    test('a late approve (the person tapped after a hang-up) is ignored', () {
      final link = FakeLink();
      final h = _host(link);
      _toHandshaken(h);
      h.onLinkLost();
      h.onConnected(); // a rejoin: new transport, nothing verified yet
      expect(h.approve(), isFalse);
      expect(h.phase, HostPhase.awaitingHello);
    });
  });

  group('no media and no collaboration before approval', () {
    test('mayStreamMedia is false in every phase except approved', () {
      final h = _host(FakeLink());
      expect(h.mayStreamMedia, isFalse);
      h.onConnected();
      expect(h.mayStreamMedia, isFalse);
      h.onMessage(helloMsg());
      expect(h.mayStreamMedia, isFalse);
      h.onMessage(handshakeMsg());
      expect(h.phase, HostPhase.awaitingApproval);
      expect(h.mayStreamMedia, isFalse);
      h.approve();
      expect(h.mayStreamMedia, isTrue);
    });

    test('every local collaboration action is refused and sends nothing', () {
      final link = FakeLink();
      final h = _host(link);
      _toHandshaken(h);
      final sent = link.sent.length;
      final c = h.collab;
      final results = [
        c.addAnnotation(arrow(1, CollabRole.host)),
        c.updateAnnotation(arrow(1, CollabRole.host)),
        c.removeAnnotation(wid(1)),
        c.clearAnnotations(),
        c.setFreeze(on: true),
        c.addMarker('x', 1),
      ];
      expect(results, everyElement(ApplyResult.rejectedUnavailable));
      expect(link.sent.length, sent);
    });

    test('inbound collaboration of every kind is dropped before approval', () {
      final link = FakeLink();
      final h = _host(link);
      _toHandshaken(h);
      final sent = link.sent.length;
      for (final t in [
        MessageType.annotationOp,
        MessageType.freezeFrame,
        MessageType.bookmarkOp,
        MessageType.timelineMarker,
        MessageType.streamFrame,
        MessageType.ping,
      ]) {
        h.onMessage(NetworkMessage.of(t, Uint8List(0)));
      }
      h.onMessage(annotationFrom(CollabRole.viewer, 1));
      expect(h.collab.endpoint.annotations.count, 0);
      expect(h.collab.endpoint.bookmarks.count, 0);
      expect(h.collab.endpoint.freeze.isFrozen, isFalse);
      expect(link.sent.length, sent);
      expect(link.disconnects, 0);
    });

    test('a viewer that never completes the handshake never gets media', () {
      final h = _host(FakeLink());
      h
        ..onConnected()
        ..onMessage(helloMsg());
      expect(h.approve(), isFalse);
      expect(h.mayStreamMedia, isFalse);
    });

    test(
      'approved: collaboration opens only for bits both sides advertised',
      () {
        final link = FakeLink();
        final h = _host(link);
        h
          ..onConnected()
          ..onMessage(helloMsg(features: PeerFeatures.annotations))
          ..onMessage(handshakeMsg());
        h.approve();
        expect(
          h.collab.addAnnotation(arrow(1, CollabRole.host)),
          ApplyResult.applied,
        );
        expect(h.collab.setFreeze(on: true), ApplyResult.rejectedUnavailable);
        expect(h.collab.addMarker('x', 1), ApplyResult.rejectedUnavailable);
      },
    );
  });

  group('every reset path clears approval', () {
    final paths = <String, void Function(HostSessionCore, FakeLink)>{
      'onLinkLost': (h, _) => h.onLinkLost(),
      'onConnected (rejoin)': (h, _) => h.onConnected(),
      'stop': (h, _) => h.stop(),
      'deny': (h, _) => h.deny(),
      'disconnect': (h, _) => h.disconnect(),
    };
    paths.forEach((name, reset) {
      test(name, () {
        final link = FakeLink();
        final h = _host(link);
        _toApproved(h);
        h.onMessage(annotationFrom(CollabRole.viewer, 1));
        expect(h.mayStreamMedia, isTrue);
        reset(h, link);
        expect(h.approved, isFalse);
        expect(h.mayStreamMedia, isFalse);
        expect(h.peerHello, isNull);
        expect(h.collab.endpoint.annotations.count, 0);
        expect(
          h.collab.addAnnotation(arrow(2, CollabRole.host)),
          ApplyResult.rejectedUnavailable,
        );
        expect(h.approve(), isFalse);
      });
    });

    test(
      'approval does not survive a rejoin, even after tolerated unknown types',
      () {
        final h = _host(FakeLink());
        _toApproved(h);
        h.onMessage(
          NetworkMessage(typeValue: 250, timestampTicks: 0, data: Uint8List(0)),
        );
        expect(h.approved, isTrue);
        h.onLinkLost();
        h.onConnected();
        h.onMessage(helloMsg());
        h.onMessage(handshakeMsg());
        expect(h.approved, isFalse, reason: 'needs a fresh approve()');
        expect(h.phase, HostPhase.awaitingApproval);
      },
    );

    for (final bad in <String, void Function(HostSessionCore)>{
      'wrong secret': (h) {
        h
          ..onConnected()
          ..onMessage(helloMsg())
          ..onMessage(handshakeMsg('nope'));
      },
      'v1 peer': (h) {
        h
          ..onConnected()
          ..onMessage(handshakeMsg());
      },
      'non-hello first message': (h) {
        h
          ..onConnected()
          ..onMessage(empty(MessageType.ping));
      },
      'version mismatch': (h) {
        h
          ..onConnected()
          ..onMessage(helloMsg(version: 9));
      },
      'no common codec': (h) {
        h
          ..onConnected()
          ..onMessage(helloMsg(codecs: Codecs.jpeg));
      },
      'non-handshake after hello': (h) {
        h
          ..onConnected()
          ..onMessage(helloMsg())
          ..onMessage(empty(MessageType.ping));
      },
    }.entries) {
      test('failure path "${bad.key}" ends the session, unapproved', () {
        final link = FakeLink();
        final h = _host(link);
        bad.value(h);
        expect(h.phase, HostPhase.ended);
        expect(link.disconnects, 1);
        expect(h.approve(), isFalse);
        expect(h.mayStreamMedia, isFalse);
        // Anything the peer sends afterwards is dropped silently.
        final sent = link.sent.length;
        h.onMessage(helloMsg());
        h.onMessage(handshakeMsg());
        expect(link.sent.length, sent);
      });
    }

    test('viewer core: every reset path clears the inferred host approval', () {
      for (final reset in <void Function(ViewerSessionCore)>[
        (v) => v.onLinkLost(),
        (v) => v.onConnected(),
        (v) => v.disconnect(),
      ]) {
        final link = FakeLink();
        final v = ViewerSessionCore(link: link, secret: secret);
        v.onConnected();
        v.onMessage(helloMsg(type: MessageType.helloAck));
        v.onMessage(empty(MessageType.handshakeOk));
        v.onMessage(empty(MessageType.ping)); // first traffic implies approval
        expect(v.hostApproved, isTrue);
        reset(v);
        expect(v.hostApproved, isFalse);
        expect(v.collab.addMarker('x', 1), ApplyResult.rejectedUnavailable);
      }
    });

    test('viewer: a HelloRejected or HandshakeFailed never approves', () {
      for (final reply in [
        helloMsg(type: MessageType.helloRejected),
        empty(MessageType.handshakeFailed),
      ]) {
        final link = FakeLink();
        final v = ViewerSessionCore(link: link, secret: secret);
        v.onConnected();
        v.onMessage(reply);
        expect(v.phase, ViewerPhase.ended);
        expect(v.hostApproved, isFalse);
        expect(link.disconnects, 1);
      }
    });
  });
}
