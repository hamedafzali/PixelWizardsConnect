/// The thin flutter_webrtc glue behind the [ports.dart] seams.
///
/// Nothing here decides anything: policy lives in the controllers, which are
/// tested against fakes. This file can only be exercised on a real device.
library;

import 'dart:async';
import 'dart:typed_data';

import 'package:flutter/widgets.dart';
import 'package:flutter_webrtc/flutter_webrtc.dart' as rtc;

import 'ports.dart';

/// The real [PeerFactory]. ICE servers come only from signaling (empty list
/// means host candidates only); nothing is hard-coded here.
Future<PeerPort> createFlutterWebRtcPeer(
    List<Map<String, Object?>> iceServers) async {
  final pc = await rtc.createPeerConnection(<String, dynamic>{
    'iceServers': iceServers,
    'sdpSemantics': 'unified-plan',
  });
  return _FlutterPeer(pc);
}

final class _Track implements LocalVideoTrack {
  _Track(this.track, this.stream);
  final rtc.MediaStreamTrack track;
  final rtc.MediaStream stream;
}

final class _FlutterChannel implements DataChannelPort {
  _FlutterChannel(this._dc) {
    _dc.onMessage = (m) {
      if (m.isBinary) _messages.add(m.binary);
    };
    _dc.onDataChannelState = (s) {
      if (s == rtc.RTCDataChannelState.RTCDataChannelOpen) {
        _open = true;
        if (!_opened.isClosed) _opened.add(null);
      } else if (s == rtc.RTCDataChannelState.RTCDataChannelClosed) {
        _open = false;
        if (!_closed.isClosed) _closed.add(null);
      }
    };
    if (_dc.state == rtc.RTCDataChannelState.RTCDataChannelOpen) {
      _open = true;
      scheduleMicrotask(() {
        if (!_opened.isClosed) _opened.add(null);
      });
    }
  }

  final rtc.RTCDataChannel _dc;
  bool _open = false;
  final _opened = StreamController<void>.broadcast();
  final _closed = StreamController<void>.broadcast();
  final _messages = StreamController<Uint8List>.broadcast();

  @override
  String get label => _dc.label ?? '';
  @override
  bool get isOpen => _open;
  @override
  Stream<void> get opened => _opened.stream;
  @override
  Stream<void> get closed => _closed.stream;
  @override
  Stream<Uint8List> get messages => _messages.stream;

  @override
  void send(Uint8List data) {
    // ignore: discarded_futures
    _dc.send(rtc.RTCDataChannelMessage.fromBinary(data));
  }

  @override
  void close() {
    _open = false;
    // ignore: discarded_futures
    _dc.close();
  }
}

final class _FlutterRemoteVideo implements RemoteVideo {
  _FlutterRemoteVideo(this._renderer) {
    _renderer.onResize = () {};
  }
  final rtc.RTCVideoRenderer _renderer;

  @override
  Widget build(BuildContext context) => rtc.RTCVideoView(
        _renderer,
        objectFit: rtc.RTCVideoViewObjectFit.RTCVideoViewObjectFitContain,
      );

  @override
  double? get aspectRatio {
    final h = _renderer.videoHeight;
    return h > 0 ? _renderer.videoWidth / h : null;
  }

  @override
  Future<void> dispose() async {
    _renderer.srcObject = null;
    await _renderer.dispose();
  }
}

final class _FlutterPeer implements PeerPort {
  _FlutterPeer(this._pc) {
    _pc.onIceCandidate = (c) {
      final text = c.candidate;
      if (text == null || text.isEmpty) return;
      _candidates.add(IceCandidateInit(text,
          sdpMid: c.sdpMid, sdpMLineIndex: c.sdpMLineIndex));
    };
    _pc.onIceGatheringState = (s) {
      if (s == rtc.RTCIceGatheringState.RTCIceGatheringStateComplete) {
        _gathered.add(null);
      }
    };
    _pc.onConnectionState = (s) => _state.add(switch (s) {
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateNew ||
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateConnecting =>
            PeerState.connecting,
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateConnected =>
            PeerState.connected,
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateDisconnected =>
            PeerState.disconnected,
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateFailed =>
            PeerState.failed,
          rtc.RTCPeerConnectionState.RTCPeerConnectionStateClosed =>
            PeerState.closed,
        });
    _pc.onDataChannel = (dc) => _incoming.add(_FlutterChannel(dc));
    _pc.onTrack = (e) async {
      if (e.track.kind != 'video') return;
      final renderer = rtc.RTCVideoRenderer();
      await renderer.initialize();
      renderer.srcObject = e.streams.isNotEmpty ? e.streams.first : null;
      _video.add(_FlutterRemoteVideo(renderer));
    };
  }

  final rtc.RTCPeerConnection _pc;
  rtc.RTCRtpTransceiver? _slot;
  bool _attached = false;

  final _candidates = StreamController<IceCandidateInit>.broadcast();
  final _gathered = StreamController<void>.broadcast();
  final _state = StreamController<PeerState>.broadcast();
  final _incoming = StreamController<DataChannelPort>.broadcast();
  final _video = StreamController<RemoteVideo>.broadcast();

  @override
  Stream<IceCandidateInit> get iceCandidates => _candidates.stream;
  @override
  Stream<void> get gatheringComplete => _gathered.stream;
  @override
  Stream<PeerState> get state => _state.stream;
  @override
  Stream<DataChannelPort> get incomingChannels => _incoming.stream;
  @override
  Stream<RemoteVideo> get remoteVideo => _video.stream;

  @override
  Future<DataChannelPort> createChannel(String label) async {
    final init = rtc.RTCDataChannelInit()
      ..ordered = true
      ..binaryType = 'binary';
    return _FlutterChannel(await _pc.createDataChannel(label, init));
  }

  @override
  Future<void> addVideoSlot({required bool send}) async {
    _slot = await _pc.addTransceiver(
      kind: rtc.RTCRtpMediaType.RTCRtpMediaTypeVideo,
      init: rtc.RTCRtpTransceiverInit(
        direction: send
            ? rtc.TransceiverDirection.SendOnly
            : rtc.TransceiverDirection.RecvOnly,
      ),
    );
  }

  @override
  Future<String> createOffer() async =>
      (await _pc.createOffer(<String, dynamic>{})).sdp ?? '';
  @override
  Future<String> createAnswer() async =>
      (await _pc.createAnswer(<String, dynamic>{})).sdp ?? '';

  @override
  Future<void> setLocalDescription(SdpKind kind, String sdp) =>
      _pc.setLocalDescription(rtc.RTCSessionDescription(sdp, kind.name));
  @override
  Future<void> setRemoteDescription(SdpKind kind, String sdp) =>
      _pc.setRemoteDescription(rtc.RTCSessionDescription(sdp, kind.name));

  @override
  Future<void> addCandidate(IceCandidateInit c) => _pc.addCandidate(
      rtc.RTCIceCandidate(c.candidate, c.sdpMid, c.sdpMLineIndex));

  @override
  Future<void> attachVideo(LocalVideoTrack track) async {
    final slot = _slot;
    if (slot == null || track is! _Track) return;
    await slot.sender.replaceTrack(track.track);
    _attached = true;
  }

  @override
  Future<void> detachVideo() async {
    _attached = false;
    final slot = _slot;
    if (slot == null) return;
    await slot.sender.replaceTrack(null);
  }

  @override
  bool get hasVideoAttached => _attached;

  @override
  Future<void> close() async {
    _attached = false;
    await _pc.close();
    await _pc.dispose();
    for (final c in [_candidates, _gathered, _state, _incoming, _video]) {
      unawaited(c.close());
    }
  }
}

/// The real camera: rear first, 720p at 30 fps, no audio.
final class FlutterCameraSource implements CameraSource {
  const FlutterCameraSource();

  static const _constraints = <String, dynamic>{
    'audio': false,
    'video': {
      'facingMode': 'environment',
      'width': {'ideal': 1280},
      'height': {'ideal': 720},
      'frameRate': {'ideal': 30},
    },
  };

  @override
  Future<bool> requestPermission() async {
    try {
      final s = await rtc.navigator.mediaDevices.getUserMedia(_constraints);
      for (final t in s.getTracks()) {
        await t.stop();
      }
      await s.dispose();
      return true;
    } on Object {
      return false;
    }
  }

  @override
  Future<CameraSession> start() async {
    final stream = await rtc.navigator.mediaDevices.getUserMedia(_constraints);
    final renderer = rtc.RTCVideoRenderer();
    await renderer.initialize();
    renderer.srcObject = stream;
    return _FlutterCameraSession(stream, renderer);
  }
}

final class _FlutterCameraSession implements CameraSession {
  _FlutterCameraSession(this._stream, this._renderer)
      : _track = _Track(_stream.getVideoTracks().first, _stream);

  final rtc.MediaStream _stream;
  final rtc.RTCVideoRenderer _renderer;
  final _Track _track;

  @override
  LocalVideoTrack get track => _track;

  @override
  Widget buildPreview(BuildContext context) => rtc.RTCVideoView(
        _renderer,
        objectFit: rtc.RTCVideoViewObjectFit.RTCVideoViewObjectFitContain,
      );

  @override
  double? get aspectRatio {
    final h = _renderer.videoHeight;
    return h > 0 ? _renderer.videoWidth / h : null;
  }

  @override
  Future<bool> hasTorch() async {
    try {
      return await _track.track.hasTorch();
    } on Object {
      return false;
    }
  }

  @override
  Future<void> setTorch({required bool on}) => _track.track.setTorch(on);

  @override
  Future<void> setZoom(double level) =>
      rtc.Helper.setZoom(_track.track, level);

  @override
  Future<bool> switchCamera() async {
    try {
      return await rtc.Helper.switchCamera(_track.track);
    } on Object {
      return false;
    }
  }

  @override
  Future<void> stop() async {
    _renderer.srcObject = null;
    for (final t in _stream.getTracks()) {
      await t.stop();
    }
    await _stream.dispose();
    await _renderer.dispose();
  }
}
