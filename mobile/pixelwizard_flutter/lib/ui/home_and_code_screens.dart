import 'package:flutter/services.dart';
import 'package:material_ui/material_ui.dart';

import '../signaling/session_code.dart';
import '../theme/tokens.g.dart';
import 'pw_widgets.dart';

/// Home: the two things this app does.
class HomeScreen extends StatelessWidget {
  const HomeScreen({super.key, required this.onShare, required this.onJoin});

  final VoidCallback onShare;
  final VoidCallback onJoin;

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    return PwPage(
      title: 'PixelWizard Connect',
      children: [
        Text(
            'Show a helper what you see, or help someone who is showing you. '
            'Nothing is shared until the person who owns the camera says yes.',
            style: TextStyle(fontSize: PwFontSize.n3, color: c.textSecondary)),
        const SizedBox(height: PwSpace.n6),
        PwButton(
            label: 'Share my camera',
            icon: Icons.videocam,
            onPressed: onShare),
        const SizedBox(height: PwSpace.n4),
        PwButton(
            label: 'Help someone',
            icon: Icons.support_agent,
            primary: false,
            onPressed: onJoin),
      ],
    );
  }
}

/// Upper-cases as you type and drops spaces and dashes.
class CodeInputFormatter extends TextInputFormatter {
  const CodeInputFormatter();

  @override
  TextEditingValue formatEditUpdate(
      TextEditingValue oldValue, TextEditingValue newValue) {
    final cleaned = newValue.text
        .toUpperCase()
        .replaceAll(RegExp(r'[\s\-]'), '');
    final text =
        cleaned.length > codeLength ? cleaned.substring(0, codeLength) : cleaned;
    return TextEditingValue(
      text: text,
      selection: TextSelection.collapsed(offset: text.length),
    );
  }
}

/// Code entry for the expert. Validates locally; only a well-formed code leaves
/// this screen.
class CodeEntryScreen extends StatefulWidget {
  const CodeEntryScreen({
    super.key,
    required this.onJoin,
    required this.onBack,
    this.problem,
  });

  /// Called with a normalised, valid code.
  final void Function(String code) onJoin;
  final VoidCallback onBack;

  /// A message from a previous attempt (e.g. the router did not know the code).
  final String? problem;

  @override
  State<CodeEntryScreen> createState() => _CodeEntryScreenState();
}

class _CodeEntryScreenState extends State<CodeEntryScreen> {
  final _text = TextEditingController();
  String? _error;

  static const _badCode = "That isn't a code. Codes have 6 letters and numbers.";

  @override
  void dispose() {
    _text.dispose();
    super.dispose();
  }

  void _submit() {
    final code = normalizeCode(_text.text);
    if (!isValidCode(code)) {
      setState(() => _error = _badCode);
      return;
    }
    setState(() => _error = null);
    widget.onJoin(code);
  }

  Future<void> _paste() async {
    final data = await Clipboard.getData(Clipboard.kTextPlain);
    final raw = data?.text;
    if (raw == null) return;
    final v = const CodeInputFormatter().formatEditUpdate(
        TextEditingValue.empty, TextEditingValue(text: raw));
    setState(() {
      _text.value = v;
      _error = null;
    });
  }

  @override
  Widget build(BuildContext context) {
    final c = PwColors.of(context);
    final error = _error ?? widget.problem;
    return PwPage(
      title: 'Enter the code',
      children: [
        Text('Ask the person for their 6-character code.',
            style: TextStyle(fontSize: PwFontSize.n3, color: c.textSecondary)),
        const SizedBox(height: PwSpace.n4),
        TextField(
          controller: _text,
          autofocus: true,
          autocorrect: false,
          enableSuggestions: false,
          textCapitalization: TextCapitalization.characters,
          textInputAction: TextInputAction.go,
          keyboardType: TextInputType.visiblePassword,
          inputFormatters: const [CodeInputFormatter()],
          onSubmitted: (_) => _submit(),
          onChanged: (_) {
            if (_error != null) setState(() => _error = null);
          },
          textAlign: TextAlign.center,
          style: TextStyle(
              fontSize: PwFontSize.n6,
              fontWeight: FontWeight.w800,
              letterSpacing: 6,
              color: c.text),
          decoration: InputDecoration(
            labelText: 'Code',
            labelStyle: const TextStyle(fontSize: PwFontSize.n3),
            filled: true,
            fillColor: c.surface,
            contentPadding: const EdgeInsets.symmetric(
                vertical: PwSpace.n4, horizontal: PwSpace.n4),
            border: OutlineInputBorder(
                borderRadius: BorderRadius.circular(PwRadius.md),
                borderSide: BorderSide(color: c.border, width: 2)),
            enabledBorder: OutlineInputBorder(
                borderRadius: BorderRadius.circular(PwRadius.md),
                borderSide: BorderSide(color: c.border, width: 2)),
          ),
        ),
        const SizedBox(height: PwSpace.n2),
        Text('Codes never contain 0, O, 1 or I.',
            style: TextStyle(fontSize: PwFontSize.n3, color: c.textSecondary)),
        if (error != null) ...[
          const SizedBox(height: PwSpace.n3),
          Semantics(
            liveRegion: true,
            child: PwNotice(error, warning: true),
          ),
        ],
        const SizedBox(height: PwSpace.n5),
        PwButton(label: 'Join', icon: Icons.login, onPressed: _submit),
        const SizedBox(height: PwSpace.n3),
        PwButton(
            label: 'Paste code',
            icon: Icons.paste,
            primary: false,
            onPressed: _paste),
        const SizedBox(height: PwSpace.n3),
        PwButton(label: 'Back', primary: false, onPressed: widget.onBack),
      ],
    );
  }
}
