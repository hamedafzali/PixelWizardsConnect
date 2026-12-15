import 'dart:math';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

Uint8List _pattern(int n, [int seed = 7]) {
  final r = Random(seed);
  return Uint8List.fromList([for (var i = 0; i < n; i++) r.nextInt(256)]);
}

Uint8List? _feed(ChunkReassembler r, List<Uint8List> chunks) {
  Uint8List? out;
  for (final c in chunks) {
    out = r.add(c);
  }
  return out;
}

void main() {
  group('boundaries (chunk layout)', () {
    test('0 bytes: rejected', () {
      expect(
        () => chunkMessage(Uint8List(0)),
        throwsA(isA<ChunkingException>()),
      );
    });

    test('16384 bytes: one chunk, header 0, 16385 bytes long', () {
      final chunks = chunkMessage(_pattern(16384));
      expect(chunks.length, 1);
      expect(chunks[0][0], chunkLast);
      expect(chunks[0].length, 16385);
    });

    test('16385 bytes: [more + 16384][last + 1]', () {
      final data = _pattern(16385);
      final chunks = chunkMessage(data);
      expect(chunks.map((c) => c[0]), [chunkMore, chunkLast]);
      expect(chunks.map((c) => c.length), [16385, 2]);
      expect(_feed(ChunkReassembler(), chunks), data);
    });

    test('32768 bytes: two full chunks, only the second is last', () {
      final chunks = chunkMessage(_pattern(32768));
      expect(chunks.map((c) => c[0]), [chunkMore, chunkLast]);
      expect(chunks.map((c) => c.length), [16385, 16385]);
    });

    test('many chunks round trip (3 MiB + 5 bytes = 193 chunks)', () {
      final data = _pattern(3 * 1024 * 1024 + 5);
      final chunks = chunkMessage(data);
      expect(chunks.length, 193);
      expect(chunks.take(192).every((c) => c[0] == chunkMore), isTrue);
      expect(chunks.last[0], chunkLast);
      final r = ChunkReassembler();
      for (final c in chunks.take(192)) {
        expect(r.add(c), isNull);
      }
      expect(r.pendingBytes, 192 * 16384);
      expect(r.add(chunks.last), data);
      expect(r.pendingBytes, 0);
    });

    test('a 1-byte message is [0, byte]', () {
      expect(chunkMessage(Uint8List.fromList([9])).single, [chunkLast, 9]);
    });
  });

  group('interleaved channels', () {
    test('two reassemblers fed alternately keep their messages apart', () {
      final a = _pattern(50000, 1);
      final b = _pattern(40000, 2);
      final ca = chunkMessage(a);
      final cb = chunkMessage(b);
      final ra = ChunkReassembler();
      final rb = ChunkReassembler();
      Uint8List? outA;
      Uint8List? outB;
      for (var i = 0; i < ca.length || i < cb.length; i++) {
        if (i < ca.length) outA = ra.add(ca[i]) ?? outA;
        if (i < cb.length) outB = rb.add(cb[i]) ?? outB;
      }
      expect(outA, a);
      expect(outB, b);
    });

    test('sharing ONE reassembler between channels corrupts (why it is per channel)', () {
      final a = _pattern(20000, 1);
      final b = _pattern(20000, 2);
      final ca = chunkMessage(a);
      final cb = chunkMessage(b);
      final shared = ChunkReassembler();
      shared.add(ca[0]);
      shared.add(cb[0]);
      final first = shared.add(ca[1]);
      expect(first, isNot(a));
      expect(first, isNot(b));
    });

    test('a violation on one channel leaves the other usable', () {
      final control = ChunkReassembler();
      final media = ChunkReassembler();
      expect(
        () => control.add(Uint8List.fromList([2, 1])),
        throwsA(isA<ChunkingException>()),
      );
      expect(media.add(Uint8List.fromList([chunkLast, 1, 2])), [1, 2]);
    });
  });

  group('cap', () {
    test(
      'default cap: exactly 64 MiB is accepted in flight, one more byte fails',
      () {
        // One shared 16384-byte payload chunk; the builder keeps views, so this
        // does not allocate 64 MiB.
        final more = Uint8List(16385)..[0] = chunkMore;
        final r = ChunkReassembler();
        for (var i = 0; i < 4096; i++) {
          expect(r.add(more), isNull);
        }
        expect(r.pendingBytes, 64 * 1024 * 1024);
        expect(r.isClosed, isFalse);
        expect(
          () => r.add(Uint8List.fromList([chunkMore, 0])),
          throwsA(isA<ChunkingException>()),
        );
        expect(r.isClosed, isTrue);
        expect(r.pendingBytes, 0);
      },
    );

    test('the final chunk can also be the one that exceeds the cap', () {
      final r = ChunkReassembler(maxMessageSize: 10);
      r.add(Uint8List.fromList([chunkMore, ...Uint8List(6)]));
      expect(
        () => r.add(Uint8List.fromList([chunkLast, ...Uint8List(5)])),
        throwsA(isA<ChunkingException>()),
      );
    });

    test('a single oversized chunk fails immediately without buffering', () {
      final r = ChunkReassembler(maxMessageSize: 4);
      expect(
        () => r.add(Uint8List.fromList([chunkLast, 1, 2, 3, 4, 5])),
        throwsA(isA<ChunkingException>()),
      );
      expect(r.pendingBytes, 0);
    });

    test('a closed reassembler refuses everything, even valid chunks', () {
      final r = ChunkReassembler(maxMessageSize: 2);
      expect(
        () => r.add(Uint8List.fromList([chunkLast, 1, 2, 3])),
        throwsA(isA<ChunkingException>()),
      );
      for (var i = 0; i < 3; i++) {
        expect(
          () => r.add(Uint8List.fromList([chunkLast, 1])),
          throwsA(isA<ChunkingException>()),
        );
      }
      expect(r.isClosed, isTrue);
    });
  });

  group('stray and invalid headers', () {
    test('a lone continuation header (no payload) buffers nothing', () {
      final r = ChunkReassembler();
      expect(r.add(Uint8List.fromList([chunkMore])), isNull);
      expect(r.pendingBytes, 0);
      expect(r.isClosed, isFalse);
    });

    test('a stray continuation that is never finished yields no message', () {
      final r = ChunkReassembler();
      expect(r.add(Uint8List.fromList([chunkMore, 1, 2, 3])), isNull);
      expect(r.pendingBytes, 3);
    });

    test('a stray continuation prefixes the next message (documented risk)', () {
      // The wire has no message ids: a lost "last" chunk splices two messages.
      // The chunker cannot see it; the NetworkMessage layer must.
      final r = ChunkReassembler();
      r.add(Uint8List.fromList([chunkMore, 0xAA]));
      expect(r.add(Uint8List.fromList([chunkLast, 0xBB])), [0xAA, 0xBB]);
    });

    test('a spliced frame is never decoded as the original message', () {
      final good = NetworkMessage(
        typeValue: 30,
        timestampTicks: 5,
        data: Uint8List.fromList([1]),
      ).encode();
      final r = ChunkReassembler();
      r.add(Uint8List.fromList([chunkMore, 0xFF])); // stray prefix
      final spliced = r.add(Uint8List.fromList([chunkLast, ...good]))!;
      NetworkMessage? decoded;
      try {
        decoded = NetworkMessage.decode(spliced);
      } on InvalidDataException {
        // rejected: fine
      }
      if (decoded != null) {
        expect(decoded.typeValue, 0xFF);
        expect(decoded.type, isNull);
      }
    });

    for (final bad in [2, 3, 0x7F, 0x80, 0xFF]) {
      test('header byte $bad closes the channel', () {
        final r = ChunkReassembler();
        expect(
          () => r.add(Uint8List.fromList([bad, 1, 2])),
          throwsA(isA<ChunkingException>()),
        );
        expect(r.isClosed, isTrue);
        expect(r.pendingBytes, 0);
      });
    }

    test('a bad header mid-message drops what was buffered', () {
      final r = ChunkReassembler();
      r.add(Uint8List.fromList([chunkMore, 1, 2, 3]));
      expect(
        () => r.add(Uint8List.fromList([9, 4])),
        throwsA(isA<ChunkingException>()),
      );
      expect(r.pendingBytes, 0);
    });

    test('lone [0] header with nothing buffered is an empty message', () {
      final r = ChunkReassembler();
      expect(
        () => r.add(Uint8List.fromList([chunkLast])),
        throwsA(isA<ChunkingException>()),
      );
    });

    test('lone [1] then lone [0] is still an empty message', () {
      final r = ChunkReassembler();
      r.add(Uint8List.fromList([chunkMore]));
      expect(
        () => r.add(Uint8List.fromList([chunkLast])),
        throwsA(isA<ChunkingException>()),
      );
    });
  });
}
