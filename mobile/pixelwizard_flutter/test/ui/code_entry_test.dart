import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/ui/home_and_code_screens.dart';

import 'ui_rig.dart';

void main() {
  Future<List<String>> pumpEntry(WidgetTester tester) async {
    final joined = <String>[];
    await tester.pumpWidget(themed(CodeEntryScreen(onJoin: joined.add, onBack: () {})));
    return joined;
  }

  testWidgets('typing is upper-cased and limited to six characters', (tester) async {
    await pumpEntry(tester);
    await tester.enterText(find.byType(TextField), 'k73-mq9xyz');
    expect(tester.widget<TextField>(find.byType(TextField)).controller!.text, 'K73MQ9');
  });

  testWidgets('a valid code joins, normalised', (tester) async {
    final joined = await pumpEntry(tester);
    await tester.enterText(find.byType(TextField), 'k73 mq9');
    await tester.tap(find.text('Join'));
    await tester.pump();
    expect(joined, ['K73MQ9']);
    expect(find.textContaining("That isn't a code"), findsNothing);
  });

  for (final bad in ['', 'K73', 'K73MQ', 'K73MQ0', 'K73MQO', 'K73MQ1', 'K73MQI']) {
    testWidgets('"$bad" is refused with a plain message and nothing is joined',
        (tester) async {
      final joined = await pumpEntry(tester);
      await tester.enterText(find.byType(TextField), bad);
      await tester.tap(find.text('Join'));
      await tester.pump();
      expect(joined, isEmpty);
      expect(find.text("That isn't a code. Codes have 6 letters and numbers."),
          findsOneWidget);
    });
  }

  testWidgets('the alphabet hint is visible', (tester) async {
    await pumpEntry(tester);
    expect(find.text('Codes never contain 0, O, 1 or I.'), findsOneWidget);
  });

  testWidgets('the error clears when you edit', (tester) async {
    await pumpEntry(tester);
    await tester.tap(find.text('Join'));
    await tester.pump();
    expect(find.textContaining("That isn't a code"), findsOneWidget);
    await tester.enterText(find.byType(TextField), 'K');
    await tester.pump();
    expect(find.textContaining("That isn't a code"), findsNothing);
  });

  testWidgets('Paste code fills the field from the clipboard', (tester) async {
    await pumpEntry(tester);
    tester.binding.defaultBinaryMessenger
        .setMockMethodCallHandler(SystemChannels.platform, (call) async {
      if (call.method == 'Clipboard.getData') return {'text': ' k73-mq9 '};
      return null;
    });
    addTearDown(() => tester.binding.defaultBinaryMessenger
        .setMockMethodCallHandler(SystemChannels.platform, null));
    await tester.tap(find.text('Paste code'));
    await tester.pump();
    await tester.pump();
    expect(tester.widget<TextField>(find.byType(TextField)).controller!.text, 'K73MQ9');
  });

  testWidgets('a problem from the router is shown', (tester) async {
    await tester.pumpWidget(themed(CodeEntryScreen(
        onJoin: (_) {},
        onBack: () {},
        problem: "That code didn't work. Check it and try again.")));
    expect(find.text("That code didn't work. Check it and try again."), findsOneWidget);
  });
}
