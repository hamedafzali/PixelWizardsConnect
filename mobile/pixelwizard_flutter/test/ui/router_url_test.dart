import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/ui/app.dart';

void main() {
  test('the default router URL targets the router /signal WebSocket route', () {
    // router-server/main.go serves the signaling socket only on /signal.
    final url = defaultRouterUrl();
    expect(url.scheme, 'wss');
    expect(url.path, '/signal');
    expect(url.host, endsWith('example.org'));
  });
}
