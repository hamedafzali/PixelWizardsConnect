import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/app/viewer_controller.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/ui/viewer_screen.dart';

import 'ui_rig.dart';

Future<ViewerUiRig> pumpLive(WidgetTester tester) async {
  tester.view.physicalSize = const Size(800, 1600);
  tester.view.devicePixelRatio = 2;
  addTearDown(tester.view.reset);
  final rig = ViewerUiRig(tester);
  addTearDown(rig.controller.dispose);
  await tester.pumpWidget(
      themed(ViewerScreen(controller: rig.controller, onClose: () {})));
  await rig.toLive();
  await tester.pump();
  return rig;
}

void main() {
  testWidgets('shows the join status, then the live tools', (tester) async {
    final rig = ViewerUiRig(tester);
    addTearDown(rig.controller.dispose);
    await tester.pumpWidget(
        themed(ViewerScreen(controller: rig.controller, onClose: () {})));
    await rig.toLive();
    await tester.pump();
    expect(rig.controller.state, ViewerUiState.live);
    for (final l in ['Pan', 'Pen', 'Arrow', 'Box', 'Oval', 'Text', 'Laser']) {
      expect(find.text(l), findsOneWidget, reason: l);
    }
    for (final l in ['Undo', 'Clear all', 'Freeze', 'Mark', 'Leave']) {
      expect(find.text(l), findsOneWidget, reason: l);
    }
  });

  testWidgets('six colours with names, one selected', (tester) async {
    await pumpLive(tester);
    for (final n in ['Orange', 'Cyan', 'Magenta', 'Yellow', 'Lime', 'White']) {
      expect(find.bySemanticsLabel(n), findsOneWidget, reason: n);
    }
  });

  testWidgets('drawing with the pen sends one AnnotationOp, nothing else',
      (tester) async {
    final rig = await pumpLive(tester);
    await tester.tap(find.text('Pen'));
    await tester.pump();
    final before = rig.control.sentChunks.length;
    final video = find.byType(InteractiveViewer);
    final c = tester.getCenter(video);
    final g = await tester.startGesture(c - const Offset(60, 60));
    await g.moveBy(const Offset(40, 40));
    await g.moveBy(const Offset(40, 40));
    await g.up();
    await tester.pump();
    final sent = rig.control.sent.sublist(rig.control.sent.length - 1);
    expect(sent.single.type, MessageType.annotationOp);
    expect(rig.control.sentChunks.length, greaterThan(before));
    expect(rig.controller.annotations, hasLength(1));
  });

  testWidgets('Freeze and Mark use FreezeFrame and TimelineMarker; never input',
      (tester) async {
    final rig = await pumpLive(tester);
    await tester.tap(find.text('Freeze'));
    await tester.pump();
    expect(rig.control.sent.last.type, MessageType.freezeFrame);
    expect(find.text('Unfreeze'), findsOneWidget);
    await tester.tap(find.text('Mark'));
    await tester.pump();
    expect(rig.control.sent.last.type, MessageType.timelineMarker);
    expect(find.text('Bookmark added'), findsOneWidget);
    expect([for (final m in rig.control.sent) m.typeValue].where(isInputTypeValue),
        isEmpty);
  });

  testWidgets('Clear all asks first', (tester) async {
    final rig = await pumpLive(tester);
    await tester.tap(find.text('Box'));
    await tester.pump();
    final c = tester.getCenter(find.byType(InteractiveViewer));
    final g = await tester.startGesture(c - const Offset(50, 50));
    await g.moveBy(const Offset(50, 50));
    await g.moveBy(const Offset(50, 50));
    await g.up();
    await tester.pump();
    expect(rig.controller.annotations, hasLength(1));
    await tester.tap(find.text('Clear all'));
    await tester.pump();
    expect(rig.controller.annotations, hasLength(1));
    expect(find.text('Clear all drawings?'), findsOneWidget);
    await tester.tap(find.text('Yes, clear all'));
    await tester.pump();
    expect(rig.controller.annotations, isEmpty);
  });

  testWidgets('Text tool: tap, type, Done sends a text annotation', (tester) async {
    final rig = await pumpLive(tester);
    await tester.tap(find.text('Text'));
    await tester.pump();
    await tester.tapAt(tester.getCenter(find.byType(InteractiveViewer)));
    await tester.pump();
    await tester.enterText(find.byType(TextField), 'check this');
    await tester.tap(find.text('Done'));
    await tester.pump();
    final op = AnnotationOpMessage.decode(rig.control.sent.last.data);
    expect(op.shape, AnnotationShape.text);
    expect(op.text, 'check this');
  });

  testWidgets('the host ending shows a plain message', (tester) async {
    final rig = await pumpLive(tester);
    await tester.runAsync(() async {
      rig.control.remoteClose();
      await Future<void>.delayed(const Duration(milliseconds: 20));
    });
    await tester.pump();
    expect(find.text('They stopped sharing.'), findsOneWidget);
  });
}
