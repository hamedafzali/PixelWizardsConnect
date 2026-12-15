import 'dart:async';

import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

import '../app/host_controller.dart';
import '../theme/tokens.g.dart';
import 'annotation_layer.dart';
import 'pw_widgets.dart';

/// Plain-words text for why a host session ended.
String hostEndMessage(HostEndReason? r) => switch (r) {
      HostEndReason.stopped => 'Sharing stopped. Your camera is off.',
      HostEndReason.denied => 'You said no. Nothing was shared.',
      HostEndReason.timedOut => 'There was no answer, so nothing was shared.',
      HostEndReason.helperLeft => 'Your helper left. Your camera is off.',
      HostEndReason.connectionLost =>
        'The connection was lost. Your camera is off.',
      HostEndReason.codeProblem =>
        "Couldn't get a code. Check your internet and try again.",
      HostEndReason.error || null => 'Something went wrong. Your camera is off.',
    };

/// The host flow: waiting, consent, active, ended.
class HostScreen extends StatelessWidget {
  const HostScreen({super.key, required this.controller, required this.onClose});

  final HostController controller;

  /// Leaves the host flow (back to Home).
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: controller,
      builder: (context, _) {
        switch (controller.state) {
          case HostUiState.idle:
          case HostUiState.requestingCamera:
          case HostUiState.registering:
            return const PwPage(title: 'Share my camera', children: [
              PwNotice('Getting ready...'),
            ]);
          case HostUiState.cameraBlocked:
            return PwPage(title: 'Camera is off for this app', children: [
              const PwNotice(
                  'To share your camera, allow camera access for PixelWizard in your phone settings, then try again.',
                  warning: true),
              const SizedBox(height: PwSpace.n5),
              PwButton(label: 'Back', onPressed: onClose),
            ]);
          case HostUiState.waiting:
          case HostUiState.connecting:
            return _Waiting(controller: controller, onCancel: _cancel);
          case HostUiState.awaitingConsent:
            return PopScope(
              canPop: false,
              onPopInvokedWithResult: (_, _) => controller.answerConsent(null),
              child: Stack(
                children: [
                  _Waiting(controller: controller, onCancel: null),
                  const ModalBarrier(dismissible: false, color: PwColorLight.scrim),
                  Align(
                    alignment: Alignment.bottomCenter,
                    child: ConsentSheet(
                      onAnswer: controller.answerConsent,
                      timeout: controller.consentTimeout,
                      askedAt: controller.consentAskedAt,
                    ),
                  ),
                ],
              ),
            );
          case HostUiState.sharing:
          case HostUiState.paused:
            return HostActive(controller: controller);
          case HostUiState.ended:
            return PwPage(title: 'Sharing is over', children: [
              PwNotice(hostEndMessage(controller.endReason)),
              const SizedBox(height: PwSpace.n5),
              PwButton(label: 'Done', onPressed: onClose),
            ]);
        }
      },
    );
  }

  Future<void> _cancel() async {
    await controller.stop();
    onClose();
  }
}

class _Waiting extends StatelessWidget {
  const _Waiting({required this.controller, required this.onCancel});
  final HostController controller;
  final Future<void> Function()? onCancel;

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    final code = controller.code ?? '';
    final connecting = controller.state != HostUiState.waiting;
    return PwPage(
      title: 'Your code',
      children: [
        Text('Tell your helper this code. They type it in their app.',
            style: TextStyle(fontSize: PwFontSize.n3, color: c.textSecondary)),
        const SizedBox(height: PwSpace.n5),
        // One node so a screen reader says the code once, letter by letter.
        Semantics(
          label: 'Your code is ${code.split('').join(' ')}',
          excludeSemantics: true,
          child: Container(
            padding: const EdgeInsets.symmetric(vertical: PwSpace.n5),
            alignment: Alignment.center,
            decoration: BoxDecoration(
              color: c.surface,
              borderRadius: BorderRadius.circular(PwRadius.lg),
              border: Border.all(color: c.border, width: 2),
            ),
            child: Text(code,
                style: TextStyle(
                    fontSize: PwFontSize.n6,
                    fontWeight: FontWeight.w800,
                    letterSpacing: 6,
                    color: c.text)),
          ),
        ),
        const SizedBox(height: PwSpace.n4),
        PwButton(
          label: 'Copy code',
          primary: false,
          icon: Icons.copy,
          onPressed: code.isEmpty
              ? null
              : () => Clipboard.setData(ClipboardData(text: code)),
        ),
        const SizedBox(height: PwSpace.n4),
        PwNotice(connecting
            ? 'Someone joined. Connecting...'
            : 'Waiting for your helper. Your camera is off.'),
        const SizedBox(height: PwSpace.n5),
        PwButton(label: 'Cancel', primary: false, onPressed: onCancel),
      ],
    );
  }
}

/// The consent sheet (DESIGN-SYSTEM 6c.3). Deny is the default and focused
/// answer. There is no "remember" option. Closing it any other way, or letting
/// the timer run out, is Deny.
class ConsentSheet extends StatefulWidget {
  const ConsentSheet({
    super.key,
    required this.onAnswer,
    required this.timeout,
    required this.askedAt,
    this.now = DateTime.now,
  });

  /// `true` only for an explicit tap on "Yes". `false` for Deny. Anything else
  /// is treated as Deny by the controller.
  final void Function(bool? approve) onAnswer;
  final Duration timeout;
  final DateTime? askedAt;
  final DateTime Function() now;

  @override
  State<ConsentSheet> createState() => _ConsentSheetState();
}

class _ConsentSheetState extends State<ConsentSheet> {
  Timer? _tick;

  @override
  void initState() {
    super.initState();
    _tick = Timer.periodic(const Duration(seconds: 1), (_) {
      if (mounted) setState(() {});
    });
  }

  @override
  void dispose() {
    _tick?.cancel();
    super.dispose();
  }

  int get _secondsLeft {
    final asked = widget.askedAt;
    if (asked == null) return widget.timeout.inSeconds;
    final left = widget.timeout - widget.now().difference(asked);
    return left.isNegative ? 0 : left.inSeconds;
  }

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    return Semantics(
      scopesRoute: true,
      explicitChildNodes: true,
      namesRoute: true,
      label: 'Camera request',
      child: Material(
        color: c.surface,
        elevation: 8,
        borderRadius: const BorderRadius.vertical(
            top: Radius.circular(PwRadius.lg)),
        child: SafeArea(
          top: false,
          child: Padding(
            padding: const EdgeInsets.all(PwSpace.n5),
            child: Column(
              mainAxisSize: MainAxisSize.min,
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                Semantics(
                  header: true,
                  liveRegion: true,
                  child: Text('Someone wants to see through your camera',
                      style: TextStyle(
                          fontSize: PwFontSize.n4,
                          fontWeight: FontWeight.w700,
                          color: c.text)),
                ),
                const SizedBox(height: PwSpace.n3),
                Text(
                    'They will see what your camera sees and can draw on it. '
                    'They cannot control your phone.',
                    style: TextStyle(
                        fontSize: PwFontSize.n3, color: c.textSecondary)),
                const SizedBox(height: PwSpace.n3),
                Text(
                    'No answer in $_secondsLeft s counts as No.',
                    style: TextStyle(
                        fontSize: PwFontSize.n3, color: c.textSecondary)),
                const SizedBox(height: PwSpace.n4),
                // Deny first, filled and focused: the safe answer is the default.
                PwButton(
                  label: 'Deny',
                  autofocus: true,
                  onPressed: () => widget.onAnswer(false),
                ),
                const SizedBox(height: PwSpace.n3),
                PwButton(
                  label: 'Yes, share my camera',
                  primary: false,
                  onPressed: () => widget.onAnswer(true),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

/// The always-visible "your helper is viewing" strip (DESIGN-SYSTEM 6c.4).
class ViewingBadge extends StatelessWidget {
  const ViewingBadge({super.key, required this.paused, required this.onStop});

  final bool paused;
  final VoidCallback onStop;

  @override
  Widget build(BuildContext context) {
    final text = paused
        ? 'Sharing paused. Nothing is being sent.'
        : 'Your helper is viewing your camera';
    return Semantics(
      container: true,
      liveRegion: true,
      child: Container(
        padding: const EdgeInsets.all(PwSpace.n3),
        decoration: BoxDecoration(
          color: PwColorFixed.sessionBg,
          border: Border.all(color: PwColorFixed.sessionActive, width: 3),
          borderRadius: BorderRadius.circular(PwRadius.md),
        ),
        child: Row(
          children: [
            ExcludeSemantics(
              child: Container(
                key: const Key('badge-dot'),
                width: 14,
                height: 14,
                decoration: const BoxDecoration(
                    color: PwColorFixed.sessionActive, shape: BoxShape.circle),
              ),
            ),
            const SizedBox(width: PwSpace.n3),
            const ExcludeSemantics(
                child: Icon(Icons.visibility,
                    color: PwColorFixed.sessionText, size: 24)),
            const SizedBox(width: PwSpace.n2),
            Expanded(
              child: Text(text,
                  style: const TextStyle(
                      fontSize: PwFontSize.n3,
                      fontWeight: FontWeight.w600,
                      color: PwColorFixed.sessionText)),
            ),
            const SizedBox(width: PwSpace.n2),
            ConstrainedBox(
              constraints: const BoxConstraints(
                  minHeight: PwSize.touchTargetMin,
                  minWidth: PwSize.touchTargetMin),
              child: FilledButton(
                onPressed: onStop,
                style: FilledButton.styleFrom(
                  backgroundColor: PwColorFixed.sessionText,
                  foregroundColor: PwColorFixed.sessionBg,
                ),
                child: const Text('Stop sharing'),
              ),
            ),
          ],
        ),
      ),
    );
  }
}

/// Sharing (or paused). Preview, badge, field controls. Annotations are drawn
/// as an overlay above the preview and never reach the stream.
class HostActive extends StatelessWidget {
  const HostActive({super.key, required this.controller});
  final HostController controller;

  @override
  Widget build(BuildContext context) {
    final paused = controller.state == HostUiState.paused;
    final session = controller.cameraSession;
    final marks = controller.annotations;
    return Scaffold(
      backgroundColor: PwColorDark.screenBg,
      body: SafeArea(
        child: Column(
          children: [
            Padding(
              padding: const EdgeInsets.all(PwSpace.n2),
              child: ViewingBadge(paused: paused, onStop: controller.stop),
            ),
            Expanded(
              child: Center(
                child: paused || session == null
                    ? Padding(
                        padding: const EdgeInsets.all(PwSpace.n5),
                        child: Column(
                          mainAxisSize: MainAxisSize.min,
                          crossAxisAlignment: CrossAxisAlignment.stretch,
                          children: [
                            const Text('Sharing paused',
                                textAlign: TextAlign.center,
                                style: TextStyle(
                                    fontSize: PwFontSize.n5,
                                    fontWeight: FontWeight.w700,
                                    color: PwColorFixed.sessionText)),
                            const SizedBox(height: PwSpace.n3),
                            const Text(
                                'The app was in the background, so your camera is off.',
                                textAlign: TextAlign.center,
                                style: TextStyle(
                                    fontSize: PwFontSize.n3,
                                    color: PwColorFixed.sessionText)),
                            const SizedBox(height: PwSpace.n4),
                            PwButton(
                                label: 'Resume sharing',
                                onPressed: controller.resumeSharing),
                          ],
                        ),
                      )
                    : AspectRatio(
                        aspectRatio: session.aspectRatio ?? 9 / 16,
                        child: Stack(
                          fit: StackFit.expand,
                          children: [
                            session.buildPreview(context),
                            if (!controller.drawingsHidden)
                              IgnorePointer(
                                  child: AnnotationLayer(annotations: marks)),
                          ],
                        ),
                      ),
              ),
            ),
            if (!paused && session != null)
              Container(
                color: PwColorDark.toolbarBg,
                padding: const EdgeInsets.all(PwSpace.n2),
                child: Wrap(
                  spacing: PwSpace.n2,
                  runSpacing: PwSpace.n2,
                  children: [
                    if (controller.torchAvailable)
                      PwToolButton(
                        dark: true,
                        label: 'Torch',
                        icon: Icons.flashlight_on,
                        selected: controller.torchOn,
                        onPressed: controller.toggleTorch,
                      ),
                    PwToolButton(
                      dark: true,
                      label: 'Zoom ${controller.zoom.round()}x',
                      icon: Icons.zoom_in,
                      onPressed: () =>
                          controller.setZoom(controller.zoom >= 3 ? 1 : controller.zoom + 1),
                    ),
                    PwToolButton(
                      dark: true,
                      label: 'Switch camera',
                      icon: Icons.cameraswitch,
                      onPressed: controller.switchCamera,
                    ),
                    PwToolButton(
                      dark: true,
                      label: controller.freeze.isFrozen ? 'Unfreeze' : 'Freeze',
                      icon: Icons.pause_circle,
                      selected: controller.freeze.isFrozen,
                      onPressed: controller.toggleFreeze,
                    ),
                    PwToolButton(
                      dark: true,
                      label: controller.drawingsHidden
                          ? 'Show drawings'
                          : 'Hide drawings',
                      icon: controller.drawingsHidden
                          ? Icons.visibility
                          : Icons.visibility_off,
                      onPressed: () => controller
                          .setDrawingsHidden(!controller.drawingsHidden),
                    ),
                    if (marks.isNotEmpty)
                      PwToolButton(
                        dark: true,
                        label: 'Clear drawings',
                        icon: Icons.delete_outline,
                        onPressed: controller.clearDrawings,
                      ),
                  ],
                ),
              ),
          ],
        ),
      ),
    );
  }
}
