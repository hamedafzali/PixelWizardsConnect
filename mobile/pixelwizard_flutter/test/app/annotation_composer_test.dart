import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/app/annotation_composer.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';

void main() {
  test('every tool message encodes (valid ranges) and is authored by the viewer', () {
    for (final t in ViewerTool.values.where((t) => t.draws && t != ViewerTool.text)) {
      final c = AnnotationComposer()..selectTool(t);
      c.begin(const AnnotationPoint(-1, 2)); // clamped
      c.update(const AnnotationPoint(0.5, double.nan));
      final m = c.end()!;
      expect(m.authorRole, CollabRole.viewer);
      expect(() => m.encode(), returnsNormally, reason: t.name);
      for (final p in m.points) {
        expect(p.x, inInclusiveRange(0, 1));
        expect(p.y, inInclusiveRange(0, 1));
      }
    }
  });

  test('a lone tap with a shape tool makes nothing; a tap with pen is a dot', () {
    final box = AnnotationComposer()..selectTool(ViewerTool.box);
    box.begin(const AnnotationPoint(0.5, 0.5));
    expect(box.end(), isNull);
    final pen = AnnotationComposer()..selectTool(ViewerTool.pen);
    pen.begin(const AnnotationPoint(0.5, 0.5));
    expect(pen.end()!.points, hasLength(2));
  });

  test('pen points are bounded to the wire limit', () {
    final c = AnnotationComposer()..selectTool(ViewerTool.pen);
    c.begin(const AnnotationPoint(0, 0));
    for (var i = 1; i < 6000; i++) {
      c.update(AnnotationPoint((i % 100) / 100, (i ~/ 100) / 100));
    }
    final m = c.end()!;
    expect(m.points.length, lessThanOrEqualTo(CollabLimits.maxPoints));
    expect(() => m.encode(), returnsNormally);
  });

  test('colour index stays inside the palette of six', () {
    final c = AnnotationComposer();
    c.selectColor(6);
    expect(c.colorIndex, 0);
    c.selectColor(5);
    expect(c.colorIndex, 5);
    c.selectColor(-1);
    expect(c.colorIndex, 5);
  });

  test('laser is ephemeral on the wire; text counts characters not bytes', () {
    final laser = AnnotationComposer()..selectTool(ViewerTool.laser);
    laser.begin(const AnnotationPoint(0.1, 0.1));
    laser.update(const AnnotationPoint(0.2, 0.2));
    expect(laser.end()!.ephemeral, isTrue);

    final text = AnnotationComposer()..selectTool(ViewerTool.text);
    text.placeText(const AnnotationPoint(0.3, 0.3));
    final m = text.commitText('\u{1F600}' * 130)!; // 4 bytes each
    expect(m.text.runes.length, 120);
    // 120 x 4 = 480 bytes: exactly the wire limit.
    expect(() => m.encode(), returnsNormally);
  });

  test('changing tool drops a draft', () {
    final c = AnnotationComposer()..selectTool(ViewerTool.pen);
    c.begin(const AnnotationPoint(0.1, 0.1));
    expect(c.hasDraft, isTrue);
    c.selectTool(ViewerTool.arrow);
    expect(c.hasDraft, isFalse);
  });
}
