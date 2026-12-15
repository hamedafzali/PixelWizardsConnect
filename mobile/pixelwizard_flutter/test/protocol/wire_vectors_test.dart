import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

/// Hand-checked byte vectors. Every expected array below is written out by hand
/// from docs/PROTOCOL.md (and cross-checked against the .NET BinaryWriter code in
/// src/PixelWizard.Protocol), not produced by the code under test.
const _dir = '../../tests/fixtures/collab';

Uint8List _bytes(List<int> v) => Uint8List.fromList(v);

String _hexOf(Uint8List b) =>
    b.map((e) => e.toRadixString(16).padLeft(2, '0')).join();

Uint8List _unhex(String text) => Uint8List.fromList([
  for (var i = 0; i < text.length; i += 2)
    int.parse(text.substring(i, i + 2), radix: 16),
]);

void main() {
  group('Hello vectors (docs/PROTOCOL.md)', () {
    test('constants match the documented values', () {
      expect(currentProtocolVersion, 2);
      expect(PeerRole.full.value, 1);
      expect(PeerRole.shareOnly.value, 2);
      expect(Codecs.jpeg, 1);
      expect(Codecs.h264, 2);
      expect(PeerFeatures.annotations, 1);
      expect(PeerFeatures.freezeFrame, 2);
      expect(PeerFeatures.bookmarks, 4);
      expect(PeerFeatures.aiCopilot, 8);
    });

    test('hello-4byte-no-features.hex is 02 01 03 01', () {
      final text = File('$_dir/hello-4byte-no-features.hex').readAsStringSync();
      expect(text, '02010301\n');
      final b = _unhex(text.trim());
      final m = HelloMessage.decode(b);
      expect(m.protocolVersion, 2);
      expect(m.role, PeerRole.full);
      expect(m.codecs, Codecs.jpeg | Codecs.h264);
      expect(m.maxConcurrentStreams, 1);
      expect(m.features, PeerFeatures.none);
      expect(m.encode(), b);
    });

    test(
      'hello-5byte-features.hex is 02 01 03 01 05 (Annotations|Bookmarks)',
      () {
        final text = File('$_dir/hello-5byte-features.hex').readAsStringSync();
        expect(text, '0201030105\n');
        final b = _unhex(text.trim());
        final m = HelloMessage.decode(b);
        expect(m.features, PeerFeatures.annotations | PeerFeatures.bookmarks);
        expect(m.hasFeature(PeerFeatures.freezeFrame), isFalse);
        expect(m.hasFeature(PeerFeatures.aiCopilot), isFalse);
        expect(m.encode(), b);
      },
    );

    test('field order and values for hand-built hellos', () {
      expect(
        const HelloMessage(
          role: PeerRole.shareOnly,
          codecs: Codecs.h264,
          maxConcurrentStreams: 4,
        ).encode(),
        _bytes([2, 2, 2, 4]),
      );
      expect(
        const HelloMessage(
          role: PeerRole.full,
          codecs: Codecs.jpeg,
          features: PeerFeatures.aiCopilot,
        ).encode(),
        _bytes([2, 1, 1, 1, 8]),
      );
      expect(
        const HelloMessage(
          role: PeerRole.full,
          codecs: Codecs.jpeg,
          features: PeerFeatures.known,
        ).encode(),
        _bytes([2, 1, 1, 1, 15]),
      );
    });

    test('HelloRejected is [reason][int32 LE len][UTF-8]', () {
      expect(
        const HelloRejectedMessage(
          reason: HelloRejectReason.incompatibleCapabilities,
          message: 'no',
        ).encode(),
        _bytes([2, 2, 0, 0, 0, 0x6e, 0x6f]),
      );
      expect(
        const HelloRejectedMessage(
          reason: HelloRejectReason.versionMismatch,
          message: '',
        ).encode(),
        _bytes([1, 0, 0, 0, 0]),
      );
    });
  });

  group('NetworkMessage layout and endianness', () {
    test('[type][int64 LE ticks][int32 LE len][data]', () {
      final m = NetworkMessage(
        typeValue: 70,
        timestampTicks: 0x0102030405060708,
        data: _bytes([0xAA, 0xBB, 0xCC]),
      );
      expect(
        m.encode(),
        _bytes([
          70, // type
          0x08, 0x07, 0x06, 0x05, 0x04, 0x03, 0x02, 0x01, // ticks, LSB first
          3, 0, 0, 0, // length, LSB first
          0xAA, 0xBB, 0xCC,
        ]),
      );
      expect(m.encode().length, networkHeaderSize + 3);
    });

    test('fixture ticks 638000000000000000 are written little-endian', () {
      const ticks = 638000000000000000;
      final le = ByteData(8)..setInt64(0, ticks, Endian.little);
      final frame = NetworkMessage(
        typeValue: 30,
        timestampTicks: ticks,
        data: Uint8List(0),
      ).encode();
      expect(frame.sublist(1, 9), le.buffer.asUint8List());
      expect(
        ByteData.sublistView(frame, 1, 9).getInt64(0, Endian.big),
        isNot(ticks),
      );
      expect(NetworkMessage.decode(frame).timestampTicks, ticks);
    });

    test('decoding reads a hand-written frame', () {
      final frame = _bytes([
        31, 1, 0, 0, 0, 0, 0, 0, 0, // Pong, ticks = 1
        2, 0, 0, 0, 9, 8,
      ]);
      final m = NetworkMessage.decode(frame);
      expect(m.type, MessageType.pong);
      expect(m.timestampTicks, 1);
      expect(m.data, _bytes([9, 8]));
    });

    test('a big-endian length is not accepted as a small one', () {
      // 00 00 00 03 read little-endian is 0x03000000: far more than remains.
      final frame = _bytes([30, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 3, 1, 2, 3]);
      expect(
        () => NetworkMessage.decode(frame),
        throwsA(isA<InvalidDataException>()),
      );
    });

    test('TCP outer length is int32 little-endian', () {
      final unit = NetworkMessage(
        typeValue: 30,
        timestampTicks: 0,
        data: Uint8List(0),
      ).encodeTcp();
      expect(unit.sublist(0, 4), _bytes([13, 0, 0, 0]));
      expect(unit.length, 17);
    });

    test('StreamFrame header fields are little-endian', () {
      final b = StreamFrameMessage(
        streamId: 1,
        kind: StreamKind.camera,
        sequenceNumber: 0x01020304,
        captureTimestampTicks: 0x1112131415161718,
        x: 1,
        y: 2,
        width: 0x0100,
        height: 3,
        imageData: _bytes([0xFF]),
      ).encode();
      expect(
        b,
        _bytes([
          1, 2, // streamId, kind
          4, 3, 2, 1, // seq uint32 LE
          0x18, 0x17, 0x16, 0x15, 0x14, 0x13, 0x12, 0x11, // ticks int64 LE
          1, 0, 0, 0, // x
          2, 0, 0, 0, // y
          0, 1, 0, 0, // width 256
          3, 0, 0, 0, // height
          1, 0, 0, 0, // image length
          0xFF,
        ]),
      );
    });
  });

  group('every collab fixture', () {
    final files =
        Directory(_dir)
            .listSync()
            .whereType<File>()
            .where((f) => f.path.endsWith('.hex'))
            .toList()
          ..sort((a, b) => a.path.compareTo(b.path));

    test('fixtures exist', () => expect(files.length, 22));

    for (final f in files) {
      final name = f.uri.pathSegments.last;
      test('$name: canonical text, survives frame, chunks and TCP', () {
        final text = f.readAsStringSync();
        expect(text, endsWith('\n'));
        expect(text.trimRight().contains('\n'), isFalse);
        expect(
          RegExp(r'^[0-9a-f]*$').hasMatch(text.trim()),
          isTrue,
          reason: 'lowercase hex, no spaces',
        );
        expect(text.trim().length.isEven, isTrue);
        final data = _unhex(text.trim());
        expect(_hexOf(data), text.trim());

        final type = _typeFor(name);
        final frame = NetworkMessage.of(
          type,
          data,
          ticks: 638000000000000000,
        ).encode();
        final reasm = ChunkReassembler();
        Uint8List? out;
        for (final c in chunkMessage(frame)) {
          out = reasm.add(c);
        }
        final back = NetworkMessage.decode(out!);
        expect(back.type, type);
        expect(back.data, data);
        expect(back.encode(), frame);
        final tcp = TcpFrameReader().add(
          NetworkMessage.of(type, data).encodeTcp(),
        );
        expect(tcp.single.data, data);
      });
    }
  });
}

MessageType _typeFor(String file) {
  if (file.startsWith('annotation-')) {
    return MessageType.annotationOp;
  }
  if (file.startsWith('freeze-')) {
    return MessageType.freezeFrame;
  }
  if (file.startsWith('bookmark-')) {
    return MessageType.bookmarkOp;
  }
  if (file.startsWith('marker-')) {
    return MessageType.timelineMarker;
  }
  if (file.startsWith('hello-')) {
    return MessageType.hello;
  }
  if (file.startsWith('ai-consent-request')) {
    return MessageType.aiConsentRequest;
  }
  if (file.startsWith('ai-consent-decision')) {
    return MessageType.aiConsentDecision;
  }
  if (file.startsWith('ai-consent-revoked')) {
    return MessageType.aiConsentRevoked;
  }
  if (file.startsWith('ai-context')) {
    return MessageType.aiContext;
  }
  if (file.startsWith('ai-summary')) {
    return MessageType.aiSummaryOffer;
  }
  throw StateError('no type for $file');
}
