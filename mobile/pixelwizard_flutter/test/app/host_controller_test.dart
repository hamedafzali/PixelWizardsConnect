import 'dart:typed_data';

import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/app/host_controller.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';
import 'package:pixelwizard_flutter/webrtc/webrtc.dart';

import '../session/fakes.dart' show helloMsg, empty;
import '../support/fake_rtc.dart';

NetworkMessage _handshake() =>
    NetworkMessage.of(MessageType.handshake, Uint8List(0));

class Rig {
  Rig({Duration consent = const Duration(seconds: 60)}) {
    controller = HostController(
      signaling: fakeSignaling(sockets),
      peerFactory: (servers) async {
        iceServers = servers;
        return peer;
      },
      camera: camera,
      consentTimeout: consent,
    );
  }

  final List<FakeSignalSocket> sockets = [];
  final FakePeer peer = FakePeer();
  final FakeCamera camera = FakeCamera();
  late final HostController controller;
  List<Map<String, Object?>>? iceServers;

  FakeSignalSocket get socket => sockets.last;
  FakeChannel get control => peer.channels['control']!;

  Future<void> toWaiting() async {
    await controller.start();
    await settle();
    socket.deliver(const SignalRegistered(code: 'K73MQ9', resumeToken: 'r'));
    await settle();
  }

  Future<void> toConnecting() async {
    await toWaiting();
    socket.deliver(const SignalPeerJoined(rejoinToken: 'j'));
    await settle(6);
  }

  /// Viewer says Hello and Handshake; the host reaches the consent step.
  Future<void> toConsent() async {
    await toConnecting();
    control.open();
    await settle();
    control.deliver(helloMsg());
    await settle();
    control.deliver(_handshake());
    await settle();
  }

  Future<void> toSharing() async {
    await toConsent();
    controller.answerConsent(true);
    await settle(6);
  }
}

void main() {
  test('camera permission is asked first; blocked means no signaling at all', () async {
    final r = Rig();
    r.camera.allow = false;
    await r.controller.start();
    expect(r.controller.state, HostUiState.cameraBlocked);
    expect(r.sockets, isEmpty);
    expect(r.camera.running, 0);
  });

  test('registers and shows the code, then offers with both channels', () async {
    final r = Rig();
    await r.toConnecting();
    expect(r.controller.code, 'K73MQ9');
    expect(r.socket.sentTypes, ['register', 'offer']);
    final log = r.peer.log;
    expect(log.indexOf('createChannel:control'), lessThan(log.indexOf('createChannel:media-jpeg')));
    expect(log.indexOf('createChannel:media-jpeg'), lessThan(log.indexOf('createOffer')));
    expect(r.peer.slotSend, isTrue);
    // The offer that left is the H.264-preferred one.
    final offer = r.socket.sent.last['sdp']! as String;
    expect(offer, contains('SAVPF 97 96'));
    expect(r.peer.localSdp, offer);
  });

  test('ICE servers come only from signaling, none hard-coded', () async {
    final r = Rig();
    await r.toConnecting();
    expect(r.iceServers, isEmpty);

    final r2 = Rig();
    await r2.toWaiting();
    r2.socket.deliver(const SignalPeerJoined(
        turn: TurnCredentials(
            urls: ['turn:turn.example.org:3478?transport=udp'],
            username: 'u',
            credential: 'c'),
        rejoinToken: 'j'));
    await settle(6);
    expect(r2.iceServers!.single['urls'], ['turn:turn.example.org:3478?transport=udp']);
  });

  test('candidates trickle both ways; early remote ones wait for the answer', () async {
    final r = Rig();
    await r.toConnecting();
    r.peer.emitCandidate('candidate:1 1 udp 1 203.0.113.5 5000 typ host');
    r.peer.emitGathered();
    await settle();
    expect(r.socket.sentTypes.sublist(2), ['candidate', 'end-of-candidates']);

    r.socket.deliver(const SignalCandidate(candidate: 'c1', sdpMid: '0', sdpMLineIndex: 0));
    await settle();
    expect(r.peer.addedCandidates, isEmpty);
    r.socket.deliver(const SignalAnswer('answer-sdp'));
    await settle(4);
    expect(r.peer.remoteSdp, 'answer-sdp');
    expect(r.peer.addedCandidates.single.candidate, 'c1');
  });

  test('NO media before approval: no camera, no track, through consent', () async {
    final r = Rig();
    await r.toConsent();
    expect(r.controller.state, HostUiState.awaitingConsent);
    expect(r.camera.sessions, isEmpty);
    expect(r.peer.attachCalls, 0);
    expect(r.peer.hasVideoAttached, isFalse);
    expect(r.controller.core!.mayStreamMedia, isFalse);
    // Nothing but the handshake replies went to the viewer.
    expect(r.control.sentTypes, [MessageType.helloAck, MessageType.handshakeOk]);
  });

  test('approve is only an explicit answer; then the track is attached', () async {
    final r = Rig();
    await r.toConsent();
    r.controller.answerConsent(null); // dismissed is Deny
    await settle(6);
    expect(r.controller.endReason, HostEndReason.denied);
    expect(r.peer.attachCalls, 0);
    expect(r.camera.sessions, isEmpty);
  });

  test('Deny hangs up and releases everything', () async {
    final r = Rig();
    await r.toConsent();
    r.controller.answerConsent(false);
    await settle(6);
    expect(r.controller.state, HostUiState.ended);
    expect(r.controller.endReason, HostEndReason.denied);
    expect(r.peer.attachCalls, 0);
    expect(r.control.closedByUs, isTrue);
    expect(r.peer.closed, isTrue);
    expect(r.socket.sentTypes.last, 'bye');
  });

  test('an unanswered consent times out as Deny and shares nothing', () async {
    final r = Rig(consent: const Duration(milliseconds: 20));
    await r.toConsent();
    await Future<void>.delayed(const Duration(milliseconds: 60));
    await settle(6);
    expect(r.controller.endReason, HostEndReason.timedOut);
    expect(r.peer.attachCalls, 0);
    expect(r.camera.sessions, isEmpty);
    // A late tap cannot approve.
    r.controller.answerConsent(true);
    expect(r.controller.core!.mayStreamMedia, isFalse);
  });

  test('the production consent timeout is 60 s', () {
    expect(hostConsentTimeout, const Duration(seconds: 60));
    final r = Rig();
    expect(r.controller.consentTimeout, const Duration(seconds: 60));
  });

  test('approval attaches the camera track once and tells the viewer', () async {
    final r = Rig();
    await r.toSharing();
    expect(r.controller.state, HostUiState.sharing);
    expect(r.controller.showBadge, isTrue);
    expect(r.camera.sessions, hasLength(1));
    expect(r.peer.attachCalls, 1);
    expect(r.peer.attached, same(r.camera.sessions.single.track));
    expect(r.control.sentTypes.last, MessageType.ping);
  });

  test('Stop sharing detaches, stops the camera, closes and says bye', () async {
    final r = Rig();
    await r.toSharing();
    final session = r.camera.sessions.single;
    await r.controller.stop();
    expect(r.controller.endReason, HostEndReason.stopped);
    expect(r.peer.hasVideoAttached, isFalse);
    expect(session.stopped, isTrue);
    expect(r.camera.running, 0);
    expect(r.control.closedByUs, isTrue);
    expect(r.peer.closed, isTrue);
    expect(r.controller.core!.mayStreamMedia, isFalse);
    expect(r.socket.sentTypes.last, 'bye');
  });

  test('Cancel while waiting works and nothing was opened', () async {
    final r = Rig();
    await r.toWaiting();
    await r.controller.stop();
    expect(r.controller.state, HostUiState.ended);
    expect(r.camera.sessions, isEmpty);
    expect(r.socket.sentTypes.last, 'bye');
  });

  test('link loss removes the track at once', () async {
    final r = Rig();
    await r.toSharing();
    r.control.remoteClose();
    await settle(6);
    expect(r.peer.hasVideoAttached, isFalse);
    expect(r.camera.running, 0);
    expect(r.controller.endReason, HostEndReason.connectionLost);
  });

  test('a failed peer connection removes the track', () async {
    final r = Rig();
    await r.toSharing();
    r.peer.emitState(PeerState.failed);
    await settle(6);
    expect(r.peer.hasVideoAttached, isFalse);
    expect(r.camera.running, 0);
    expect(r.controller.state, HostUiState.ended);
  });

  test('the helper leaving ends sharing', () async {
    final r = Rig();
    await r.toSharing();
    r.socket.deliver(const SignalPeerLeft());
    await settle(6);
    expect(r.controller.endReason, HostEndReason.helperLeft);
    expect(r.peer.hasVideoAttached, isFalse);
  });

  test('going to the background pauses; nothing resumes by itself', () async {
    final r = Rig();
    await r.toSharing();
    r.controller.onLifecycle(AppLifecycleState.inactive);
    await settle(6);
    expect(r.controller.state, HostUiState.paused);
    expect(r.controller.showBadge, isTrue);
    expect(r.peer.hasVideoAttached, isFalse);
    expect(r.camera.running, 0);

    r.controller.onLifecycle(AppLifecycleState.resumed);
    await settle(6);
    expect(r.controller.state, HostUiState.paused);
    expect(r.peer.hasVideoAttached, isFalse);

    await r.controller.resumeSharing();
    await settle(6);
    expect(r.controller.state, HostUiState.sharing);
    expect(r.peer.hasVideoAttached, isTrue);
    expect(r.camera.sessions, hasLength(2));
  });

  test('background before approval changes nothing and attaches nothing', () async {
    final r = Rig();
    await r.toConsent();
    r.controller.onLifecycle(AppLifecycleState.paused);
    await settle(6);
    expect(r.controller.state, HostUiState.awaitingConsent);
    expect(r.peer.attachCalls, 0);
  });

  test('torch, zoom and switch drive the camera session', () async {
    final r = Rig();
    await r.toSharing();
    expect(r.controller.torchAvailable, isTrue);
    await r.controller.toggleTorch();
    await r.controller.setZoom(2);
    await r.controller.switchCamera();
    final s = r.camera.sessions.single;
    expect(s.zoom, 2);
    expect(s.switches, 1);
    // Switching resets the torch.
    expect(r.controller.torchOn, isFalse);
    await r.controller.toggleTorch();
    expect(s.torch, isTrue);
  });

  test('no torch on the device: the toggle is a no-op', () async {
    final r = Rig();
    r.camera.hasTorchDevice = false;
    await r.toSharing();
    expect(r.controller.torchAvailable, isFalse);
    await r.controller.toggleTorch();
    expect(r.camera.sessions.single.torch, isFalse);
  });

  test('freeze goes out as FreezeFrame 91 through CollabSession', () async {
    final r = Rig();
    await r.toSharing();
    expect(r.controller.toggleFreeze(), ApplyResult.applied);
    expect(r.control.sentTypes.last, MessageType.freezeFrame);
    expect(r.controller.freeze.isFrozen, isTrue);
    r.controller.toggleFreeze();
    expect(r.controller.freeze.isFrozen, isFalse);
  });

  test('freeze before approval is refused and sends nothing', () async {
    final r = Rig();
    await r.toConsent();
    expect(r.controller.toggleFreeze(), ApplyResult.rejectedUnavailable);
    expect(r.control.sentTypes, isNot(contains(MessageType.freezeFrame)));
  });

  test('input messages from the viewer are never processed', () async {
    final r = Rig();
    await r.toSharing();
    r.control.deliver(empty(MessageType.mouseMove));
    r.control.deliver(empty(MessageType.keyPress));
    await settle();
    expect(r.controller.state, HostUiState.sharing);
    expect(r.control.sentTypes.where((t) => t != null && t.isInput), isEmpty);
  });

  test('a protocol violation from the viewer ends the session, media off', () async {
    final r = Rig();
    await r.toSharing();
    r.control.deliverRaw(Uint8List.fromList([9, 9]));
    await settle(6);
    expect(r.controller.state, HostUiState.ended);
    expect(r.peer.hasVideoAttached, isFalse);
  });
}
