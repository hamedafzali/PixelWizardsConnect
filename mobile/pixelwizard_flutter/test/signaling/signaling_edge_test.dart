import 'dart:async';
import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';

class _Socket implements SignalSocket {
  final StreamController<String> _in = StreamController<String>();
  final List<Map<String, Object?>> sent = [];
  bool closed = false;

  @override
  Stream<String> get frames => _in.stream;

  @override
  void send(String text) => sent.add(jsonDecode(text) as Map<String, Object?>);

  @override
  Future<void> close() async {
    closed = true;
    if (!_in.isClosed) unawaited(_in.close());
  }

  void deliver(SignalMessage m) => _in.add(m.encode());
  void raw(String text) => _in.add(text);
  void drop() => unawaited(_in.close());
}

class _Rig {
  _Rig() {
    client = SignalingClient(
      url: Uri.parse('wss://router.example.org/signal'),
      connector: (url) async {
        final s = _Socket();
        sockets.add(s);
        return s;
      },
      clock: () => now,
    );
  }
  late final SignalingClient client;
  final List<_Socket> sockets = [];
  DateTime now = DateTime.utc(2026);
  _Socket get socket => sockets.last;

  Future<void> settle() => Future<void>.delayed(Duration.zero);

  Future<void> hostRegistered({String token = 'tok'}) async {
    await client.startHost();
    socket.deliver(SignalRegistered(code: 'K7Q2MX', resumeToken: token));
    await settle();
  }

  Future<void> hostPaired({String rejoin = 'r1'}) async {
    await hostRegistered();
    socket.deliver(SignalPeerJoined(rejoinToken: rejoin));
    await settle();
  }

  Future<void> viewerJoined({String? rejoin = 'r1'}) async {
    await client.startViewer('K7Q2MX');
    socket.deliver(SignalJoined(rejoinToken: rejoin));
    await settle();
  }
}

void main() {
  group('unknown message types', () {
    for (final unknown in [
      '{"v":1,"type":"from-the-future"}',
      '{"v":1,"type":"from-the-future","extra":{"a":[1,2,3]}}',
      '{"v":1,"type":"REGISTERED"}',
      '{"v":1,"type":"registered "}',
    ]) {
      test('ignored while registering: $unknown', () async {
        final r = _Rig();
        await r.client.startHost();
        final seen = <SignalMessage>[];
        final sub = r.client.messages.listen(seen.add);
        r.socket.raw(unknown);
        await r.settle();
        await sub.cancel();
        expect(r.client.state, SignalState.registering);
        expect(r.client.failure, isNull);
        expect(r.client.code, isNull);
        expect(seen, isEmpty);
        expect(r.socket.closed, isFalse);
      });
    }

    test(
      'ignored in waitingForPeer, paired and peerDropped, state unchanged',
      () async {
        final r = _Rig();
        await r.hostRegistered();
        r.socket.raw('{"v":1,"type":"mystery"}');
        await r.settle();
        expect(r.client.state, SignalState.waitingForPeer);

        r.socket.deliver(const SignalPeerJoined(rejoinToken: 'r'));
        await r.settle();
        r.socket.raw('{"v":1,"type":"mystery"}');
        await r.settle();
        expect(r.client.state, SignalState.paired);

        r.socket.deliver(const SignalPeerDropped());
        await r.settle();
        r.socket.raw('{"v":1,"type":"mystery"}');
        await r.settle();
        expect(r.client.state, SignalState.peerDropped);
        expect(r.client.failure, isNull);
      },
    );

    test('an unknown type does not clobber remembered tokens', () async {
      final r = _Rig();
      await r.hostRegistered(token: 'keep');
      r.socket.raw(
        '{"v":1,"type":"mystery","resumeToken":"evil","code":"ZZZZZZ"}',
      );
      await r.settle();
      expect(r.client.code, 'K7Q2MX');
      r.socket.drop();
      await r.settle();
      await r.client.resume();
      expect(r.socket.sent.single['resumeToken'], 'keep');
    });
  });

  group('malformed frames fail closed without throwing', () {
    final bad = <String>[
      '',
      '   ',
      '{',
      'null',
      '42',
      '"registered"',
      '[]',
      '[{"v":1,"type":"registered"}]',
      '{}',
      '{"v":1}',
      '{"type":"registered"}',
      '{"v":"1","type":"registered"}',
      '{"v":1.5,"type":"registered"}',
      '{"v":null,"type":"registered"}',
      '{"v":1,"type":7}',
      '{"v":1,"type":""}', // an empty type counts as missing
      '{"v":0,"type":"registered"}',
      '{"v":2,"type":"registered"}',
      '{"v":1,"type":"registered"}', // required fields missing
      '{"v":1,"type":"registered","code":7,"resumeToken":"t"}',
      '\u0000\u0001\u0002',
      '��',
    ];
    for (final text in bad) {
      test('ends the session: ${jsonEncode(text)}', () async {
        final r = _Rig();
        await r.client.startHost();
        final seen = <SignalMessage>[];
        final sub = r.client.messages.listen(seen.add);
        r.socket.raw(text);
        await r.settle();
        await sub.cancel();
        expect(r.client.state, SignalState.ended);
        expect(r.client.failure, isNotNull);
        expect(r.socket.closed, isTrue);
        expect(seen, isEmpty);
        expect(r.client.code, isNull);
      });
    }

    test('after the session ended, further frames are ignored', () async {
      final r = _Rig();
      await r.client.startHost();
      final s = r.socket;
      s.raw('garbage');
      await r.settle();
      final failure = r.client.failure;
      expect(r.client.state, SignalState.ended);
      // The controller is closed by the client; this must not revive anything.
      expect(() => s.raw('{"v":1,"type":"registered"}'), throwsStateError);
      expect(r.client.state, SignalState.ended);
      expect(r.client.failure, same(failure));
    });

    test(
      'a malformed frame after pairing ends the session and blocks rejoin',
      () async {
        final r = _Rig();
        await r.hostPaired();
        r.socket.raw('not json');
        await r.settle();
        expect(r.client.state, SignalState.ended);
        await expectLater(
          r.client.rejoin(),
          throwsA(isA<IllegalSignalTransition>()),
        );
        expect(r.sockets.length, 1);
      },
    );

    test(
      'exactly maxSignalFrame is accepted by size, one more is not',
      () async {
        final r = _Rig();
        await r.client.startHost();
        // Unknown type padded to exactly the cap: size check passes, ignored.
        const head = '{"v":1,"type":"x","pad":"';
        const tail = '"}';
        final pad = 'a' * (maxSignalFrame - head.length - tail.length);
        final frame = '$head$pad$tail';
        expect(frame.length, maxSignalFrame);
        r.socket.raw(frame);
        await r.settle();
        expect(r.client.state, SignalState.registering);
        r.socket.raw('$frame ');
        await r.settle();
        expect(r.client.state, SignalState.ended);
      },
    );
  });

  group('resume (host, before pairing)', () {
    test(
      'uses the token from registered, and again after a second drop',
      () async {
        final r = _Rig();
        await r.hostRegistered(token: 'tok-1');
        r.socket.drop();
        await r.settle();
        await r.client.resume();
        expect(r.socket.sent.single, {
          'v': 1,
          'type': 'resume',
          'resumeToken': 'tok-1',
        });
        r.socket.deliver(const SignalResumed('K7Q2MX'));
        await r.settle();
        expect(r.client.state, SignalState.waitingForPeer);

        r.socket.drop();
        await r.settle();
        await r.client.resume();
        expect(r.sockets.length, 3);
        expect(r.socket.sent.single['resumeToken'], 'tok-1');
      },
    );

    test(
      'exactly 60 s after the drop still resumes; 60 s + 1 ms does not',
      () async {
        final ok = _Rig();
        await ok.hostRegistered();
        ok.socket.drop();
        await ok.settle();
        ok.now = ok.now.add(const Duration(seconds: 60));
        await ok.client.resume();
        expect(ok.sockets.length, 2);

        final late = _Rig();
        await late.hostRegistered();
        late.socket.drop();
        await late.settle();
        late.now = late.now.add(const Duration(seconds: 60, milliseconds: 1));
        await expectLater(
          late.client.resume(),
          throwsA(isA<SignalWindowExpired>()),
        );
        expect(late.client.state, SignalState.ended);
        expect(late.sockets.length, 1);
      },
    );

    test('the window is measured from the LAST drop, not the first', () async {
      final r = _Rig();
      await r.hostRegistered();
      r.socket.drop();
      await r.settle();
      r.now = r.now.add(const Duration(seconds: 50));
      await r.client.resume();
      r.socket.deliver(const SignalResumed('K7Q2MX'));
      await r.settle();
      r.socket.drop(); // second drop at t = 50 s
      await r.settle();
      r.now = r.now.add(
        const Duration(seconds: 50),
      ); // t = 100 s, 50 s after drop
      await r.client.resume();
      expect(r.sockets.length, 3);
    });

    test('resume without registering first touches nothing', () async {
      final r = _Rig();
      await expectLater(
        r.client.resume(),
        throwsA(isA<IllegalSignalTransition>()),
      );
      expect(r.sockets, isEmpty);
    });

    test('resume once paired is illegal (use rejoin)', () async {
      final r = _Rig();
      await r.hostPaired(rejoin: 'rj');
      r.socket.drop();
      await r.settle();
      expect(r.client.state, SignalState.rejoinPending);
      await expectLater(
        r.client.resume(),
        throwsA(isA<IllegalSignalTransition>()),
      );
      await r.client.rejoin();
      expect(r.socket.sent.single, {
        'v': 1,
        'type': 'rejoin',
        'rejoinToken': 'rj',
      });
    });

    test('a rejected resume ends the session', () async {
      final r = _Rig();
      await r.hostRegistered();
      r.socket.drop();
      await r.settle();
      await r.client.resume();
      r.socket.deliver(const SignalError(code: SignalErrorCode.codeUnknown));
      await r.settle();
      expect(r.client.state, SignalState.ended);
      expect(r.client.lastError!.code, 'code-unknown');
    });
  });

  group('rejoin window (paired)', () {
    test('exactly 30 s still rejoins; 30 s + 1 ms does not', () async {
      final ok = _Rig();
      await ok.viewerJoined();
      ok.socket.drop();
      await ok.settle();
      ok.now = ok.now.add(const Duration(seconds: 30));
      await ok.client.rejoin();
      expect(ok.sockets.length, 2);

      final late = _Rig();
      await late.viewerJoined();
      late.socket.drop();
      await late.settle();
      late.now = late.now.add(const Duration(seconds: 30, milliseconds: 1));
      await expectLater(
        late.client.rejoin(),
        throwsA(isA<SignalWindowExpired>()),
      );
      expect(late.client.state, SignalState.ended);
      expect(late.sockets.length, 1);
    });

    test(
      'after expiry the session cannot be revived by another attempt',
      () async {
        final r = _Rig();
        await r.viewerJoined();
        r.socket.drop();
        await r.settle();
        r.now = r.now.add(const Duration(minutes: 5));
        await expectLater(
          r.client.rejoin(),
          throwsA(isA<SignalWindowExpired>()),
        );
        r.now = r.now.subtract(const Duration(minutes: 5));
        await expectLater(
          r.client.rejoin(),
          throwsA(isA<IllegalSignalTransition>()),
        );
        expect(r.sockets.length, 1);
      },
    );

    test('a joined without a rejoin token cannot rejoin', () async {
      final r = _Rig();
      await r.viewerJoined(rejoin: null);
      r.socket.drop();
      await r.settle();
      await expectLater(
        r.client.rejoin(),
        throwsA(isA<IllegalSignalTransition>()),
      );
      expect(r.sockets.length, 1);
    });

    test('a refused rejoin from the router ends the session', () async {
      final r = _Rig();
      await r.viewerJoined();
      r.socket.drop();
      await r.settle();
      await r.client.rejoin();
      r.socket.deliver(const SignalError(code: SignalErrorCode.rejoinRejected));
      await r.settle();
      expect(r.client.state, SignalState.ended);
    });

    test('a socket drop while rejoining is final', () async {
      final r = _Rig();
      await r.viewerJoined();
      r.socket.drop();
      await r.settle();
      await r.client.rejoin();
      r.socket.drop();
      await r.settle();
      expect(r.client.state, SignalState.ended);
      await expectLater(
        r.client.rejoin(),
        throwsA(isA<IllegalSignalTransition>()),
      );
    });
  });
}
