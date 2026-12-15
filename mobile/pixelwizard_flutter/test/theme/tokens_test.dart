import 'dart:io';
import 'dart:math' as math;

import 'package:material_ui/material_ui.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/theme/app_theme.dart';
import 'package:pixelwizard_flutter/theme/tokens.g.dart';

import '../../tool/gen_tokens.dart';

/// WCAG 2.2 relative luminance and contrast ratio, alpha ignored (opaque pairs only).
double _channel(int v) {
  final s = v / 255;
  return s <= 0.03928 ? s / 12.92 : math.pow((s + 0.055) / 1.055, 2.4).toDouble();
}

double _luminance(Color c) {
  final r = _channel((c.r * 255).round());
  final g = _channel((c.g * 255).round());
  final b = _channel((c.b * 255).round());
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

double contrast(Color a, Color b) {
  final la = _luminance(a);
  final lb = _luminance(b);
  return (math.max(la, lb) + 0.05) / (math.min(la, lb) + 0.05);
}

void main() {
  test('committed tokens.g.dart matches the generator output (drift guard)', () {
    final source = File('../../design/tokens.json').readAsStringSync();
    final committed = File('lib/theme/tokens.g.dart').readAsStringSync();
    expect(committed, generateTokens(source));
    expect(committed, startsWith('// GENERATED, do not edit.'));
  });

  group('WCAG 2.2 AA contrast', () {
    void expectAtLeast(String name, Color fg, Color bg, double min) {
      expect(contrast(fg, bg), greaterThanOrEqualTo(min), reason: name);
    }

    test('light theme text pairs reach 4.5', () {
      expectAtLeast('primary text on canvas', PwColorLight.textPrimary,
          PwColorLight.bgCanvas, 4.5);
      expectAtLeast('primary text on surface', PwColorLight.textPrimary,
          PwColorLight.bgSurface, 4.5);
      expectAtLeast('secondary text on surface', PwColorLight.textSecondary,
          PwColorLight.bgSurface, 4.5);
      expectAtLeast('muted text on surface', PwColorLight.textMuted,
          PwColorLight.bgSurface, 4.5);
      expectAtLeast('on-primary on primary', PwColorLight.actionOnPrimary,
          PwColorLight.actionPrimary, 4.5);
      expectAtLeast('on-primary on primary hover', PwColorLight.actionOnPrimary,
          PwColorLight.actionPrimaryHover, 4.5);
      expectAtLeast('warning text on warning bg', PwColorLight.statusWarningText,
          PwColorLight.statusWarningBg, 4.5);
      expectAtLeast('success text on success bg', PwColorLight.statusSuccessText,
          PwColorLight.statusSuccessBg, 4.5);
      expectAtLeast('info text on info bg', PwColorLight.statusInfoText,
          PwColorLight.statusInfoBg, 4.5);
      expectAtLeast('toolbar text on toolbar bg', PwColorLight.toolbarText,
          PwColorLight.toolbarBg, 4.5);
    });

    test('dark theme text pairs reach 4.5', () {
      expectAtLeast('primary text on canvas', PwColorDark.textPrimary,
          PwColorDark.bgCanvas, 4.5);
      expectAtLeast('secondary text on surface', PwColorDark.textSecondary,
          PwColorDark.bgSurface, 4.5);
      expectAtLeast('muted text on surface', PwColorDark.textMuted,
          PwColorDark.bgSurface, 4.5);
      expectAtLeast('warning text on warning bg', PwColorDark.statusWarningText,
          PwColorDark.statusWarningBg, 4.5);
      expectAtLeast('success text on success bg', PwColorDark.statusSuccessText,
          PwColorDark.statusSuccessBg, 4.5);
      expectAtLeast('info text on info bg', PwColorDark.statusInfoText,
          PwColorDark.statusInfoBg, 4.5);
    });

    test('UI boundaries and large text reach 3', () {
      expectAtLeast('input border on surface', PwColorLight.borderStrong,
          PwColorLight.bgSurface, 3);
      expectAtLeast('dark input border on surface', PwColorDark.borderStrong,
          PwColorDark.bgSurface, 3);
      expectAtLeast('focus ring on surface', PwColorLight.borderFocus,
          PwColorLight.bgSurface, 3);
      expectAtLeast('dark focus ring on surface', PwColorDark.borderFocus,
          PwColorDark.bgSurface, 3);
      expectAtLeast('danger on surface', PwColorLight.statusDanger,
          PwColorLight.bgSurface, 3);
    });

    test('viewing badge: text on its surface is AA, active colour is UI-visible',
        () {
      expectAtLeast('badge text on badge bg', PwColorFixed.sessionText,
          PwColorFixed.sessionBg, 4.5);
      expectAtLeast('session-active colour on badge bg',
          PwColorFixed.sessionActive, PwColorFixed.sessionBg, 3);
      // White text directly on the active red is only large-text AA (3.76), so
      // the badge must put its text on sessionBg, never on sessionActive.
      expectAtLeast('badge text on session-active colour (large text only)',
          PwColorFixed.sessionText, PwColorFixed.sessionActive, 3);
      expect(
        contrast(PwColorFixed.sessionText, PwColorFixed.sessionActive),
        lessThan(4.5),
      );
    });

    test('session-active colour is not reused by any other token', () {
      final others = <Color>[
        PwColorLight.statusDanger,
        PwColorDark.statusDanger,
        PwColorLight.statusWarning,
        PwColorLight.statusSuccess,
        PwColorLight.actionPrimary,
        PwColorFixed.annotation0,
        PwColorFixed.annotation1,
        PwColorFixed.annotation2,
        PwColorFixed.annotation3,
        PwColorFixed.annotation4,
        PwColorFixed.annotation5,
      ];
      expect(others, isNot(contains(PwColorFixed.sessionActive)));
    });
  });

  test('field-app size floors', () {
    expect(PwSize.touchTargetMin, greaterThanOrEqualTo(56));
    expect(PwFontSize.n3, 16);
    expect(PwFontSize.n3, greaterThanOrEqualTo(16));
    expect(PwSpace.n1, 4);
    expect(PwMotion.fast, const Duration(milliseconds: 150));
    expect(PwMotion.slow, const Duration(milliseconds: 400));
  });

  group('app theme', () {
    test('buttons are at least 56x56 and tap targets padded', () {
      for (final brightness in Brightness.values) {
        final theme = buildAppTheme(brightness);
        expect(theme.materialTapTargetSize, MaterialTapTargetSize.padded);
        final styles = <ButtonStyle?>[
          theme.elevatedButtonTheme.style,
          theme.filledButtonTheme.style,
          theme.outlinedButtonTheme.style,
          theme.textButtonTheme.style,
        ];
        for (final style in styles) {
          final size = style!.minimumSize!.resolve(<WidgetState>{})!;
          expect(size.width, greaterThanOrEqualTo(56));
          expect(size.height, greaterThanOrEqualTo(56));
        }
        expect(theme.textTheme.bodyMedium!.fontSize, greaterThanOrEqualTo(16));
      }
    });

    testWidgets('reducedMotion follows MediaQuery.disableAnimations',
        (tester) async {
      late bool seen;
      Widget host({required bool disable}) => MediaQuery(
            data: MediaQueryData(disableAnimations: disable),
            child: Builder(builder: (context) {
              seen = reducedMotion(context);
              return const SizedBox();
            }),
          );
      await tester.pumpWidget(host(disable: true));
      expect(seen, isTrue);
      await tester.pumpWidget(host(disable: false));
      expect(seen, isFalse);
    });
  });
}
