// GENERATED, do not edit.
// Source: design/tokens.json. Regenerate: dart run tool/gen_tokens.dart
// ignore_for_file: lines_longer_than_80_chars

import 'package:flutter/painting.dart';

/// Generated from `color.light`.
abstract final class PwColorLight {
  /// App background (--app-bg)
  static const Color bgCanvas = Color(0xFFF8FAFC);
  /// Cards, panels (--surface)
  static const Color bgSurface = Color(0xFFFFFFFF);
  static const Color bgSurfaceSubtle = Color(0xFFF8FAFC);
  static const Color bgSurfaceInput = Color(0xFFF9FAFB);
  static const Color borderSubtle = Color(0xFFE2E8F0);
  /// Input boundaries need 3:1
  static const Color borderStrong = Color(0xFF64748B);
  static const Color borderFocus = Color(0xFF2563EB);
  static const Color textPrimary = Color(0xFF0F172A);
  static const Color textSecondary = Color(0xFF374151);
  static const Color textMuted = Color(0xFF64748B);
  static const Color actionPrimary = Color(0xFF2563EB);
  static const Color actionPrimaryHover = Color(0xFF1D4ED8);
  static const Color actionPrimaryPressed = Color(0xFF1E40AF);
  static const Color actionOnPrimary = Color(0xFFFFFFFF);
  static const Color statusDanger = Color(0xFFDC2626);
  static const Color statusDangerBg = Color(0xFFFFF1F2);
  static const Color statusDangerBorder = Color(0xFFFECACA);
  static const Color statusWarning = Color(0xFFD97706);
  static const Color statusWarningBg = Color(0xFFFFFBEB);
  static const Color statusWarningBorder = Color(0xFFFDE68A);
  static const Color statusWarningText = Color(0xFF92400E);
  static const Color statusSuccess = Color(0xFF16A34A);
  static const Color statusSuccessBg = Color(0xFFF0FDF4);
  static const Color statusSuccessText = Color(0xFF065F46);
  static const Color statusInfo = Color(0xFF3B82F6);
  static const Color statusInfoBg = Color(0xFFEFF6FF);
  static const Color statusInfoBorder = Color(0xFFBFDBFE);
  static const Color statusInfoText = Color(0xFF1D4ED8);
  static const Color toolbarBg = Color(0xFF0F172A);
  static const Color toolbarSurface = Color(0xFF1E293B);
  static const Color toolbarHover = Color(0xFF334155);
  static const Color toolbarText = Color(0xFFE2E8F0);
  static const Color toolbarFocus = Color(0xFF93C5FD);
  static const Color screenBg = Color(0xFF020617);
  /// rgba(15,23,42,0.8); 8-digit hex is RRGGBBAA
  static const Color scrim = Color(0xCC0F172A);
}

/// Generated from `color.dark`.
abstract final class PwColorDark {
  static const Color bgCanvas = Color(0xFF0F172A);
  static const Color bgSurface = Color(0xFF1E293B);
  static const Color bgSurfaceSubtle = Color(0xFF172033);
  static const Color bgSurfaceInput = Color(0xFF0F172A);
  static const Color borderSubtle = Color(0xFF334155);
  static const Color borderStrong = Color(0xFF94A3B8);
  static const Color borderFocus = Color(0xFF93C5FD);
  static const Color textPrimary = Color(0xFFF1F5F9);
  static const Color textSecondary = Color(0xFFCBD5E1);
  static const Color textMuted = Color(0xFF94A3B8);
  static const Color actionPrimary = Color(0xFF2563EB);
  static const Color actionPrimaryHover = Color(0xFF1D4ED8);
  static const Color actionPrimaryPressed = Color(0xFF1E40AF);
  static const Color actionOnPrimary = Color(0xFFFFFFFF);
  static const Color statusDanger = Color(0xFFF87171);
  static const Color statusDangerBg = Color(0xFF3B1219);
  static const Color statusDangerBorder = Color(0xFF7F1D1D);
  static const Color statusWarning = Color(0xFFFBBF24);
  static const Color statusWarningBg = Color(0xFF3A2A07);
  static const Color statusWarningBorder = Color(0xFF78350F);
  static const Color statusWarningText = Color(0xFFFCD34D);
  static const Color statusSuccess = Color(0xFF16A34A);
  static const Color statusSuccessBg = Color(0xFF14532D);
  static const Color statusSuccessText = Color(0xFF6EE7B7);
  static const Color statusInfo = Color(0xFF60A5FA);
  static const Color statusInfoBg = Color(0xFF172554);
  static const Color statusInfoBorder = Color(0xFF1E40AF);
  static const Color statusInfoText = Color(0xFFBFDBFE);
  static const Color toolbarBg = Color(0xFF020617);
  static const Color toolbarSurface = Color(0xFF1E293B);
  static const Color toolbarHover = Color(0xFF334155);
  static const Color toolbarText = Color(0xFFE2E8F0);
  static const Color toolbarFocus = Color(0xFF93C5FD);
  static const Color screenBg = Color(0xFF020617);
  /// rgba(2,6,23,0.85)
  static const Color scrim = Color(0xD9020617);
}

/// Generated from `color.fixed`.
abstract final class PwColorFixed {
  /// Reserved session-active colour (DESIGN-SYSTEM 3): the viewing badge only. Never used for status, errors or annotations.
  static const Color sessionActive = Color(0xFFEF4444);
  /// Badge surface; badge text sits on this, not on the active colour
  static const Color sessionBg = Color(0xFF1F1F1F);
  static const Color sessionText = Color(0xFFFFFFFF);
  /// orange
  static const Color annotation0 = Color(0xFFF97316);
  /// cyan
  static const Color annotation1 = Color(0xFF06B6D4);
  /// magenta
  static const Color annotation2 = Color(0xFFD946EF);
  /// yellow
  static const Color annotation3 = Color(0xFFEAB308);
  /// lime
  static const Color annotation4 = Color(0xFF84CC16);
  /// white
  static const Color annotation5 = Color(0xFFFFFFFF);
}

/// Generated from `font.size`.
abstract final class PwFontSize {
  /// Captions, timestamps
  static const double n1 = 12.0;
  /// Body, labels
  static const double n2 = 14.0;
  /// Emphasised body; minimum for field-user-facing text
  static const double n3 = 16.0;
  /// Section headings
  static const double n4 = 20.0;
  /// Screen titles
  static const double n5 = 25.0;
  /// Connection code display
  static const double n6 = 31.0;
}

/// Generated from `space`.
abstract final class PwSpace {
  static const double n1 = 4.0;
  static const double n2 = 8.0;
  static const double n3 = 12.0;
  static const double n4 = 16.0;
  static const double n5 = 24.0;
  static const double n6 = 32.0;
  static const double n7 = 48.0;
  static const double n8 = 64.0;
}

/// Generated from `radius`.
abstract final class PwRadius {
  /// Inputs
  static const double sm = 4.0;
  /// Buttons, cards
  static const double md = 8.0;
  /// Modals
  static const double lg = 16.0;
  /// Pills, avatars
  static const double full = 9999.0;
}

/// Generated from `size`.
abstract final class PwSize {
  /// Field app minimum touch target (DESIGN-SYSTEM 5)
  static const double touchTargetMin = 56.0;
}

/// Generated from `motion`.
abstract final class PwMotion {
  /// Hover, focus
  static const Duration fast = Duration(milliseconds: 150);
  /// Panels, modals
  static const Duration base = Duration(milliseconds: 250);
  /// Screen transitions
  static const Duration slow = Duration(milliseconds: 400);
}
