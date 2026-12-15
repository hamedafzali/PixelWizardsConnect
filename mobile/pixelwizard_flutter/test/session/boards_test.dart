import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

WireId id(int n) => WireId([...List.filled(15, 0), n]);

Annotation ann(int n, CollabRole author) => Annotation(
    id(n),
    author,
    AnnotationOpMessage(
        op: AnnotationOpKind.add, id: id(n), authorRole: author));

Bookmark bm(int n, CollabRole author) => Bookmark(
    id(n),
    author,
    BookmarkOpMessage(
        op: BookmarkOpKind.add, id: id(n), authorRole: author, label: 'x'));

void main() {
  const host = CollabRole.host;
  const viewer = CollabRole.viewer;

  group('AnnotationBoard ownership', () {
    test('add requires author == actor', () {
      final b = AnnotationBoard();
      expect(b.add(ann(1, viewer), host), ApplyResult.rejectedNotAuthor);
      expect(b.add(ann(1, viewer), viewer), ApplyResult.applied);
      expect(b.add(ann(1, viewer), viewer), ApplyResult.rejectedDuplicate);
    });

    test('update only by the author, and the author cannot be changed', () {
      final b = AnnotationBoard()..add(ann(1, viewer), viewer);
      expect(b.update(ann(1, viewer), host), ApplyResult.rejectedNotAuthor);
      expect(b.update(ann(1, host), viewer), ApplyResult.rejectedNotAuthor);
      expect(b.update(ann(1, viewer), viewer), ApplyResult.applied);
      expect(b.update(ann(2, viewer), viewer), ApplyResult.rejectedUnknown);
    });

    test('the viewer removes only its own, the host removes any', () {
      final b = AnnotationBoard()
        ..add(ann(1, host), host)
        ..add(ann(2, viewer), viewer);
      expect(b.remove(id(1), viewer), ApplyResult.rejectedNotAuthor);
      expect(b.remove(id(2), viewer), ApplyResult.applied);
      expect(b.remove(id(2), host), ApplyResult.rejectedUnknown);
      b.add(ann(3, viewer), viewer);
      expect(b.remove(id(3), host), ApplyResult.applied);
    });

    test('clear-all is allowed for either role', () {
      final b = AnnotationBoard()..add(ann(1, host), host);
      expect(b.clearAll(viewer), ApplyResult.applied);
      expect(b.count, 0);
    });

    test('the store is bounded', () {
      final b = AnnotationBoard();
      for (var i = 0; i < BoardLimits.maxAnnotations; i++) {
        final aid = WireId([...List.filled(13, 7), 0, i >> 8, i & 255]);
        expect(
            b.add(
                Annotation(aid, host, const AnnotationOpMessage(op: AnnotationOpKind.add)),
                host),
            ApplyResult.applied);
      }
      expect(b.add(Annotation(id(9), host, const AnnotationOpMessage(op: AnnotationOpKind.add)), host), ApplyResult.rejectedFull);
    });
  });

  group('BookmarkBook ownership', () {
    test('only the author adds, updates and removes', () {
      final b = BookmarkBook();
      expect(b.add(bm(1, host), viewer), ApplyResult.rejectedNotAuthor);
      expect(b.add(bm(1, viewer), viewer), ApplyResult.applied);
      expect(b.add(bm(1, viewer), viewer), ApplyResult.rejectedDuplicate);
      expect(b.update(bm(1, viewer), host), ApplyResult.rejectedNotAuthor);
      expect(b.remove(id(1), host), ApplyResult.rejectedNotAuthor);
      expect(b.remove(id(1), viewer), ApplyResult.applied);
      expect(b.remove(id(1), viewer), ApplyResult.rejectedUnknown);
    });
  });
}
