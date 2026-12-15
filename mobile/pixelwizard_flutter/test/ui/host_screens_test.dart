import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/app/host_controller.dart';
import 'package:pixelwizard_flutter/theme/tokens.g.dart';
import 'package:pixelwizard_flutter/ui/host_screens.dart';

import 'ui_rig.dart';

Future<HostUiRig> pumpHost(WidgetTester tester,
    {Duration consent = const Duration(seconds: 60)}) async {
  final rig = HostUiRig(tester, consent: consent);
  addTearDown(rig.controller.dispose);
  await tester.pumpWidget(themed(HostScreen(controller: rig.controller, onClose: () {})));
  return rig;
}

void main() {
  group('consent sheet', () {
    testWidgets('Deny is first, filled and focused; there is no remember option',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pumpAndSettle(const Duration(milliseconds: 100));

      expect(find.text('Someone wants to see through your camera'), findsOneWidget);
      final deny = find.widgetWithText(FilledButton, 'Deny');
      expect(deny, findsOneWidget);
      expect(tester.widget<FilledButton>(deny).autofocus, isTrue);
      final focus = FocusManager.instance.primaryFocus;
      expect(focus, isNotNull);
      expect(
        find.descendant(
            of: deny, matching: find.byElementPredicate((e) => e == focus!.context)),
        findsOneWidget,
        reason: 'Deny holds the focus',
      );

      // Yes is the quieter, outlined button and sits below Deny.
      final yes = find.widgetWithText(OutlinedButton, 'Yes, share my camera');
      expect(yes, findsOneWidget);
      expect(tester.getTopLeft(yes).dy, greaterThan(tester.getTopLeft(deny).dy));

      // Nothing to remember the answer.
      expect(find.byType(Checkbox), findsNothing);
      expect(find.byType(Switch), findsNothing);
      expect(find.byType(Radio<bool>), findsNothing);
      expect(find.textContaining(RegExp('remember|always|don.t ask', caseSensitive: false)),
          findsNothing);
      rig.controller.answerConsent(false);
      await rig.settleAsync();
    });

    testWidgets('nothing is sent and no camera opens while the sheet is up',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pump();
      expect(rig.controller.state, HostUiState.awaitingConsent);
      expect(rig.camera.sessions, isEmpty);
      expect(rig.peer.attachCalls, 0);
      expect(find.byKey(const Key('badge-dot')), findsNothing);
      rig.controller.answerConsent(false);
      await rig.settleAsync();
    });

    testWidgets('Deny ends the session and shares nothing', (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pump();
      await tester.tap(find.text('Deny'));
      await rig.settleAsync();
      await tester.pump();
      expect(rig.controller.endReason, HostEndReason.denied);
      expect(rig.camera.sessions, isEmpty);
      expect(rig.peer.attachCalls, 0);
      expect(find.text('You said no. Nothing was shared.'), findsOneWidget);
    });

    testWidgets('only an explicit tap on Yes approves', (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pump();
      expect(rig.controller.core!.mayStreamMedia, isFalse);
      await tester.tap(find.text('Yes, share my camera'));
      await rig.settleAsync();
      await tester.pump();
      expect(rig.controller.state, HostUiState.sharing);
      expect(rig.peer.attachCalls, 1);
      await tester.tap(find.text('Stop sharing'));
      await rig.settleAsync();
    });

    testWidgets('a timeout counts as Deny', (tester) async {
      final rig = await pumpHost(tester, consent: const Duration(milliseconds: 150));
      await rig.toConsent();
      await tester.runAsync(
          () => Future<void>.delayed(const Duration(milliseconds: 400)));
      await rig.settleAsync();
      await tester.pump();
      expect(rig.controller.endReason, HostEndReason.timedOut);
      expect(rig.camera.sessions, isEmpty);
      expect(rig.peer.attachCalls, 0);
      expect(find.text('There was no answer, so nothing was shared.'), findsOneWidget);
    });

    testWidgets('the system back gesture is Deny, not a dismissal', (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pump();
      await tester.binding.handlePopRoute();
      await rig.settleAsync();
      await tester.pump();
      expect(rig.controller.endReason, HostEndReason.denied);
      expect(rig.peer.attachCalls, 0);
    });

    testWidgets('production timeout shown to the person is 60 s', (tester) async {
      final rig = await pumpHost(tester);
      await rig.toConsent();
      await tester.pump();
      expect(find.textContaining(RegExp(r'No answer in (59|60) s counts as No')), findsOneWidget);
      rig.controller.answerConsent(false);
      await rig.settleAsync();
    });
  });

  group('sharing', () {
    testWidgets('the viewing badge is on screen while sharing, with Stop',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toSharing();
      await tester.pump();
      expect(find.text('Your helper is viewing your camera'), findsOneWidget);
      expect(find.byKey(const Key('badge-dot')), findsOneWidget);
      expect(find.text('Stop sharing'), findsOneWidget);

      // Brush.Session tokens: bg fill, 3 dp active border, white text.
      final box = tester.widget<Container>(find
          .ancestor(
              of: find.text('Your helper is viewing your camera'),
              matching: find.byType(Container))
          .first);
      final deco = box.decoration! as BoxDecoration;
      expect(deco.color, PwColorFixed.sessionBg);
      final border = deco.border! as Border;
      expect(border.top.width, 3);
      expect(border.top.color, PwColorFixed.sessionActive);
      final text = tester.widget<Text>(find.text('Your helper is viewing your camera'));
      expect(text.style!.color, PwColorFixed.sessionText);
      expect(text.style!.fontSize, greaterThanOrEqualTo(16));

      await tester.tap(find.text('Stop sharing'));
      await rig.settleAsync();
    });

    testWidgets('Stop sharing ends the session and turns everything off',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toSharing();
      await tester.pump();
      final session = rig.camera.sessions.single;
      await tester.tap(find.text('Stop sharing'));
      await rig.settleAsync();
      await tester.pump();
      expect(rig.controller.state, HostUiState.ended);
      expect(rig.controller.endReason, HostEndReason.stopped);
      expect(session.stopped, isTrue);
      expect(rig.peer.hasVideoAttached, isFalse);
      expect(rig.peer.closed, isTrue);
      expect(find.text('Your helper is viewing your camera'), findsNothing);
      expect(find.text('Sharing stopped. Your camera is off.'), findsOneWidget);
    });

    testWidgets('backgrounding pauses, shows it, and keeps the badge',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toSharing();
      rig.controller.onLifecycle(AppLifecycleState.inactive);
      await rig.settleAsync();
      await tester.pump();
      expect(find.text('Sharing paused'), findsOneWidget);
      expect(find.text('Sharing paused. Nothing is being sent.'), findsOneWidget);
      expect(find.text('Stop sharing'), findsOneWidget);
      expect(rig.peer.hasVideoAttached, isFalse);
      expect(rig.camera.running, 0);
      await tester.tap(find.text('Stop sharing'));
      await rig.settleAsync();
    });

    testWidgets('field controls are on screen and Freeze toggles',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toSharing();
      await tester.pump();
      for (final l in ['Torch', 'Zoom 1x', 'Switch camera', 'Freeze', 'Hide drawings']) {
        expect(find.text(l), findsOneWidget, reason: l);
      }
      await tester.tap(find.text('Freeze'));
      await rig.settleAsync();
      await tester.pump();
      expect(find.text('Unfreeze'), findsOneWidget);
      await tester.tap(find.text('Stop sharing'));
      await rig.settleAsync();
    });
  });

  group('waiting', () {
    testWidgets('shows the code as one labelled node, with Copy and Cancel',
        (tester) async {
      final rig = await pumpHost(tester);
      await rig.toWaiting();
      await tester.pump();
      expect(find.text('K73MQ9'), findsOneWidget);
      expect(find.bySemanticsLabel('Your code is K 7 3 M Q 9'), findsOneWidget);
      expect(find.text('Copy code'), findsOneWidget);
      expect(find.text('Cancel'), findsOneWidget);
      expect(rig.camera.sessions, isEmpty);
      await tester.tap(find.text('Cancel'));
      await rig.settleAsync();
      expect(rig.controller.state, HostUiState.ended);
    });

    testWidgets('a blocked camera says so and starts nothing', (tester) async {
      final rig = await pumpHost(tester);
      rig.camera.allow = false;
      await tester.runAsync(rig.controller.start);
      await tester.pump();
      expect(find.text('Camera is off for this app'), findsOneWidget);
      expect(rig.sockets, isEmpty);
    });
  });
}
