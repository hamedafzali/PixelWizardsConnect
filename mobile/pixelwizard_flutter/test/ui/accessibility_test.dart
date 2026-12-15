import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/app/host_controller.dart';
import 'package:pixelwizard_flutter/theme/tokens.g.dart';
import 'package:pixelwizard_flutter/ui/app.dart';
import 'package:pixelwizard_flutter/ui/home_and_code_screens.dart';
import 'package:pixelwizard_flutter/ui/host_screens.dart';
import 'package:pixelwizard_flutter/ui/pw_widgets.dart';
import 'package:pixelwizard_flutter/ui/viewer_screen.dart';

import 'ui_rig.dart';

/// Every interactive element must be at least 56 x 56 dp and text at least 16 sp.
void expectFieldSized(WidgetTester tester) {
  final targets = find.byWidgetPredicate((w) =>
      w is ButtonStyleButton || w is PwToolButton || w is TextField);
  expect(targets, findsWidgets);
  for (final e in targets.evaluate()) {
    final box = e.renderObject! as RenderBox;
    if (!box.hasSize) continue;
    expect(box.size.height, greaterThanOrEqualTo(PwSize.touchTargetMin),
        reason: '${e.widget} is ${box.size}');
    if (e.widget is! TextField) {
      expect(box.size.width, greaterThanOrEqualTo(PwSize.touchTargetMin),
          reason: '${e.widget} is ${box.size}');
    }
  }
  for (final e in find.byType(Text).evaluate()) {
    final w = e.widget as Text;
    final size = w.style?.fontSize ??
        DefaultTextStyle.of(e).style.fontSize ??
        PwFontSize.n3;
    expect(size, greaterThanOrEqualTo(PwFontSize.n3), reason: '"${w.data}" is $size sp');
  }
}

Future<void> guidelines(WidgetTester tester) async {
  await expectLater(tester, meetsGuideline(androidTapTargetGuideline));
  await expectLater(tester, meetsGuideline(iOSTapTargetGuideline));
  await expectLater(tester, meetsGuideline(labeledTapTargetGuideline));
  await expectLater(tester, meetsGuideline(textContrastGuideline));
  expectFieldSized(tester);
}

void main() {
  for (final brightness in Brightness.values) {
    group('${brightness.name} theme', () {
      setUp(() {});

      testWidgets('Home', (tester) async {
        final h = tester.ensureSemantics();
        await tester.pumpWidget(themed(
            HomeScreen(onShare: () {}, onJoin: () {}),
            brightness: brightness));
        await guidelines(tester);
        h.dispose();
      });

      testWidgets('Code entry (with an error showing)', (tester) async {
        final h = tester.ensureSemantics();
        await tester.pumpWidget(themed(
            CodeEntryScreen(onJoin: (_) {}, onBack: () {}),
            brightness: brightness));
        await tester.tap(find.text('Join'));
        await tester.pump();
        await guidelines(tester);
        h.dispose();
      });

      testWidgets('Host waiting', (tester) async {
        final h = tester.ensureSemantics();
        final rig = HostUiRig(tester);
        addTearDown(rig.controller.dispose);
        await tester.pumpWidget(themed(
            HostScreen(controller: rig.controller, onClose: () {}),
            brightness: brightness));
        await rig.toWaiting();
        await tester.pump();
        await guidelines(tester);
        await tester.runAsync(rig.controller.stop);
        h.dispose();
      });

      testWidgets('Consent sheet', (tester) async {
        final h = tester.ensureSemantics();
        final rig = HostUiRig(tester);
        addTearDown(rig.controller.dispose);
        await tester.pumpWidget(themed(
            HostScreen(controller: rig.controller, onClose: () {}),
            brightness: brightness));
        await rig.toConsent();
        await tester.pump();
        expect(rig.controller.state, HostUiState.awaitingConsent);
        await guidelines(tester);
        rig.controller.answerConsent(false);
        await rig.settleAsync();
        h.dispose();
      });

      testWidgets('Host sharing with the badge', (tester) async {
        final h = tester.ensureSemantics();
        final rig = HostUiRig(tester);
        addTearDown(rig.controller.dispose);
        await tester.pumpWidget(themed(
            HostScreen(controller: rig.controller, onClose: () {}),
            brightness: brightness));
        await rig.toSharing();
        await tester.pump();
        await guidelines(tester);
        await tester.tap(find.text('Stop sharing'));
        await rig.settleAsync();
        h.dispose();
      });

      testWidgets('Host paused and ended', (tester) async {
        final h = tester.ensureSemantics();
        final rig = HostUiRig(tester);
        addTearDown(rig.controller.dispose);
        await tester.pumpWidget(themed(
            HostScreen(controller: rig.controller, onClose: () {}),
            brightness: brightness));
        await rig.toSharing();
        rig.controller.onLifecycle(AppLifecycleState.inactive);
        await rig.settleAsync();
        await tester.pump();
        await guidelines(tester);
        await tester.tap(find.text('Stop sharing'));
        await rig.settleAsync();
        await tester.pump();
        await guidelines(tester);
        h.dispose();
      });

      testWidgets('Viewer live', (tester) async {
        tester.view.physicalSize = const Size(800, 1600);
        tester.view.devicePixelRatio = 2;
        addTearDown(tester.view.reset);
        final h = tester.ensureSemantics();
        final rig = ViewerUiRig(tester);
        addTearDown(rig.controller.dispose);
        await tester.pumpWidget(themed(
            ViewerScreen(controller: rig.controller, onClose: () {}),
            brightness: brightness));
        await rig.toLive();
        await tester.pump();
        await guidelines(tester);
        h.dispose();
      });
    });
  }

  testWidgets('motion: nothing animates when the platform asks for reduced motion',
      (tester) async {
    await tester.pumpWidget(MediaQuery(
      data: const MediaQueryData(disableAnimations: true),
      child: themed(HomeScreen(onShare: () {}, onJoin: () {})),
    ));
    expect(motion(tester.element(find.byType(HomeScreen)), PwMotion.base),
        Duration.zero);
    await tester.pumpWidget(themed(HomeScreen(onShare: () {}, onJoin: () {})));
    expect(motion(tester.element(find.byType(HomeScreen)), PwMotion.base),
        PwMotion.base);
  });

  testWidgets('the app shell opens on Home with both entry points',
      (tester) async {
    final rig = HostUiRig(tester);
    addTearDown(rig.controller.dispose);
    await tester.pumpWidget(PixelWizardApp(
      deps: AppDeps(
        routerUrl: Uri.parse('wss://router.example.org/signal'),
        connector: (_) async => throw StateError('offline'),
        peerFactory: (_) async => rig.peer,
        camera: rig.camera,
      ),
    ));
    expect(find.text('Share my camera'), findsOneWidget);
    expect(find.text('Help someone'), findsOneWidget);
    await tester.tap(find.text('Help someone'));
    await tester.pump();
    expect(find.text('Enter the code'), findsOneWidget);
  });
}
