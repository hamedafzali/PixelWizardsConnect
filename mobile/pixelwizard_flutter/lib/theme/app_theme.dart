import 'package:material_ui/material_ui.dart';

import 'tokens.g.dart';

/// Builds the Material 3 theme from the generated design tokens
/// (docs/DESIGN-SYSTEM.md section 9: tokens feed ThemeData, never bypassed).
///
/// Field-app rules: every button is at least [PwSize.touchTargetMin] square and
/// tap targets are padded; body text is never below font.size.3 (16).
ThemeData buildAppTheme(Brightness brightness) {
  final dark = brightness == Brightness.dark;
  final bg = dark ? PwColorDark.bgCanvas : PwColorLight.bgCanvas;
  final surface = dark ? PwColorDark.bgSurface : PwColorLight.bgSurface;
  final text = dark ? PwColorDark.textPrimary : PwColorLight.textPrimary;
  final textSecondary =
      dark ? PwColorDark.textSecondary : PwColorLight.textSecondary;
  final primary = dark ? PwColorDark.actionPrimary : PwColorLight.actionPrimary;
  final onPrimary =
      dark ? PwColorDark.actionOnPrimary : PwColorLight.actionOnPrimary;
  final danger = dark ? PwColorDark.statusDanger : PwColorLight.statusDanger;
  final border = dark ? PwColorDark.borderStrong : PwColorLight.borderStrong;
  final borderSubtle =
      dark ? PwColorDark.borderSubtle : PwColorLight.borderSubtle;
  final borderFocus = dark ? PwColorDark.borderFocus : PwColorLight.borderFocus;
  final textMuted = dark ? PwColorDark.textMuted : PwColorLight.textMuted;

  final scheme = ColorScheme(
    brightness: brightness,
    primary: primary,
    onPrimary: onPrimary,
    secondary: primary,
    onSecondary: onPrimary,
    error: danger,
    onError: PwColorLight.actionOnPrimary,
    surface: surface,
    onSurface: text,
    outline: border,
  );

  const minSize = Size(PwSize.touchTargetMin, PwSize.touchTargetMin);
  final shape = RoundedRectangleBorder(
    borderRadius: BorderRadius.circular(PwRadius.md),
  );
  final label = TextStyle(
    fontSize: PwFontSize.n3,
    fontWeight: FontWeight.w600,
  );

  return ThemeData(
    useMaterial3: true,
    colorScheme: scheme,
    scaffoldBackgroundColor: bg,
    materialTapTargetSize: MaterialTapTargetSize.padded,
    textTheme: Typography.material2021().black.apply(
          bodyColor: text,
          displayColor: text,
        ).copyWith(
          bodyLarge: TextStyle(fontSize: PwFontSize.n3, color: text),
          bodyMedium: TextStyle(fontSize: PwFontSize.n3, color: text),
          bodySmall: TextStyle(fontSize: PwFontSize.n2, color: textSecondary),
          titleMedium: TextStyle(fontSize: PwFontSize.n4, color: text),
          headlineSmall: TextStyle(fontSize: PwFontSize.n5, color: text),
        ),
    elevatedButtonTheme: ElevatedButtonThemeData(
      style: ElevatedButton.styleFrom(
        minimumSize: minSize,
        shape: shape,
        textStyle: label,
      ),
    ),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(
        minimumSize: minSize,
        shape: shape,
        textStyle: label,
      ),
    ),
    outlinedButtonTheme: OutlinedButtonThemeData(
      // Text uses the primary text token and the border the strong border
      // token: both meet AA on the surface (4.5:1 text, 3:1 border) in light
      // and dark, unlike the blue action colour on the dark surface. Disabled
      // is muted text and a subtle border (inactive controls are exempt).
      style: OutlinedButton.styleFrom(
        minimumSize: minSize,
        shape: shape,
        textStyle: label,
      ).copyWith(
        foregroundColor: WidgetStateProperty.resolveWith(
          (s) => s.contains(WidgetState.disabled) ? textMuted : text,
        ),
        overlayColor: WidgetStateProperty.resolveWith((s) {
          if (s.contains(WidgetState.pressed)) return text.withAlpha(0x24);
          if (s.contains(WidgetState.hovered)) return text.withAlpha(0x14);
          if (s.contains(WidgetState.focused)) return text.withAlpha(0x1F);
          return null;
        }),
        side: WidgetStateProperty.resolveWith((s) {
          if (s.contains(WidgetState.disabled)) {
            return BorderSide(color: borderSubtle, width: 2);
          }
          if (s.contains(WidgetState.focused)) {
            return BorderSide(color: borderFocus, width: 3);
          }
          return BorderSide(color: border, width: 2);
        }),
      ),
    ),
    textButtonTheme: TextButtonThemeData(
      style: TextButton.styleFrom(
        minimumSize: minSize,
        shape: shape,
        textStyle: label,
      ),
    ),
    iconButtonTheme: IconButtonThemeData(
      style: IconButton.styleFrom(minimumSize: minSize),
    ),
  );
}

/// True when the platform asks for reduced motion (MediaQuery.disableAnimations).
/// Animations must be skipped or shortened when this returns true.
bool reducedMotion(BuildContext context) =>
    MediaQuery.maybeDisableAnimationsOf(context) ?? false;
