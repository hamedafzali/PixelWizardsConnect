import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pixelwizard_flutter/app/host_controller.dart';
import 'package:pixelwizard_flutter/app/viewer_controller.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';
import 'package:pixelwizard_flutter/theme/app_theme.dart';

import '../session/fakes.dart' show helloMsg;
import '../support/fake_rtc.dart';

/// Wraps a screen in the real theme.
Widget themed(Widget child, {Brightness brightness = Brightness.light}) =>
    MaterialApp(theme: buildAppTheme(brightness), home: child);

/// A host controller on fakes, driven with real async inside [tester].
class HostUiRig {
  HostUiRig(this.tester, {Duration consent = const Duration(seconds: 60)}) {
    controller = HostController(
      signaling: fakeSignaling(sockets),
      peerFactory: (_) async => peer,
      camera: camera,
      consentTimeout: consent,
    );
  }

  final WidgetTester tester;
  final List<FakeSignalSocket> sockets = [];
  final FakePeer peer = FakePeer();
  final FakeCamera camera = FakeCamera();
  late final HostController controller;

  FakeChannel get control => peer.channels['control']!;
  FakeSignalSocket get socket => sockets.last;

  Future<void> _run(Future<void> Function() f) async {
    await tester.runAsync(f);
  }

  Future<void> toWaiting() => _run(() async {
        await controller.start();
        await settle();
        socket.deliver(const SignalRegistered(code: 'K73MQ9', resumeToken: 'r'));
        await settle();
      });

  Future<void> toConsent() async {
    await toWaiting();
    await _run(() async {
      socket.deliver(const SignalPeerJoined(rejoinToken: 'j'));
      await settle(6);
      control.open();
      await settle();
      control.deliver(helloMsg());
      await settle();
      control.deliver(NetworkMessage.of(MessageType.handshake, Uint8List(0)));
      await settle();
    });
  }

  Future<void> toSharing() async {
    await toConsent();
    controller.answerConsent(true);
    await _run(() => settle(6));
  }

  Future<void> settleAsync() => _run(() => settle(6));
}

/// A viewer controller on fakes.
class ViewerUiRig {
  ViewerUiRig(this.tester) {
    controller = ViewerController(
      signaling: fakeSignaling(sockets),
      peerFactory: (_) async => peer,
      ticks: () => 639000000000000000,
    );
  }

  final WidgetTester tester;
  final List<FakeSignalSocket> sockets = [];
  final FakePeer peer = FakePeer();
  final FakeChannel control = FakeChannel('control', open: false);
  late final ViewerController controller;

  Future<void> toLive() async {
    await tester.runAsync(() async {
      await controller.join('K73MQ9');
      await settle();
      sockets.last.deliver(const SignalJoined(rejoinToken: 'j'));
      await settle();
      sockets.last.deliver(const SignalOffer(FakePeer.offerSdp));
      await settle(6);
      peer.emitVideo(FakeRemoteVideo());
      peer.emitChannel(control);
      await settle();
      control.open();
      await settle();
      control.deliver(NetworkMessage.of(
          MessageType.helloAck, HostSessionCore.localHello.encode()));
      await settle();
      control.deliver(NetworkMessage.of(MessageType.handshakeOk, Uint8List(0)));
      await settle();
      control.deliver(NetworkMessage.of(MessageType.ping, Uint8List(0)));
      await settle();
    });
  }
}
