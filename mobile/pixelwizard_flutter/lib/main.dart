import 'package:flutter/widgets.dart';

import 'signaling/web_socket_adapter.dart';
import 'ui/app.dart';
import 'webrtc/flutter_webrtc_ports.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  runApp(PixelWizardApp(
    deps: AppDeps(
      routerUrl: Uri.parse(routerUrlFromEnvironment),
      connector: connectWebSocket,
      peerFactory: createFlutterWebRtcPeer,
      camera: const FlutterCameraSource(),
    ),
  ));
}
