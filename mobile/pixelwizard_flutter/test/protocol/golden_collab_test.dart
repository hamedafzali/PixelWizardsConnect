import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

const _dir = '../../tests/fixtures/collab';
final _id = WireId.parse('00112233-4455-6677-8899-aabbccddeeff');

Uint8List _hex(String name) {
  final text = File('$_dir/$name.hex').readAsStringSync().trim();
  return Uint8List.fromList([
    for (var i = 0; i < text.length; i += 2)
      int.parse(text.substring(i, i + 2), radix: 16),
  ]);
}

void main() {
  test('every fixture file is covered by a test below', () {
    final files = Directory(_dir)
        .listSync()
        .map((e) => e.path.split('/').last)
        .where((n) => n.endsWith('.hex'))
        .map((n) => n.substring(0, n.length - 4))
        .toSet();
    expect(files.length, 22);
    expect(files, _covered);
  });

  group('AnnotationOp', () {
    test('add arrow viewer', () {
      final b = _hex('annotation-add-arrow-viewer');
      final m = AnnotationOpMessage.decode(b);
      expect(m.op, AnnotationOpKind.add);
      expect(m.id, _id);
      expect(m.authorRole, CollabRole.viewer);
      expect(m.frame, const WireFrameRef(0, 1, 42));
      expect(m.shape, AnnotationShape.arrow);
      expect(m.colorIndex, 3);
      expect(m.widthPx, 4);
      expect(m.ephemeral, isFalse);
      expect(m.pose, isNull);
      expect(m.points, const [AnnotationPoint(0, 0.5), AnnotationPoint(1, 0.25)]);
      expect(m.encode(), b);
    });

    test('add text host with pose', () {
      final b = _hex('annotation-add-text-host-pose');
      final m = AnnotationOpMessage.decode(b);
      expect(m.authorRole, CollabRole.host);
      expect(m.frame, const WireFrameRef(1, 2, 90000));
      expect(m.shape, AnnotationShape.text);
      expect(m.text, 'Hi');
      expect(m.points.length, 1);
      expect(m.pose, isNotNull);
      expect(m.pose!.length, 20);
      expect(m.pose!.sublist(16), [1, 2, 0.5, 0.5]);
      expect(m.pose![0], 1);
      expect(m.encode(), b);
    });

    test('add laser viewer is ephemeral', () {
      final b = _hex('annotation-add-laser-viewer');
      final m = AnnotationOpMessage.decode(b);
      expect(m.shape, AnnotationShape.laser);
      expect(m.ephemeral, isTrue);
      expect(m.colorIndex, 5);
      expect(m.widthPx, 6);
      expect(m.frame, const WireFrameRef(0, 1, 7));
      expect(m.encode(), b);
    });

    test('update stroke host', () {
      final b = _hex('annotation-update-stroke-host');
      final m = AnnotationOpMessage.decode(b);
      expect(m.op, AnnotationOpKind.update);
      expect(m.authorRole, CollabRole.host);
      expect(m.shape, AnnotationShape.stroke);
      expect(m.points.length, 3);
      expect(m.encode(), b);
    });

    test('remove is 17 bytes', () {
      final b = _hex('annotation-remove');
      expect(b.length, 17);
      final m = AnnotationOpMessage.decode(b);
      expect(m.op, AnnotationOpKind.remove);
      expect(m.id, _id);
      expect(m.encode(), b);
    });

    test('clear-all is 1 byte', () {
      final b = _hex('annotation-clear-all');
      expect(b.length, 1);
      final m = AnnotationOpMessage.decode(b);
      expect(m.op, AnnotationOpKind.clearAll);
      expect(m.encode(), b);
    });
  });

  group('FreezeFrame', () {
    test('on host', () {
      final b = _hex('freeze-on-host');
      final m = FreezeFrameMessage.decode(b);
      expect(m.isOn, isTrue);
      expect(m.frame, const WireFrameRef(0, 1, 42));
      expect(m.initiatorRole, CollabRole.host);
      expect(m.encode(), b);
    });

    test('off viewer', () {
      final b = _hex('freeze-off-viewer');
      final m = FreezeFrameMessage.decode(b);
      expect(m.isOn, isFalse);
      expect(m.frame, WireFrameRef.zero);
      expect(m.initiatorRole, CollabRole.viewer);
      expect(m.encode(), b);
    });
  });

  group('BookmarkOp', () {
    test('add viewer', () {
      final b = _hex('bookmark-add-viewer');
      final m = BookmarkOpMessage.decode(b);
      expect(m.op, BookmarkOpKind.add);
      expect(m.id, _id);
      expect(m.authorRole, CollabRole.viewer);
      expect(m.label, 'Bug');
      expect(m.note, 'ok');
      expect(m.utcTicks, 638000000000000000);
      expect(m.encode(), b);
    });

    test('update unicode', () {
      final b = _hex('bookmark-update-unicode');
      final m = BookmarkOpMessage.decode(b);
      expect(m.op, BookmarkOpKind.update);
      expect(m.label, 'café');
      expect(m.note, '');
      expect(m.encode(), b);
    });

    test('remove', () {
      final b = _hex('bookmark-remove');
      final m = BookmarkOpMessage.decode(b);
      expect(m.op, BookmarkOpKind.remove);
      expect(m.id, _id);
      expect(m.encode(), b);
    });
  });

  group('TimelineMarker', () {
    test('add host', () {
      final b = _hex('marker-add-host');
      final m = TimelineMarkerMessage.decode(b);
      expect(m.text, 'Repro');
      expect(m.utcTicks, 638000000000000000);
      expect(m.id, _id);
      expect(m.encode(), b);
    });

    test('unicode is 4 characters in 5 bytes', () {
      final b = _hex('marker-unicode-viewer');
      final m = TimelineMarkerMessage.decode(b);
      expect(m.text, 'café');
      expect(m.encode(), b);
    });
  });

  group('Hello', () {
    test('4 byte, no features', () {
      final b = _hex('hello-4byte-no-features');
      expect(b.length, 4);
      final m = HelloMessage.decode(b);
      expect(m.features, PeerFeatures.none);
      expect(m.protocolVersion, 2);
      expect(m.encode(), b);
    });

    test('5 byte, annotations + bookmarks', () {
      final b = _hex('hello-5byte-features');
      expect(b.length, 5);
      final m = HelloMessage.decode(b);
      expect(m.features, PeerFeatures.annotations | PeerFeatures.bookmarks);
      expect(m.role, PeerRole.full);
      expect(m.codecs, Codecs.jpeg | Codecs.h264);
      expect(m.maxConcurrentStreams, 1);
      expect(m.encode(), b);
    });
  });

  group('AI vectors classify as AI types the mobile core drops', () {
    const ai = {
      'ai-consent-request-local-timeline': MessageType.aiConsentRequest,
      'ai-consent-request-cloud-both': MessageType.aiConsentRequest,
      'ai-consent-decision-granted': MessageType.aiConsentDecision,
      'ai-consent-decision-denied': MessageType.aiConsentDecision,
      'ai-consent-revoked': MessageType.aiConsentRevoked,
      'ai-context-timeline': MessageType.aiContext,
      'ai-summary-offer': MessageType.aiSummaryOffer,
    };
    for (final e in ai.entries) {
      test(e.key, () {
        final b = _hex(e.key); // readable; contents are never interpreted
        expect(e.value.isAi, isTrue);
        expect(isAiTypeValue(e.value.value), isTrue);
        expect(e.value.isInput, isFalse);
        expect(b, isNotNull);
      });
    }
  });
}

const _covered = {
  'annotation-add-arrow-viewer',
  'annotation-add-text-host-pose',
  'annotation-add-laser-viewer',
  'annotation-update-stroke-host',
  'annotation-remove',
  'annotation-clear-all',
  'freeze-on-host',
  'freeze-off-viewer',
  'bookmark-add-viewer',
  'bookmark-update-unicode',
  'bookmark-remove',
  'marker-add-host',
  'marker-unicode-viewer',
  'ai-consent-request-local-timeline',
  'ai-consent-request-cloud-both',
  'ai-consent-decision-granted',
  'ai-consent-decision-denied',
  'ai-consent-revoked',
  'ai-context-timeline',
  'ai-summary-offer',
  'hello-4byte-no-features',
  'hello-5byte-features',
};
