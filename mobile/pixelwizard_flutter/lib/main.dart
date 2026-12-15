import 'package:material_ui/material_ui.dart';

import 'theme/app_theme.dart';

void main() {
  runApp(const PixelWizardApp());
}

/// Placeholder shell. Real screens, WebRTC and signalling wiring come later;
/// this phase only provides the pure-Dart protocol, signalling and session cores.
class PixelWizardApp extends StatelessWidget {
  const PixelWizardApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'PixelWizard Connect',
      theme: buildAppTheme(Brightness.light),
      darkTheme: buildAppTheme(Brightness.dark),
      home: const Scaffold(body: Center(child: Text('PixelWizard Connect'))),
    );
  }
}
