import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

Uint8List _bytes(List<int> v) => Uint8List.fromList(v);

Uint8List _i32(int v) =>
    (Uint8List(4)..buffer.asByteData().setInt32(0, v, Endian.little));

void main() {
  group('ticks', () {
    test('unix epoch maps to the .NET constant', () {
      expect(ticksFromDateTime(DateTime.utc(1970)), unixEpochTicks);
      expect(dateTimeFromTicks(unixEpochTicks), DateTime.utc(1970));
    });

    test('round trip at microsecond precision', () {
      final t = DateTime.utc(2026, 5, 4, 3, 2, 1, 123, 456);
      expect(dateTimeFromTicks(ticksFromDateTime(t)), t);
    });

    test('fixture ticks 638000000000000000 is a 2022 date', () {
      expect(dateTimeFromTicks(638000000000000000).year, 2022);
    });
  });

  group('NetworkMessage', () {
    test('encode/decode round trip', () {
      final m = NetworkMessage.of(MessageType.ping, _bytes([1, 2, 3]), ticks: 99);
      final back = NetworkMessage.decode(m.encode());
      expect(back.type, MessageType.ping);
      expect(back.timestampTicks, 99);
      expect(back.data, [1, 2, 3]);
    });

    test('unknown type is skipped, not an error', () {
      final frame = NetworkMessage(
              typeValue: 250, timestampTicks: 1, data: _bytes([9]))
          .encode();
      final m = NetworkMessage.decode(frame);
      expect(m.isUnknown, isTrue);
      expect(m.type, isNull);
      expect(m.typeValue, 250);
      expect(channelLabelFor(MessagePlane.control), 'control');
    });

    test('inner length overrun is InvalidData', () {
      final frame = NetworkMessage(
              typeValue: 30, timestampTicks: 1, data: _bytes([1, 2]))
          .encode();
      final cut = Uint8List.sublistView(frame, 0, frame.length - 1);
      expect(() => NetworkMessage.decode(cut),
          throwsA(isA<InvalidDataException>()));
    });

    test('negative inner length is InvalidData', () {
      final frame = Uint8List.fromList(
          [30, ...Uint8List(8), ..._i32(-1), 0, 0]);
      expect(() => NetworkMessage.decode(frame),
          throwsA(isA<InvalidDataException>()));
    });

    test('short header is InvalidData', () {
      expect(() => NetworkMessage.decode(_bytes([30, 1, 2])),
          throwsA(isA<InvalidDataException>()));
    });

    test('planes and channels', () {
      expect(MessageType.streamFrame.plane, MessagePlane.media);
      expect(MessageType.fullScreen.plane, MessagePlane.media);
      expect(MessageType.screenDelta.plane, MessagePlane.media);
      expect(MessageType.annotationOp.plane, MessagePlane.control);
      expect(MessageType.hello.plane, MessagePlane.control);
      expect(channelLabelFor(MessagePlane.media), 'media-jpeg');
    });

    test('input and AI classification', () {
      for (var v = 20; v <= 26; v++) {
        expect(isInputTypeValue(v), isTrue);
      }
      expect(isInputTypeValue(19), isFalse);
      expect(isInputTypeValue(27), isFalse);
      for (var v = 110; v <= 114; v++) {
        expect(isAiTypeValue(v), isTrue);
        expect(MessageType.fromValue(v)!.isAi, isTrue);
      }
      expect(isAiTypeValue(115), isFalse);
    });
  });

  group('TCP outer length', () {
    test('round trip', () {
      final m = NetworkMessage.of(MessageType.pong, _bytes([5]), ticks: 7);
      final back = NetworkMessage.decodeTcp(m.encodeTcp());
      expect(back.type, MessageType.pong);
    });

    for (final bad in [0, -5, maxFrameSize + 1]) {
      test('outer length $bad is a FramingException', () {
        expect(() => NetworkMessage.decodeTcp(_i32(bad)),
            throwsA(isA<FramingException>()));
        expect(() => TcpFrameReader().add(_i32(bad)),
            throwsA(isA<FramingException>()));
      });
    }

    test('reader handles split and coalesced input', () {
      final a = NetworkMessage.of(MessageType.ping, _bytes([1]), ticks: 1)
          .encodeTcp();
      final b = NetworkMessage.of(MessageType.pong, _bytes([2]), ticks: 2)
          .encodeTcp();
      final all = Uint8List.fromList([...a, ...b]);
      final reader = TcpFrameReader();
      final out = <NetworkMessage>[];
      for (var i = 0; i < all.length; i += 3) {
        out.addAll(reader.add(Uint8List.sublistView(
            all, i, i + 3 > all.length ? all.length : i + 3)));
      }
      expect(out.map((m) => m.type), [MessageType.ping, MessageType.pong]);
      expect(reader.pendingBytes, 0);
    });

    test('malformed inner length is distinct from framing', () {
      final inner = Uint8List.fromList([30, ...Uint8List(8), ..._i32(99)]);
      final unit = Uint8List.fromList([..._i32(inner.length), ...inner]);
      expect(() => NetworkMessage.decodeTcp(unit),
          throwsA(isA<InvalidDataException>()));
    });
  });

  group('Hello', () {
    test('writes the Features byte only when non-zero', () {
      const h = HelloMessage(role: PeerRole.shareOnly, codecs: Codecs.h264);
      expect(h.encode().length, 4);
      const f = HelloMessage(
          role: PeerRole.shareOnly,
          codecs: Codecs.h264,
          features: PeerFeatures.annotations);
      expect(f.encode().length, 5);
    });

    test('reserved feature bits are masked on send and receive', () {
      final h = HelloMessage.decode(_bytes([2, 2, 2, 1, 0xF5]));
      expect(h.features, 5);
      const withReserved = HelloMessage(
          role: PeerRole.full, codecs: 1, features: 0xF0 | 1);
      expect(withReserved.encode().last, 1);
    });

    test('trailing bytes after Features are ignored', () {
      final h = HelloMessage.decode(_bytes([2, 1, 1, 1, 1, 9, 9]));
      expect(h.features, 1);
    });

    test('truncated and unknown role', () {
      expect(() => HelloMessage.decode(_bytes([2, 1, 1])),
          throwsA(isA<InvalidDataException>()));
      expect(() => HelloMessage.decode(_bytes([2, 9, 1, 1])),
          throwsA(isA<InvalidDataException>()));
    });

    test('bothSupport requires both peers', () {
      const a = HelloMessage(
          role: PeerRole.shareOnly, codecs: 2, features: PeerFeatures.annotations);
      const b = HelloMessage(role: PeerRole.shareOnly, codecs: 2);
      expect(HelloMessage.bothSupport(a, a, PeerFeatures.annotations), isTrue);
      expect(HelloMessage.bothSupport(a, b, PeerFeatures.annotations), isFalse);
      expect(HelloMessage.bothSupport(a, null, PeerFeatures.annotations), isFalse);
    });

    test('negotiator', () {
      const local = HelloMessage(role: PeerRole.shareOnly, codecs: Codecs.h264);
      expect(
          HelloNegotiator.evaluate(local,
              const HelloMessage(protocolVersion: 1, role: PeerRole.full, codecs: 3)),
          HelloRejectReason.versionMismatch);
      expect(
          HelloNegotiator.evaluate(
              local, const HelloMessage(role: PeerRole.full, codecs: Codecs.jpeg)),
          HelloRejectReason.incompatibleCapabilities);
      expect(
          HelloNegotiator.evaluate(
              local, const HelloMessage(role: PeerRole.full, codecs: 3)),
          isNull);
    });

    test('HelloRejected round trip and malformed', () {
      const r = HelloRejectedMessage(
          reason: HelloRejectReason.versionMismatch, message: 'vérsion');
      final back = HelloRejectedMessage.decode(r.encode());
      expect(back.reason, HelloRejectReason.versionMismatch);
      expect(back.message, 'vérsion');
      expect(() => HelloRejectedMessage.decode(_bytes([1, 99, 0, 0, 0])),
          throwsA(isA<InvalidDataException>()));
      expect(() => HelloRejectedMessage.decode(_bytes([9, 0, 0, 0, 0])),
          throwsA(isA<InvalidDataException>()));
      expect(() => HelloRejectedMessage.decode(_bytes([1, 1, 0, 0, 0xFF])),
          throwsA(isA<InvalidDataException>()));
    });
  });

  group('StreamFrame', () {
    StreamFrameMessage frame() => StreamFrameMessage(
          streamId: 1,
          kind: StreamKind.camera,
          sequenceNumber: 5,
          captureTimestampTicks: 77,
          x: 0,
          y: 0,
          width: 640,
          height: 480,
          imageData: _bytes([0xFF, 0xD8, 0xFF, 0xD9]),
        );

    test('round trip', () {
      final back = StreamFrameMessage.decode(frame().encode());
      expect(back.width, 640);
      expect(back.sequenceNumber, 5);
      expect(back.imageData, [0xFF, 0xD8, 0xFF, 0xD9]);
    });

    test('truncated, trailing-length overrun and bad region', () {
      final b = frame().encode();
      expect(() => StreamFrameMessage.decode(Uint8List.sublistView(b, 0, b.length - 1)),
          throwsA(isA<InvalidDataException>()));
      expect(() => StreamFrameMessage.decode(Uint8List.sublistView(b, 0, 10)),
          throwsA(isA<InvalidDataException>()));
      final zero = StreamFrameMessage(
          streamId: 1, kind: 1, sequenceNumber: 0, captureTimestampTicks: 0,
          x: 0, y: 0, width: 0, height: 10, imageData: _bytes([1]));
      expect(() => StreamFrameMessage.decode(zero.encode()),
          throwsA(isA<InvalidDataException>()));
      final huge = StreamFrameMessage(
          streamId: 1, kind: 1, sequenceNumber: 0, captureTimestampTicks: 0,
          x: 0, y: 0, width: 20000, height: 10, imageData: _bytes([1]));
      expect(() => StreamFrameMessage.decode(huge.encode()),
          throwsA(isA<InvalidDataException>()));
    });
  });
}
