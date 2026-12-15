import 'dart:async';
import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';
import 'package:pixelwizard_flutter/signaling/web_socket_adapter.dart';

class FakeSocket implements SignalSocket {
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
  void deliverRaw(String text) => _in.add(text);
  void drop() => unawaited(_in.close());

  List<String> get sentTypes => [for (final m in sent) m['type']! as String];
}

class Harness {
  Harness({Duration? resume, Duration? rejoin}) {
    client = SignalingClient(
      url: Uri.parse('wss://router.example.org/signal'),
      connector: (url) async {
        final s = FakeSocket();
        sockets.add(s);
        return s;
      },
      clock: () => now,
      resumeWindow: resume ?? defaultResumeWindow,
      rejoinWindow: rejoin ?? defaultRejoinWindow,
    );
  }

  late final SignalingClient client;
  final List<FakeSocket> sockets = [];
  DateTime now = DateTime.utc(2026);
  FakeSocket get socket => sockets.last;
}

Future<void> _settle() => Future<void>.delayed(Duration.zero);

void main() {
  test('host: register, registered, peer-joined, relayed offer/answer', () async {
    final h = Harness();
    await h.client.startHost();
    expect(h.socket.sentTypes, ['register']);
    expect(h.client.state, SignalState.registering);

    h.socket.deliver(const SignalRegistered(code: 'K7Q2MX', resumeToken: 'tok'));
    await _settle();
    expect(h.client.state, SignalState.waitingForPeer);
    expect(h.client.code, 'K7Q2MX');

    h.socket.deliver(const SignalPeerJoined(rejoinToken: 'r1'));
    await _settle();
    expect(h.client.state, SignalState.paired);

    h.client.sendOffer('sdp-offer');
    h.client.sendCandidate('candidate:1', sdpMid: '0', sdpMLineIndex: 0);
    h.client.sendEndOfCandidates();
    expect(h.socket.sentTypes,
        ['register', 'offer', 'candidate', 'end-of-candidates']);
    h.socket.deliver(const SignalAnswer('sdp-answer'));
    await _settle();
    expect(h.client.state, SignalState.paired);
  });

  test('viewer: join normalises the code and stores joined data', () async {
    final h = Harness();
    await h.client.startViewer(' k7q-2mx ');
    expect(h.socket.sent.single, {'v': 1, 'type': 'join', 'code': 'K7Q2MX'});
    h.socket.deliver(const SignalJoined(
        turn: TurnCredentials(
            urls: ['turn:turn.example.org:3478'], username: 'u', credential: 'c'),
        rejoinToken: 'r1'));
    await _settle();
    expect(h.client.state, SignalState.paired);
    expect(h.client.turn!.username, 'u');
  });

  test('viewer: an invalid code never opens a socket', () async {
    final h = Harness();
    await expectLater(h.client.startViewer('K7Q2M0'), throwsFormatException);
    expect(h.sockets, isEmpty);
    expect(h.client.state, SignalState.idle);
  });

  test('viewer: code-unknown error ends the session and closes the socket', () async {
    final h = Harness();
    await h.client.startViewer('K7Q2MX');
    h.socket.deliver(const SignalError(code: SignalErrorCode.codeUnknown));
    await _settle();
    expect(h.client.state, SignalState.ended);
    expect(h.client.lastError!.code, 'code-unknown');
    expect(h.socket.closed, isTrue);
  });

  test('unknown message types are ignored', () async {
    final h = Harness();
    await h.client.startHost();
    h.socket.deliverRaw('{"v":1,"type":"from-the-future"}');
    await _settle();
    expect(h.client.state, SignalState.registering);
    expect(h.client.failure, isNull);
  });

  test('malformed or illegal router messages end the session', () async {
    for (final bad in [
      'garbage',
      '{"v":2,"type":"registered"}',
      '{"v":1,"type":"joined"}', // illegal while registering
    ]) {
      final h = Harness();
      await h.client.startHost();
      h.socket.deliverRaw(bad);
      await _settle();
      expect(h.client.state, SignalState.ended, reason: bad);
      expect(h.client.failure, isNotNull, reason: bad);
    }
  });

  test('oversized frame ends the session', () async {
    final h = Harness();
    await h.client.startHost();
    h.socket.deliverRaw('x' * (maxSignalFrame + 1));
    await _settle();
    expect(h.client.state, SignalState.ended);
  });

  test('send before pairing is refused locally', () async {
    final h = Harness();
    await h.client.startHost();
    expect(() => h.client.sendOffer('x'), throwsA(isA<IllegalSignalTransition>()));
    expect(h.socket.sentTypes, ['register']);
  });

  test('host resume within 60 s', () async {
    final h = Harness();
    await h.client.startHost();
    h.socket.deliver(const SignalRegistered(code: 'K7Q2MX', resumeToken: 'tok'));
    await _settle();
    h.socket.drop();
    await _settle();
    expect(h.client.state, SignalState.resumePending);

    h.now = h.now.add(const Duration(seconds: 59));
    await h.client.resume();
    expect(h.sockets.length, 2);
    expect(h.socket.sent.single, {'v': 1, 'type': 'resume', 'resumeToken': 'tok'});
    h.socket.deliver(const SignalResumed('K7Q2MX'));
    await _settle();
    expect(h.client.state, SignalState.waitingForPeer);
  });

  test('host resume after 60 s is refused and ends', () async {
    final h = Harness();
    await h.client.startHost();
    h.socket.deliver(const SignalRegistered(code: 'K7Q2MX', resumeToken: 'tok'));
    await _settle();
    h.socket.drop();
    await _settle();
    h.now = h.now.add(const Duration(seconds: 61));
    await expectLater(h.client.resume(), throwsA(isA<SignalWindowExpired>()));
    expect(h.client.state, SignalState.ended);
    expect(h.sockets.length, 1);
  });

  test('rejoin swaps in the new rejoin token and honours peerPresent', () async {
    final h = Harness();
    await h.client.startViewer('K7Q2MX');
    h.socket.deliver(const SignalJoined(rejoinToken: 'r1'));
    await _settle();
    h.socket.drop();
    await _settle();
    expect(h.client.state, SignalState.rejoinPending);

    await h.client.rejoin();
    expect(h.socket.sent.single, {'v': 1, 'type': 'rejoin', 'rejoinToken': 'r1'});
    h.socket.deliver(const SignalRejoined(rejoinToken: 'r2', peerPresent: false));
    await _settle();
    expect(h.client.state, SignalState.peerDropped);

    h.socket.deliver(const SignalPeerRejoined());
    await _settle();
    expect(h.client.state, SignalState.paired);

    // The spent token is gone: a second drop rejoins with r2.
    h.socket.drop();
    await _settle();
    await h.client.rejoin();
    expect(h.socket.sent.single['rejoinToken'], 'r2');
  });

  test('rejoin after the window is refused', () async {
    final h = Harness();
    await h.client.startViewer('K7Q2MX');
    h.socket.deliver(const SignalJoined(rejoinToken: 'r1'));
    await _settle();
    h.socket.drop();
    await _settle();
    h.now = h.now.add(const Duration(seconds: 31));
    await expectLater(h.client.rejoin(), throwsA(isA<SignalWindowExpired>()));
    expect(h.client.state, SignalState.ended);
  });

  test('peer-dropped / peer-rejoined are surfaced on the message stream', () async {
    final h = Harness();
    await h.client.startHost();
    h.socket.deliver(const SignalRegistered(code: 'K7Q2MX', resumeToken: 't'));
    h.socket.deliver(const SignalPeerJoined(rejoinToken: 'r'));
    await _settle();
    final seen = <String>[];
    final sub = h.client.messages.listen((m) => seen.add(m.type));
    h.socket.deliver(const SignalPeerDropped());
    h.socket.deliver(const SignalPeerRejoined());
    await _settle();
    await sub.cancel();
    expect(seen, ['peer-dropped', 'peer-rejoined']);
  });

  test('bye ends and closes', () async {
    final h = Harness();
    await h.client.startViewer('K7Q2MX');
    h.socket.deliver(const SignalJoined());
    await _settle();
    final socket = h.socket;
    await h.client.bye(reason: 'user-ended');
    expect(socket.sent.last, {'v': 1, 'type': 'bye', 'reason': 'user-ended'});
    expect(h.client.state, SignalState.ended);
    expect(socket.closed, isTrue);
  });

  test('web_socket_channel adapter talks to a local server', () async {
    final server = await HttpServer.bind(InternetAddress.loopbackIPv4, 0);
    addTearDown(() => server.close(force: true));
    unawaited(() async {
      await for (final req in server) {
        final ws = await WebSocketTransformer.upgrade(req);
        ws.listen((Object? data) {
          if (data is String) ws.add(data); // echo
        });
      }
    }());
    final socket =
        await connectWebSocket(Uri.parse('ws://127.0.0.1:${server.port}/signal'));
    final first = socket.frames.first;
    socket.send(const SignalRegister().encode());
    expect(parseSignal(await first.timeout(const Duration(seconds: 5))),
        isA<SignalRegister>());
    await socket.close();
  });
}
