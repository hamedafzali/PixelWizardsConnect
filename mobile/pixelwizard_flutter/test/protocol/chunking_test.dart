import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

Uint8List _data(int n) =>
    Uint8List.fromList([for (var i = 0; i < n; i++) i % 251]);

Uint8List? _feed(ChunkReassembler r, List<Uint8List> chunks) {
  Uint8List? out;
  for (final c in chunks) {
    out = r.add(c);
  }
  return out;
}

void main() {
  group('chunkMessage boundaries', () {
    test('0 bytes is rejected', () {
      expect(() => chunkMessage(Uint8List(0)),
          throwsA(isA<ChunkingException>()));
    });

    test('16384 bytes is a single last chunk', () {
      final c = chunkMessage(_data(16384));
      expect(c.length, 1);
      expect(c[0].length, 16385);
      expect(c[0][0], chunkLast);
    });

    test('16385 bytes is two chunks', () {
      final c = chunkMessage(_data(16385));
      expect(c.length, 2);
      expect(c[0][0], chunkMore);
      expect(c[0].length, 16385);
      expect(c[1][0], chunkLast);
      expect(c[1].length, 2);
    });

    test('3 x 16384 is exactly three chunks', () {
      final c = chunkMessage(_data(3 * 16384));
      expect(c.map((e) => e[0]), [chunkMore, chunkMore, chunkLast]);
      expect(c.every((e) => e.length == 16385), isTrue);
    });

    test('1 byte', () {
      final c = chunkMessage(_data(1));
      expect(c.single, [chunkLast, 0]);
    });
  });

  group('round trip', () {
    for (final n in [1, 16383, 16384, 16385, 32768, 3 * 16384, 50000]) {
      test('$n bytes', () {
        final data = _data(n);
        expect(_feed(ChunkReassembler(), chunkMessage(data)), data);
      });
    }

    test('reassembler is reusable across messages', () {
      final r = ChunkReassembler();
      expect(_feed(r, chunkMessage(_data(20000))), _data(20000));
      expect(_feed(r, chunkMessage(_data(5))), _data(5));
      expect(r.pendingBytes, 0);
    });

    test('a NetworkMessage survives the full pipeline', () {
      final m = NetworkMessage.of(MessageType.streamFrame, _data(40000), ticks: 5);
      final frame = _feed(ChunkReassembler(), chunkMessage(m.encode()))!;
      final back = NetworkMessage.decode(frame);
      expect(back.type, MessageType.streamFrame);
      expect(back.data, _data(40000));
    });
  });

  group('reassembler closes on violations', () {
    test('bad header byte', () {
      final r = ChunkReassembler();
      expect(() => r.add(Uint8List.fromList([2, 1, 2])),
          throwsA(isA<ChunkingException>()));
      expect(r.isClosed, isTrue);
      expect(() => r.add(Uint8List.fromList([0, 1])),
          throwsA(isA<ChunkingException>()));
    });

    test('empty chunk', () {
      final r = ChunkReassembler();
      expect(() => r.add(Uint8List(0)), throwsA(isA<ChunkingException>()));
      expect(r.isClosed, isTrue);
    });

    test('empty message (lone last header)', () {
      final r = ChunkReassembler();
      expect(() => r.add(Uint8List.fromList([chunkLast])),
          throwsA(isA<ChunkingException>()));
      expect(r.isClosed, isTrue);
    });

    test('overflow past the cap', () {
      final r = ChunkReassembler(maxMessageSize: 100);
      r.add(Uint8List.fromList([chunkMore, ...Uint8List(60)]));
      expect(() => r.add(Uint8List.fromList([chunkMore, ...Uint8List(60)])),
          throwsA(isA<ChunkingException>()));
      expect(r.isClosed, isTrue);
      expect(r.pendingBytes, 0);
    });

    test('exactly at the cap is accepted; default cap is 64 MiB', () {
      final r = ChunkReassembler(maxMessageSize: 100);
      expect(r.add(Uint8List.fromList([chunkLast, ...Uint8List(100)])),
          hasLength(100));
      expect(maxFrameSize, 64 * 1024 * 1024);
      expect(ChunkReassembler().maxMessageSize, 64 * 1024 * 1024);
    });

    test('channels are independent', () {
      final control = ChunkReassembler();
      final media = ChunkReassembler();
      control.add(Uint8List.fromList([chunkMore, 1]));
      expect(() => media.add(Uint8List(0)), throwsA(isA<ChunkingException>()));
      expect(control.isClosed, isFalse);
    });
  });
}
