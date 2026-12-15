import 'package:material_ui/material_ui.dart';

import '../app/host_controller.dart';
import '../app/viewer_controller.dart';
import '../signaling/signaling.dart';
import '../theme/app_theme.dart';
import '../webrtc/webrtc.dart';
import 'home_and_code_screens.dart';
import 'host_screens.dart';
import 'viewer_screen.dart';

/// Everything the app needs from the outside world. Tests pass fakes.
class AppDeps {
  const AppDeps({
    required this.routerUrl,
    required this.connector,
    required this.peerFactory,
    required this.camera,
  });

  final Uri routerUrl;
  final SignalSocketConnector connector;
  final PeerFactory peerFactory;
  final CameraSource camera;

  SignalingClient newSignaling() =>
      SignalingClient(url: routerUrl, connector: connector);
}

enum _Screen { home, host, codeEntry, viewer }

/// The app shell: Home, the host flow and the expert flow.
class PixelWizardApp extends StatelessWidget {
  const PixelWizardApp({super.key, required this.deps});

  final AppDeps deps;

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'PixelWizard Connect',
      theme: buildAppTheme(Brightness.light),
      darkTheme: buildAppTheme(Brightness.dark),
      home: AppRoot(deps: deps),
    );
  }
}

class AppRoot extends StatefulWidget {
  const AppRoot({super.key, required this.deps});
  final AppDeps deps;

  @override
  State<AppRoot> createState() => _AppRootState();
}

class _AppRootState extends State<AppRoot> {
  _Screen _screen = _Screen.home;
  HostController? _host;
  ViewerController? _viewer;
  String? _problem;
  late final AppLifecycleListener _lifecycle;

  @override
  void initState() {
    super.initState();
    // Backgrounding pauses sharing and turns the camera off (DESIGN-SYSTEM 6c.4).
    _lifecycle = AppLifecycleListener(
      onStateChange: (s) => _host?.onLifecycle(s),
    );
  }

  @override
  void dispose() {
    _lifecycle.dispose();
    _host?.dispose();
    _viewer?.dispose();
    super.dispose();
  }

  void _startHost() {
    final host = HostController(
      signaling: widget.deps.newSignaling(),
      peerFactory: widget.deps.peerFactory,
      camera: widget.deps.camera,
    );
    setState(() {
      _host = host;
      _screen = _Screen.host;
    });
    host.start();
  }

  void _startViewer(String code) {
    final viewer = ViewerController(
      signaling: widget.deps.newSignaling(),
      peerFactory: widget.deps.peerFactory,
    );
    viewer.addListener(() {
      if (viewer.endReason == ViewerEndReason.badCode && mounted) {
        setState(() {
          _problem = viewerEndMessage(ViewerEndReason.badCode);
          _screen = _Screen.codeEntry;
        });
      }
    });
    setState(() {
      _viewer = viewer;
      _screen = _Screen.viewer;
    });
    viewer.join(code);
  }

  Future<void> _home() async {
    final host = _host;
    final viewer = _viewer;
    _host = null;
    _viewer = null;
    setState(() {
      _problem = null;
      _screen = _Screen.home;
    });
    // Make sure nothing is left running, then free the controllers.
    if (host != null && !host.isEnded) await host.stop();
    if (viewer != null && !viewer.isEnded) await viewer.leave();
    host?.dispose();
    viewer?.dispose();
  }

  @override
  Widget build(BuildContext context) {
    switch (_screen) {
      case _Screen.home:
        return HomeScreen(
          onShare: _startHost,
          onJoin: () => setState(() => _screen = _Screen.codeEntry),
        );
      case _Screen.host:
        return HostScreen(controller: _host!, onClose: _home);
      case _Screen.codeEntry:
        return CodeEntryScreen(
          problem: _problem,
          onJoin: _startViewer,
          onBack: _home,
        );
      case _Screen.viewer:
        return ViewerScreen(controller: _viewer!, onClose: _home);
    }
  }
}

/// Router address for release builds comes from `--dart-define`; the default is
/// a documentation-only placeholder so nothing real is baked into the source.
const String routerUrlFromEnvironment =
    String.fromEnvironment('PW_ROUTER_URL', defaultValue: 'wss://router.example.org/signal');

@visibleForTesting
Uri defaultRouterUrl() => Uri.parse(routerUrlFromEnvironment);
