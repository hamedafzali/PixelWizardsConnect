import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

const _dir = '../../tests/fixtures/collab';

Uint8List _hex(String name) {
  final t = File('$_dir/$name.hex').readAsStringSync().trim();
  return Uint8List.fromList(
      [for (var i = 0; i < t.length; i += 2) int.parse(t.substring(i, i + 2), radix: 16)]);
}

final Matcher _invalid = throwsA(isA<InvalidDataException>());

Uint8List _with(Uint8List b, void Function(Uint8List) edit) {
  final c = Uint8List.fromList(b);
  edit(c);
  return c;
}

Uint8List _plus(Uint8List b, List<int> extra) =>
    Uint8List.fromList([...b, ...extra]);

void _f32(Uint8List b, int offset, double v) =>
    b.buffer.asByteData().setFloat32(offset, v, Endian.little);

void _truncations(String label, Uint8List good, Uint8List Function(Uint8List) dec,
    {int minimum = 0}) {
  test('$label: every truncation fails with InvalidData', () {
    for (var n = minimum; n < good.length; n++) {
      expect(() => dec(Uint8List.sublistView(good, 0, n)), _invalid,
          reason: 'prefix of $n bytes');
    }
  });
}

void main() {
  group('AnnotationOp', () {
    final arrow = _hex('annotation-add-arrow-viewer');
    final text = _hex('annotation-add-text-host-pose');
    Uint8List dec(Uint8List b) => AnnotationOpMessage.decode(b).encode();

    _truncations('arrow', arrow, dec);
    _truncations('text+pose', text, dec);

    test('empty payload', () => expect(() => dec(Uint8List(0)), _invalid));
    test('bad op', () => expect(() => dec(_with(arrow, (b) => b[0] = 9)), _invalid));
    test('op 0', () => expect(() => dec(_with(arrow, (b) => b[0] = 0)), _invalid));
    test('bad author role', () => expect(() => dec(_with(arrow, (b) => b[17] = 3)), _invalid));
    test('bad ref kind', () => expect(() => dec(_with(arrow, (b) => b[19] = 7)), _invalid));
    test('bad shape', () => expect(() => dec(_with(arrow, (b) => b[24] = 9)), _invalid));
    test('shape 0', () => expect(() => dec(_with(arrow, (b) => b[24] = 0)), _invalid));
    test('bad color', () => expect(() => dec(_with(arrow, (b) => b[25] = 6)), _invalid));
    test('reserved flag bits', () => expect(() => dec(_with(arrow, (b) => b[27] = 0x10)), _invalid));
    test('trailing bytes', () => expect(() => dec(_plus(arrow, [0])), _invalid));
    test('remove with trailing byte',
        () => expect(() => dec(_plus(_hex('annotation-remove'), [0])), _invalid));
    test('clear-all with trailing byte',
        () => expect(() => dec(_plus(_hex('annotation-clear-all'), [0])), _invalid));
    test('NaN coordinate', () => expect(() => dec(_with(arrow, (b) => _f32(b, 30, double.nan))), _invalid));
    test('infinite coordinate',
        () => expect(() => dec(_with(arrow, (b) => _f32(b, 30, double.infinity))), _invalid));
    test('negative coordinate', () => expect(() => dec(_with(arrow, (b) => _f32(b, 34, -0.5))), _invalid));
    test('coordinate above 1', () => expect(() => dec(_with(arrow, (b) => _f32(b, 34, 1.5))), _invalid));
    test('point count above the cap', () {
      expect(() => dec(_with(arrow, (b) => b.buffer.asByteData().setUint16(28, 4097, Endian.little))), _invalid);
    });
    test('point count overruns the buffer', () {
      expect(() => dec(_with(arrow, (b) => b.buffer.asByteData().setUint16(28, 3, Endian.little))), _invalid);
    });
    test('text length overrun', () {
      expect(() => dec(_with(text, (b) => b[b.length - 4] = 0xFF)), _invalid);
    });
    test('invalid UTF-8 text', () {
      expect(() => dec(_with(text, (b) => b[b.length - 1] = 0xFF)), _invalid);
    });
    test('text on a non-text shape', () {
      final bad = Uint8List.fromList([
        ...arrow.sublist(0, arrow.length - 2),
        1, 0, 0x41,
      ]);
      expect(() => dec(bad), _invalid);
    });
    test('encode rejects out-of-range input', () {
      expect(
          () => AnnotationOpMessage(
                op: AnnotationOpKind.add,
                id: WireId(List.filled(16, 1)),
                authorRole: CollabRole.host,
                frame: const WireFrameRef(0, 1, 1),
                shape: AnnotationShape.stroke,
                points: const [AnnotationPoint(double.nan, 0)],
              ).encode(),
          _invalid);
      expect(
          () => AnnotationOpMessage(
                op: AnnotationOpKind.add,
                id: WireId(List.filled(16, 1)),
                authorRole: CollabRole.host,
                frame: const WireFrameRef(0, 1, 1),
                shape: AnnotationShape.text,
                points: const [AnnotationPoint(0, 0)],
                text: 'x' * 121,
              ).encode(),
          _invalid);
    });
    test('text limit is 120 code points AND 480 bytes', () {
      AnnotationOpMessage mk(String t) => AnnotationOpMessage(
            op: AnnotationOpKind.add,
            id: WireId(List.filled(16, 1)),
            authorRole: CollabRole.host,
            frame: const WireFrameRef(0, 1, 1),
            shape: AnnotationShape.text,
            points: const [AnnotationPoint(0, 0)],
            text: t,
          );
      expect(AnnotationOpMessage.decode(mk('x' * 120).encode()).text.length, 120);
      // 120 four-byte code points = 480 bytes: OK.
      final emoji120 = '\u{1F600}' * 120;
      expect(AnnotationOpMessage.decode(mk(emoji120).encode()).text, emoji120);
      // 121 code points fails on the character count even though bytes fit.
      expect(() => mk('x' * 121).encode(), _invalid);
      // 41 three-byte chars is 123 bytes: fine; 161 of them breaks 480 bytes
      // but also 120 chars, so use 4-byte code points to hit bytes-first: 121.
      expect(() => mk('\u{1F600}' * 121).encode(), _invalid);
    });
  });

  group('FreezeFrame', () {
    final on = _hex('freeze-on-host');
    Uint8List dec(Uint8List b) => FreezeFrameMessage.decode(b).encode();
    _truncations('on', on, dec);
    test('trailing bytes', () => expect(() => dec(_plus(on, [0])), _invalid));
    test('bad state', () => expect(() => dec(_with(on, (b) => b[0] = 2)), _invalid));
    test('bad role', () => expect(() => dec(_with(on, (b) => b[7] = 0)), _invalid));
    test('bad ref kind when on', () => expect(() => dec(_with(on, (b) => b[2] = 0)), _invalid));
  });

  group('BookmarkOp', () {
    final add = _hex('bookmark-add-viewer');
    final uni = _hex('bookmark-update-unicode');
    Uint8List dec(Uint8List b) => BookmarkOpMessage.decode(b).encode();
    _truncations('add', add, dec);
    _truncations('unicode', uni, dec);
    test('bad op', () => expect(() => dec(_with(add, (b) => b[0] = 4)), _invalid));
    test('bad role', () => expect(() => dec(_with(add, (b) => b[23] = 0)), _invalid));
    test('trailing bytes', () => expect(() => dec(_plus(add, [0])), _invalid));
    test('remove trailing bytes',
        () => expect(() => dec(_plus(_hex('bookmark-remove'), [1])), _invalid));
    test('negative ticks', () {
      expect(() => dec(_with(add, (b) => b[31] = 0x80)), _invalid);
    });
    test('label length oversized', () {
      expect(() => dec(_with(add, (b) => b.buffer.asByteData().setUint16(32, 321, Endian.little))), _invalid);
    });
    test('invalid UTF-8 label', () {
      expect(() => dec(_with(add, (b) => b[34] = 0xC0)), _invalid);
    });
    test('label 80 characters ok, 81 rejected; note 2000 ok, 2001 rejected', () {
      BookmarkOpMessage mk(String l, String n) => BookmarkOpMessage(
            op: BookmarkOpKind.add,
            id: WireId(List.filled(16, 2)),
            frame: const WireFrameRef(0, 1, 1),
            authorRole: CollabRole.viewer,
            utcTicks: 1,
            label: l,
            note: n,
          );
      final ok = BookmarkOpMessage.decode(mk('l' * 80, 'n' * 2000).encode());
      expect(ok.label.length, 80);
      expect(() => mk('l' * 81, '').encode(), _invalid);
      expect(() => mk('', 'n' * 2001).encode(), _invalid);
      expect(() => mk('\u{1F600}' * 81, '').encode(), _invalid);
      // 80 emoji = 320 bytes: allowed.
      expect(mk('\u{1F600}' * 80, '').encode(), isNotEmpty);
    });
  });

  group('TimelineMarker', () {
    final m = _hex('marker-add-host');
    final uni = _hex('marker-unicode-viewer');
    Uint8List dec(Uint8List b) => TimelineMarkerMessage.decode(b).encode();
    _truncations('add', m, dec);
    _truncations('unicode', uni, dec);
    test('trailing bytes', () => expect(() => dec(_plus(m, [0])), _invalid));
    test('invalid UTF-8', () => expect(() => dec(_with(m, (b) => b[b.length - 1] = 0xFF)), _invalid));
    test('oversized length', () {
      expect(() => dec(_with(m, (b) => b.buffer.asByteData().setUint16(24, 0xFFFF, Endian.little))), _invalid);
    });
    test('80 characters ok, 81 rejected', () {
      TimelineMarkerMessage mk(String t) => TimelineMarkerMessage(
          id: WireId(List.filled(16, 3)), utcTicks: 1, text: t);
      expect(TimelineMarkerMessage.decode(mk('a' * 80).encode()).text.length, 80);
      expect(() => mk('a' * 81).encode(), _invalid);
    });
    test('lone surrogate cannot be encoded', () {
      expect(
          () => TimelineMarkerMessage(
                  id: WireId(List.filled(16, 3)), utcTicks: 1, text: '\ud800')
              .encode(),
          _invalid);
    });
  });
}
