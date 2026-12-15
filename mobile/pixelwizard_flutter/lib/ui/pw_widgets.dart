import 'package:material_ui/material_ui.dart';

import '../theme/app_theme.dart';
import '../theme/tokens.g.dart';

/// Brightness-aware token lookups used by every screen.
class PwColors {
  PwColors._(this.dark);
  factory PwColors.of(BuildContext context) =>
      PwColors._(Theme.of(context).brightness == Brightness.dark);

  final bool dark;
  Color get canvas => dark ? PwColorDark.bgCanvas : PwColorLight.bgCanvas;
  Color get surface => dark ? PwColorDark.bgSurface : PwColorLight.bgSurface;
  Color get text => dark ? PwColorDark.textPrimary : PwColorLight.textPrimary;
  Color get textSecondary =>
      dark ? PwColorDark.textSecondary : PwColorLight.textSecondary;
  Color get border => dark ? PwColorDark.borderStrong : PwColorLight.borderStrong;
  Color get primary => dark ? PwColorDark.actionPrimary : PwColorLight.actionPrimary;
  Color get danger => dark ? PwColorDark.statusDanger : PwColorLight.statusDanger;
  Color get warningBg =>
      dark ? PwColorDark.statusWarningBg : PwColorLight.statusWarningBg;
  Color get warningText =>
      dark ? PwColorDark.statusWarningText : PwColorLight.statusWarningText;
  Color get infoBg => dark ? PwColorDark.statusInfoBg : PwColorLight.statusInfoBg;
  Color get infoText =>
      dark ? PwColorDark.statusInfoText : PwColorLight.statusInfoText;
}

/// Standard page frame: safe area, padding, optional heading.
class PwPage extends StatelessWidget {
  const PwPage({super.key, this.title, required this.children, this.scroll = true});

  final String? title;
  final List<Widget> children;
  final bool scroll;

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    final body = Column(
      crossAxisAlignment: CrossAxisAlignment.stretch,
      children: [
        if (title != null)
          Padding(
            padding: const EdgeInsets.only(bottom: PwSpace.n5),
            child: Semantics(
              header: true,
              child: Text(title!,
                  style: TextStyle(
                      fontSize: PwFontSize.n5,
                      fontWeight: FontWeight.w700,
                      color: c.text)),
            ),
          ),
        ...children,
      ],
    );
    return Scaffold(
      body: SafeArea(
        child: scroll
            ? SingleChildScrollView(
                padding: const EdgeInsets.all(PwSpace.n4), child: body)
            : Padding(padding: const EdgeInsets.all(PwSpace.n4), child: body),
      ),
    );
  }
}

/// A full-width button, at least 56 dp tall, 16 sp label. [primary] picks the
/// filled style; otherwise it is outlined.
class PwButton extends StatelessWidget {
  const PwButton({
    super.key,
    required this.label,
    required this.onPressed,
    this.primary = true,
    this.autofocus = false,
    this.icon,
  });

  final String label;
  final VoidCallback? onPressed;
  final bool primary;
  final bool autofocus;
  final IconData? icon;

  @override
  Widget build(BuildContext context) {
    final child = Row(
      mainAxisSize: MainAxisSize.min,
      mainAxisAlignment: MainAxisAlignment.center,
      children: [
        if (icon != null) ...[
          ExcludeSemantics(child: Icon(icon, size: 24)),
          const SizedBox(width: PwSpace.n2),
        ],
        Flexible(child: Text(label, textAlign: TextAlign.center)),
      ],
    );
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: PwSize.touchTargetMin),
      child: primary
          ? FilledButton(
              autofocus: autofocus, onPressed: onPressed, child: child)
          // Text and border use the high-contrast tokens (the blue action
          // colour on a dark surface is under 4.5:1).
          : OutlinedButton(
              autofocus: autofocus,
              onPressed: onPressed,
              style: OutlinedButton.styleFrom(
                foregroundColor: PwColors.of(context).text,
                side: BorderSide(color: PwColors.of(context).border, width: 2),
              ),
              child: child),
    );
  }
}

/// A compact toggle used for the camera and drawing controls. Always at least
/// 56 x 56; the visible label is the spoken label.
class PwToolButton extends StatelessWidget {
  const PwToolButton({
    super.key,
    required this.label,
    required this.icon,
    required this.onPressed,
    this.selected = false,
    this.dark = false,
  });

  final String label;
  final IconData icon;
  final VoidCallback? onPressed;
  final bool selected;

  /// True on the dark session surfaces (toolbar tokens).
  final bool dark;

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    final fg = dark ? PwColorDark.toolbarText : c.text;
    final bg = selected
        ? (dark ? PwColorDark.toolbarHover : c.infoBg)
        : (dark ? PwColorDark.toolbarSurface : c.surface);
    return Semantics(
      button: true,
      selected: selected,
      enabled: onPressed != null,
      label: label,
      excludeSemantics: true,
      onTap: onPressed,
      child: Material(
        color: bg,
        shape: RoundedRectangleBorder(
          borderRadius: BorderRadius.circular(PwRadius.md),
          side: BorderSide(
              color: selected ? c.primary : (dark ? PwColorDark.toolbarHover : c.border),
              width: selected ? 3 : 1),
        ),
        child: InkWell(
          onTap: onPressed,
          borderRadius: BorderRadius.circular(PwRadius.md),
          child: ConstrainedBox(
            constraints: const BoxConstraints(
                minWidth: PwSize.touchTargetMin, minHeight: PwSize.touchTargetMin),
            child: Padding(
              padding: const EdgeInsets.symmetric(
                  horizontal: PwSpace.n3, vertical: PwSpace.n2),
              child: Row(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Icon(icon, size: 24, color: fg),
                  const SizedBox(width: PwSpace.n2),
                  Text(label,
                      style: TextStyle(
                          fontSize: PwFontSize.n3,
                          fontWeight: FontWeight.w600,
                          color: fg)),
                ],
              ),
            ),
          ),
        ),
      ),
    );
  }
}

/// A calm status panel (info or warning), never colour-only: it always has text.
class PwNotice extends StatelessWidget {
  const PwNotice(this.message, {super.key, this.warning = false});
  final String message;
  final bool warning;

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    return Container(
      padding: const EdgeInsets.all(PwSpace.n4),
      decoration: BoxDecoration(
        color: warning ? c.warningBg : c.infoBg,
        borderRadius: BorderRadius.circular(PwRadius.md),
      ),
      child: Text(message,
          style: TextStyle(
              fontSize: PwFontSize.n3,
              color: warning ? c.warningText : c.infoText)),
    );
  }
}

/// Fades only when the platform allows motion.
Duration motion(BuildContext context, Duration d) =>
    reducedMotion(context) ? Duration.zero : d;
