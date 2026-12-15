import 'package:material_ui/material_ui.dart';

import '../app/annotation_composer.dart';
import '../app/viewer_controller.dart';
import '../protocol/protocol.dart';
import '../theme/tokens.g.dart';
import 'annotation_layer.dart';
import 'pw_widgets.dart';

String viewerEndMessage(ViewerEndReason? r) => switch (r) {
      ViewerEndReason.left => 'You left the session.',
      ViewerEndReason.badCode =>
        "That code didn't work. Check it and try again.",
      ViewerEndReason.cannotConnect =>
        "Couldn't connect. Check your internet and try again.",
      ViewerEndReason.denied => 'They said no. Nothing was shared.',
      ViewerEndReason.hostEnded => 'They stopped sharing.',
      ViewerEndReason.connectionLost => 'The connection was lost.',
      null => 'The session ended.',
    };

/// The expert's screen: status while joining, then the remote video with the
/// drawing tools. The viewer can draw, freeze and bookmark. It cannot control
/// the other phone, and nothing on this screen can send such a command.
class ViewerScreen extends StatelessWidget {
  const ViewerScreen({super.key, required this.controller, required this.onClose});

  final ViewerController controller;
  final VoidCallback onClose;

  @override
  Widget build(BuildContext context) {
    return ListenableBuilder(
      listenable: controller,
      builder: (context, _) {
        switch (controller.state) {
          case ViewerUiState.idle:
          case ViewerUiState.joining:
            return _Status(
                title: 'Joining',
                message: 'Joining with ${controller.code ?? ''}...',
                onLeave: _leave);
          case ViewerUiState.connecting:
            return _Status(
                title: 'Connecting',
                message: 'Connecting to the camera...',
                onLeave: _leave);
          case ViewerUiState.waitingForHost:
            return _Status(
                title: 'Waiting',
                message: 'Waiting for them to say yes...',
                onLeave: _leave);
          case ViewerUiState.live:
            return _Live(controller: controller, onLeave: _leave);
          case ViewerUiState.ended:
            return PwPage(title: 'Session over', children: [
              PwNotice(viewerEndMessage(controller.endReason)),
              const SizedBox(height: PwSpace.n5),
              PwButton(label: 'Done', onPressed: onClose),
            ]);
        }
      },
    );
  }

  Future<void> _leave() async {
    await controller.leave();
  }
}

class _Status extends StatelessWidget {
  const _Status(
      {required this.title, required this.message, required this.onLeave});
  final String title;
  final String message;
  final Future<void> Function() onLeave;

  @override
  Widget build(BuildContext context) {
    return PwPage(title: title, children: [
      Semantics(liveRegion: true, child: PwNotice(message)),
      const SizedBox(height: PwSpace.n5),
      PwButton(label: 'Leave', primary: false, onPressed: onLeave),
    ]);
  }
}

class _Live extends StatefulWidget {
  const _Live({required this.controller, required this.onLeave});
  final ViewerController controller;
  final Future<void> Function() onLeave;

  @override
  State<_Live> createState() => _LiveState();
}

class _LiveState extends State<_Live> {
  final _label = TextEditingController();
  bool _confirmClear = false;

  ViewerController get c => widget.controller;

  @override
  void dispose() {
    _label.dispose();
    super.dispose();
  }

  AnnotationPoint _norm(Offset local, Size size) => AnnotationPoint(
        size.width <= 0 ? 0 : (local.dx / size.width).clamp(0.0, 1.0),
        size.height <= 0 ? 0 : (local.dy / size.height).clamp(0.0, 1.0),
      );

  @override
  Widget build(BuildContext context) {
    final video = c.video;
    final tool = c.composer.tool;
    final drawing = tool.draws && c.annotationsAvailable;
    final reason = c.annotationsDisabledReason;
    return Scaffold(
      backgroundColor: PwColorDark.screenBg,
      body: SafeArea(
        child: Column(
          children: [
            Expanded(
              child: Center(
                child: video == null
                    ? const Text('Waiting for video...',
                        style: TextStyle(
                            fontSize: PwFontSize.n3,
                            color: PwColorFixed.sessionText))
                    : AspectRatio(
                        aspectRatio: video.aspectRatio ?? 9 / 16,
                        child: LayoutBuilder(builder: (context, box) {
                          final size = box.biggest;
                          final inner = Stack(
                            fit: StackFit.expand,
                            children: [
                              video.build(context),
                              IgnorePointer(
                                child: AnnotationLayer(
                                  annotations: c.annotations,
                                  draft: c.composer.hasDraft
                                      ? c.composer.draftPoints
                                      : null,
                                  draftShape: tool.shape ?? 0,
                                  draftColor: c.composer.colorIndex,
                                ),
                              ),
                              if (drawing)
                                GestureDetector(
                                  behavior: HitTestBehavior.opaque,
                                  onPanStart: tool == ViewerTool.text
                                      ? null
                                      : (d) => c.strokeStart(
                                          _norm(d.localPosition, size)),
                                  onPanUpdate: tool == ViewerTool.text
                                      ? null
                                      : (d) => c.strokeUpdate(
                                          _norm(d.localPosition, size)),
                                  onPanEnd: tool == ViewerTool.text
                                      ? null
                                      : (_) => c.strokeEnd(),
                                  onTapUp: (d) => tool == ViewerTool.text
                                      ? c.placeText(_norm(d.localPosition, size))
                                      : null,
                                ),
                            ],
                          );
                          return InteractiveViewer(
                            panEnabled: !drawing,
                            scaleEnabled: !drawing,
                            maxScale: 5,
                            child: inner,
                          );
                        }),
                      ),
              ),
            ),
            Container(
              color: PwColorDark.toolbarBg,
              padding: const EdgeInsets.all(PwSpace.n2),
              child: Column(
                mainAxisSize: MainAxisSize.min,
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  if (reason != null)
                    Padding(
                      padding: const EdgeInsets.only(bottom: PwSpace.n2),
                      child: PwNotice(reason, warning: true),
                    ),
                  if (c.composer.textAnchor != null) _textRow(),
                  if (_confirmClear) _confirmRow(),
                  Wrap(
                    spacing: PwSpace.n2,
                    runSpacing: PwSpace.n2,
                    children: [
                      for (final t in ViewerTool.values)
                        PwToolButton(
                          dark: true,
                          label: t.label,
                          icon: _toolIcon(t),
                          selected: t == tool,
                          onPressed:
                              c.annotationsAvailable || t == ViewerTool.pan
                                  ? () => c.selectTool(t)
                                  : null,
                        ),
                    ],
                  ),
                  const SizedBox(height: PwSpace.n2),
                  Wrap(
                    spacing: PwSpace.n2,
                    runSpacing: PwSpace.n2,
                    children: [
                      for (var i = 0; i < annotationColors.length; i++)
                        _Swatch(
                          index: i,
                          selected: c.composer.colorIndex == i,
                          onTap: () => c.selectColor(i),
                        ),
                    ],
                  ),
                  const SizedBox(height: PwSpace.n2),
                  Wrap(
                    spacing: PwSpace.n2,
                    runSpacing: PwSpace.n2,
                    children: [
                      PwToolButton(
                        dark: true,
                        label: 'Undo',
                        icon: Icons.undo,
                        onPressed: c.canUndo ? c.undo : null,
                      ),
                      PwToolButton(
                        dark: true,
                        label: 'Clear all',
                        icon: Icons.delete_outline,
                        onPressed: c.annotations.isEmpty
                            ? null
                            : () => setState(() => _confirmClear = true),
                      ),
                      PwToolButton(
                        dark: true,
                        label: c.freeze.isFrozen ? 'Unfreeze' : 'Freeze',
                        icon: Icons.pause_circle,
                        selected: c.freeze.isFrozen,
                        onPressed: c.freezeAvailable ? c.toggleFreeze : null,
                      ),
                      PwToolButton(
                        dark: true,
                        label: 'Mark',
                        icon: Icons.bookmark_add,
                        onPressed: c.bookmarksAvailable
                            ? () {
                                c.addBookmark();
                              }
                            : null,
                      ),
                      PwToolButton(
                        dark: true,
                        label: 'Leave',
                        icon: Icons.logout,
                        onPressed: widget.onLeave,
                      ),
                    ],
                  ),
                  if (c.bookmarkJustAdded)
                    Semantics(
                      liveRegion: true,
                      child: Padding(
                        padding: const EdgeInsets.only(top: PwSpace.n2),
                        child: const Text('Bookmark added',
                            style: TextStyle(
                                fontSize: PwFontSize.n3,
                                color: PwColorDark.toolbarText)),
                      ),
                    ),
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }

  Widget _textRow() => Padding(
        padding: const EdgeInsets.only(bottom: PwSpace.n2),
        child: Row(
          children: [
            Expanded(
              child: TextField(
                controller: _label,
                autofocus: true,
                maxLength: maxAnnotationTextChars,
                style: const TextStyle(
                    fontSize: PwFontSize.n3, color: PwColorDark.textPrimary),
                decoration: const InputDecoration(
                  labelText: 'Text',
                  labelStyle: TextStyle(fontSize: PwFontSize.n3),
                  counterText: '',
                ),
              ),
            ),
            const SizedBox(width: PwSpace.n2),
            PwToolButton(
              dark: true,
              label: 'Done',
              icon: Icons.check,
              onPressed: () {
                c.commitText(_label.text);
                _label.clear();
              },
            ),
            const SizedBox(width: PwSpace.n2),
            PwToolButton(
              dark: true,
              label: 'Cancel',
              icon: Icons.close,
              onPressed: () {
                c.cancelText();
                _label.clear();
              },
            ),
          ],
        ),
      );

  Widget _confirmRow() => Padding(
        padding: const EdgeInsets.only(bottom: PwSpace.n2),
        child: Wrap(
          spacing: PwSpace.n2,
          runSpacing: PwSpace.n2,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [
            const Text('Clear all drawings?',
                style: TextStyle(
                    fontSize: PwFontSize.n3, color: PwColorDark.toolbarText)),
            PwToolButton(
              dark: true,
              label: 'Yes, clear all',
              icon: Icons.delete,
              onPressed: () {
                c.clearAll();
                setState(() => _confirmClear = false);
              },
            ),
            PwToolButton(
              dark: true,
              label: 'Keep them',
              icon: Icons.close,
              onPressed: () => setState(() => _confirmClear = false),
            ),
          ],
        ),
      );

  IconData _toolIcon(ViewerTool t) => switch (t) {
        ViewerTool.pan => Icons.pan_tool,
        ViewerTool.pen => Icons.edit,
        ViewerTool.arrow => Icons.arrow_right_alt,
        ViewerTool.box => Icons.crop_square,
        ViewerTool.oval => Icons.circle_outlined,
        ViewerTool.text => Icons.text_fields,
        ViewerTool.laser => Icons.highlight,
      };
}

class _Swatch extends StatelessWidget {
  const _Swatch(
      {required this.index, required this.selected, required this.onTap});
  final int index;
  final bool selected;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final name = annotationColorNames[index];
    return Semantics(
      button: true,
      selected: selected,
      label: name,
      excludeSemantics: true,
      onTap: onTap,
      child: GestureDetector(
        onTap: onTap,
        child: Container(
          width: PwSize.touchTargetMin,
          height: PwSize.touchTargetMin,
          alignment: Alignment.center,
          decoration: BoxDecoration(
            color: PwColorDark.toolbarSurface,
            borderRadius: BorderRadius.circular(PwRadius.md),
            border: Border.all(
                color: selected ? PwColorDark.toolbarFocus : PwColorDark.toolbarHover,
                width: selected ? 3 : 1),
          ),
          child: Container(
            width: 28,
            height: 28,
            decoration: BoxDecoration(
                color: annotationColors[index], shape: BoxShape.circle),
            child: selected
                ? const Icon(Icons.check, size: 18, color: Color(0xFF000000))
                : null,
          ),
        ),
      ),
    );
  }
}
