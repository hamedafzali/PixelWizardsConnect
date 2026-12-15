import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';

final Matcher _bad = throwsA(isA<SignalFormatException>());

void main() {
  group('envelope', () {
    test('unknown type is ignored', () {
      expect(parseSignal('{"v":1,"type":"future-thing","x":1}'), isNull);
    });

    test('bad JSON, non-object, missing v, wrong v, missing type', () {
      expect(() => parseSignal('nope'), _bad);
      expect(() => parseSignal('[]'), _bad);
      expect(() => parseSignal('{"type":"register"}'), _bad);
      expect(() => parseSignal('{"v":"1","type":"register"}'), _bad);
      expect(() => parseSignal('{"v":2,"type":"register"}'), _bad);
      expect(() => parseSignal('{"v":1}'), _bad);
      expect(() => parseSignal('{"v":1,"type":""}'), _bad);
      expect(() => parseSignal('{"v":1,"type":7}'), _bad);
    });

    test('field type errors on known types', () {
      expect(() => parseSignal('{"v":1,"type":"join"}'), _bad);
      expect(() => parseSignal('{"v":1,"type":"join","code":5}'), _bad);
      expect(() => parseSignal('{"v":1,"type":"offer"}'), _bad);
      expect(() => parseSignal('{"v":1,"type":"registered","code":"A"}'), _bad);
      expect(
          () => parseSignal(
              '{"v":1,"type":"rejoined","rejoinToken":"t"}'),
          _bad);
      expect(
          () => parseSignal(
              '{"v":1,"type":"candidate","candidate":"c","sdpMLineIndex":"0"}'),
          _bad);
      expect(
          () => parseSignal(
              '{"v":1,"type":"joined","turn":{"urls":[1],"username":"u","credential":"c"}}'),
          _bad);
    });

    test('phase 7 messages parse', () {
      final r = parseSignal(
          '{"v":1,"type":"rejoined","rejoinToken":"t2","peerPresent":false}')!;
      expect(r, isA<SignalRejoined>());
      expect((r as SignalRejoined).peerPresent, isFalse);
      expect(parseSignal('{"v":1,"type":"peer-dropped"}'), isA<SignalPeerDropped>());
      expect(parseSignal('{"v":1,"type":"peer-rejoined"}'), isA<SignalPeerRejoined>());
      expect(parseSignal('{"v":1,"type":"rejoin","rejoinToken":"t"}'), isA<SignalRejoin>());
    });
  });

  group('TURN to ICE servers', () {
    test('keeps only turn/stun URLs, caps the count', () {
      final t = TurnCredentials(
        urls: [
          'turn:turn.example.org:3478',
          'http://evil.example.org',
          for (var i = 0; i < 20; i++) 'stun:s$i.example.org',
        ],
        username: 'u',
        credential: 'c',
      );
      final ice = t.toIceServers().single;
      expect((ice['urls']! as List<Object?>).length, 8);
      expect((ice['urls']! as List<Object?>).contains('http://evil.example.org'),
          isFalse);
    });

    test('nothing usable gives no servers', () {
      const t = TurnCredentials(urls: ['ftp://x'], username: 'u', credential: 'c');
      expect(t.toIceServers(), isEmpty);
    });
  });

  group('code normalisation', () {
    test('trims, upper-cases, drops spaces and dashes', () {
      expect(normalizeCode(' k7q-2mx '), 'K7Q2MX');
      expect(normalizeCode('k7q 2mx'), 'K7Q2MX');
    });

    test('alphabet excludes I O 0 1', () {
      expect(codeAlphabet, 'ABCDEFGHJKLMNPQRSTUVWXYZ23456789');
      expect(codeAlphabet.length, 32);
      for (final c in ['I', 'O', '0', '1']) {
        expect(codeAlphabet.contains(c), isFalse);
      }
    });

    test('validity', () {
      expect(isValidCode('K7Q2MX'), isTrue);
      expect(isValidCode('K7Q2M'), isFalse);
      expect(isValidCode('K7Q2MXX'), isFalse);
      expect(isValidCode('K7Q2MI'), isFalse);
      expect(isValidCode('K7Q2M0'), isFalse);
      expect(isValidCode('k7q2mx'), isFalse);
      expect(isValidCode(''), isFalse);
    });
  });
}
