import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/app/annotation_composer.dart';
import 'package:pixelwizard_flutter/app/viewer_controller.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';

import '../support/fake_rtc.dart';

class VRig {
  VRig() {
    controller = ViewerController(
      signaling: fakeSignaling(sockets),
      peerFactory: (_) async => peer,
      ticks: () => 639000000000000000,
    );
  }

  final List<FakeSignalSocket> sockets = [];
  final FakePeer peer = FakePeer();
  late final ViewerController controller;
  final FakeChannel control = FakeChannel('control', open: false);

  FakeSignalSocket get socket => sockets.last;

  Future<void> toConnecting() async {
    await controller.join('k73-mq9');
    await settle();
    socket.deliver(const SignalJoined(rejoinToken: 'j'));
    await settle();
    socket.deliver(const SignalOffer(FakePeer.offerSdp));
    await settle(6);
  }

  Future<void> toHandshaken() async {
    await toConnecting();
    peer.emitChannel(FakeChannel('media-jpeg'));
    peer.emitChannel(control);
    await settle();
    control.open();
    await settle();
    control.deliver(NetworkMessage.of(
        MessageType.helloAck, HostSessionCore.localHello.encode()));
    await settle();
    control.deliver(NetworkMessage.of(MessageType.handshakeOk, Uint8List(0)));
    await settle();
  }

  Future<void> toLive() async {
    await toHandshaken();
    control.deliver(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    await settle();
  }
}

void main() {
  test('rejects a bad code locally; nothing is opened', () async {
    final r = VRig();
    await r.controller.join('K73MQ0');
    expect(r.controller.endReason, ViewerEndReason.badCode);
    expect(r.sockets, isEmpty);
  });

  test('normalises the code and joins', () async {
    final r = VRig();
    await r.controller.join(' k73-mq9 ');
    await settle();
    expect(r.controller.code, 'K73MQ9');
    expect(r.socket.sent.first, {'v': 1, 'type': 'join', 'code': 'K73MQ9'});
    expect(r.controller.state, ViewerUiState.joining);
  });

  test('answers the offer with an H.264-preferred answer', () async {
    final r = VRig();
    await r.toConnecting();
    expect(r.controller.state, ViewerUiState.connecting);
    expect(r.peer.log, containsAllInOrder(['setRemote:offer', 'createAnswer', 'setLocal:answer']));
    final answer = r.socket.sent.last['sdp']! as String;
    expect(r.socket.sent.last['type'], 'answer');
    expect(answer, contains('SAVPF 97 96'));
  });

  test('walks joining, connecting, waiting for the host, live', () async {
    final r = VRig();
    await r.toHandshaken();
    expect(r.controller.state, ViewerUiState.waitingForHost);
    // We sent Hello then the (empty) handshake, and nothing else.
    expect(r.control.sentTypes, [MessageType.hello, MessageType.handshake]);
    expect(r.controller.annotationsDisabledReason, 'Waiting for them to say yes');
    r.control.deliver(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    await settle();
    expect(r.controller.state, ViewerUiState.live);
    expect(r.controller.annotationsDisabledReason, isNull);
  });

  test('before the host says yes, drawing and freezing send nothing', () async {
    final r = VRig();
    await r.toHandshaken();
    final before = r.control.sentChunks.length;
    r.controller.selectTool(ViewerTool.pen);
    r.controller.strokeStart(const AnnotationPoint(0.1, 0.1));
    r.controller.strokeUpdate(const AnnotationPoint(0.5, 0.5));
    r.controller.strokeEnd();
    expect(r.controller.toggleFreeze(), ApplyResult.rejectedUnavailable);
    expect(r.controller.addBookmark(), ApplyResult.rejectedUnavailable);
    expect(r.control.sentChunks.length, before);
  });

  test('denied: the host hangs up after the handshake', () async {
    final r = VRig();
    await r.toHandshaken();
    r.control.remoteClose();
    await settle(6);
    expect(r.controller.endReason, ViewerEndReason.denied);
  });

  test('a pen stroke goes out as AnnotationOp through the control channel', () async {
    final r = VRig();
    await r.toLive();
    r.controller.selectTool(ViewerTool.pen);
    r.controller.selectColor(2);
    r.controller.strokeStart(const AnnotationPoint(0.1, 0.1));
    r.controller.strokeUpdate(const AnnotationPoint(0.3, 0.3));
    r.controller.strokeUpdate(const AnnotationPoint(0.6, 0.4));
    r.controller.strokeEnd();
    final m = r.control.sent.last;
    expect(m.type, MessageType.annotationOp);
    final op = AnnotationOpMessage.decode(m.data);
    expect(op.shape, AnnotationShape.stroke);
    expect(op.colorIndex, 2);
    expect(op.authorRole, CollabRole.viewer);
    expect(op.points, hasLength(3));
    expect(r.controller.annotations, hasLength(1));
    expect(r.controller.canUndo, isTrue);
  });

  test('arrow, box, oval and laser use the right shapes', () async {
    final r = VRig();
    await r.toLive();
    final seen = <int>[];
    for (final t in [ViewerTool.arrow, ViewerTool.box, ViewerTool.oval, ViewerTool.laser]) {
      r.controller.selectTool(t);
      r.controller.strokeStart(const AnnotationPoint(0.2, 0.2));
      r.controller.strokeUpdate(const AnnotationPoint(0.7, 0.6));
      r.controller.strokeEnd();
      seen.add(AnnotationOpMessage.decode(r.control.sent.last.data).shape);
    }
    expect(seen, [
      AnnotationShape.arrow,
      AnnotationShape.rectangle,
      AnnotationShape.ellipse,
      AnnotationShape.laser,
    ]);
  });

  test('Pan never draws or sends', () async {
    final r = VRig();
    await r.toLive();
    final before = r.control.sentChunks.length;
    r.controller.selectTool(ViewerTool.pan);
    r.controller.strokeStart(const AnnotationPoint(0.2, 0.2));
    r.controller.strokeUpdate(const AnnotationPoint(0.7, 0.6));
    r.controller.strokeEnd();
    expect(r.control.sentChunks.length, before);
  });

  test('text: tap places the anchor, Done commits, 120 chars max', () async {
    final r = VRig();
    await r.toLive();
    r.controller.selectTool(ViewerTool.text);
    r.controller.placeText(const AnnotationPoint(0.5, 0.5));
    expect(r.controller.composer.textAnchor, isNotNull);
    r.controller.commitText('x' * 200);
    final op = AnnotationOpMessage.decode(r.control.sent.last.data);
    expect(op.shape, AnnotationShape.text);
    expect(op.text.length, 120);
    expect(op.points, hasLength(1));
  });

  test('empty text and a cancelled text send nothing', () async {
    final r = VRig();
    await r.toLive();
    final before = r.control.sentChunks.length;
    r.controller.selectTool(ViewerTool.text);
    r.controller.placeText(const AnnotationPoint(0.5, 0.5));
    r.controller.commitText('   ');
    r.controller.placeText(const AnnotationPoint(0.5, 0.5));
    r.controller.cancelText();
    expect(r.control.sentChunks.length, before);
  });

  test('undo removes only my last mark; clear all clears', () async {
    final r = VRig();
    await r.toLive();
    r.controller.selectTool(ViewerTool.box);
    for (var i = 0; i < 2; i++) {
      r.controller.strokeStart(const AnnotationPoint(0.1, 0.1));
      r.controller.strokeUpdate(const AnnotationPoint(0.4, 0.4));
      r.controller.strokeEnd();
    }
    expect(r.controller.annotations, hasLength(2));
    r.controller.undo();
    expect(r.controller.annotations, hasLength(1));
    expect(AnnotationOpMessage.decode(r.control.sent.last.data).op, AnnotationOpKind.remove);
    r.controller.clearAll();
    expect(r.controller.annotations, isEmpty);
    expect(AnnotationOpMessage.decode(r.control.sent.last.data).op, AnnotationOpKind.clearAll);
  });

  test('freeze and bookmark use FreezeFrame 91 and TimelineMarker 101', () async {
    final r = VRig();
    await r.toLive();
    expect(r.controller.toggleFreeze(), ApplyResult.applied);
    expect(r.control.sent.last.type, MessageType.freezeFrame);
    expect(r.controller.freeze.isFrozen, isTrue);
    expect(r.controller.addBookmark('issue seen'), ApplyResult.applied);
    final last = r.control.sent.last;
    expect(last.type, MessageType.timelineMarker);
    expect(TimelineMarkerMessage.decode(last.data).text, 'issue seen');
  });

  test('NEVER sends input types 20-26, whatever the gestures', () async {
    final r = VRig();
    await r.toLive();
    for (final t in ViewerTool.values) {
      r.controller.selectTool(t);
      r.controller.strokeStart(const AnnotationPoint(0.1, 0.1));
      r.controller.strokeUpdate(const AnnotationPoint(0.9, 0.9));
      r.controller.strokeEnd();
      r.controller.placeText(const AnnotationPoint(0.1, 0.1));
      r.controller.commitText('hi');
    }
    r.controller.toggleFreeze();
    r.controller.addBookmark();
    r.controller.undo();
    r.controller.clearAll();
    final typeBytes = [for (final m in r.control.sent) m.typeValue];
    expect(typeBytes.where(isInputTypeValue), isEmpty);
    expect(typeBytes.toSet().difference({
      MessageType.hello.value,
      MessageType.handshake.value,
      MessageType.annotationOp.value,
      MessageType.freezeFrame.value,
      MessageType.timelineMarker.value,
    }), isEmpty);
  });

  test('the host ending or the peer failing ends the session', () async {
    final r = VRig();
    await r.toLive();
    r.control.remoteClose();
    await settle(6);
    expect(r.controller.endReason, ViewerEndReason.hostEnded);
    expect(r.peer.closed, isTrue);
    expect(r.socket.sentTypes.last, 'bye');
  });

  test('Leave works at any point', () async {
    final r = VRig();
    await r.toConnecting();
    await r.controller.leave();
    expect(r.controller.endReason, ViewerEndReason.left);
    expect(r.peer.closed, isTrue);
  });

  test('an unknown code from the router is a bad code', () async {
    final r = VRig();
    await r.controller.join('K73MQ9');
    await settle();
    r.socket.deliver(const SignalError(code: SignalErrorCode.codeUnknown));
    await settle(4);
    expect(r.controller.endReason, ViewerEndReason.badCode);
  });

  test('the remote video is exposed when a track arrives', () async {
    final r = VRig();
    await r.toConnecting();
    r.peer.emitVideo(FakeRemoteVideo());
    await settle();
    expect(r.controller.video, isNotNull);
  });
}
