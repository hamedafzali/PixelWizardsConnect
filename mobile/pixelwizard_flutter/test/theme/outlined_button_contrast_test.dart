import 'dart:math' as math;

import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/theme/app_theme.dart';
import 'package:pixelwizard_flutter/theme/tokens.g.dart';
import 'package:pixelwizard_flutter/ui/pw_widgets.dart';

double _lum(Color c) {
  double ch(double v) =>
      v <= 0.03928 ? v / 12.92 : math.pow((v + 0.055) / 1.055, 2.4).toDouble();
  return 0.2126 * ch(c.r) + 0.7152 * ch(c.g) + 0.0722 * ch(c.b);
}

/// WCAG 2.x contrast ratio between two opaque colours.
double contrast(Color a, Color b) {
  final l1 = _lum(a), l2 = _lum(b);
  final hi = l1 > l2 ? l1 : l2, lo = l1 > l2 ? l2 : l1;
  return (hi + 0.05) / (lo + 0.05);
}

void main() {
  for (final b in [Brightness.light, Brightness.dark]) {
    final dark = b == Brightness.dark;
    final theme = buildAppTheme(b);
    final style = theme.outlinedButtonTheme.style!;
    final surfaces = {
      'scaffold': theme.scaffoldBackgroundColor,
      'surface': dark ? PwColorDark.bgSurface : PwColorLight.bgSurface,
    };
    final states = {
      'enabled': <WidgetState>{},
      'focused': {WidgetState.focused},
      'pressed': {WidgetState.pressed},
      'hovered': {WidgetState.hovered},
    };
    for (final s in states.entries) {
      for (final bg in surfaces.entries) {
        test('${b.name} ${s.key} on ${bg.key}: text >= 4.5, border >= 3', () {
          final fg = style.foregroundColor!.resolve(s.value)!;
          final side = style.side!.resolve(s.value)!;
          final overlay = style.overlayColor!.resolve(s.value);
          final base =
              overlay == null ? bg.value : Color.alphaBlend(overlay, bg.value);
          expect(contrast(fg, base), greaterThanOrEqualTo(4.5));
          expect(contrast(side.color, bg.value), greaterThanOrEqualTo(3.0));
        });
      }
    }
    test('${b.name} disabled stays legible (>= 3:1 text)', () {
      final fg = style.foregroundColor!.resolve({WidgetState.disabled})!;
      expect(contrast(fg, theme.scaffoldBackgroundColor),
          greaterThanOrEqualTo(3.0));
    });

    Future<void> pump(WidgetTester t, Widget w) async {
      final h = t.ensureSemantics();
      await t.pumpWidget(MaterialApp(
        theme: theme,
        home: Scaffold(body: Center(child: w)),
      ));
      await expectLater(t, meetsGuideline(textContrastGuideline));
      h.dispose();
    }

    testWidgets(
        '${b.name} plain OutlinedButton passes textContrastGuideline',
        (t) => pump(t,
            OutlinedButton(onPressed: () {}, child: const Text('Help someone'))));
    testWidgets(
        '${b.name} PwButton outlined passes textContrastGuideline',
        (t) => pump(t,
            PwButton(label: 'Help someone', primary: false, onPressed: () {})));
  }
}
