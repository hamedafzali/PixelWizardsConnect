import 'dart:async';
import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter/widgets.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';
import 'package:pixelwizard_flutter/webrtc/webrtc.dart';

/// A data channel whose far end is the test.
class FakeChannel implements DataChannelPort {
  FakeChannel(this.label, {bool open = true}) : isOpen = open;

  @override
  final String label;
  @override
  bool isOpen;

  final StreamController<void> _opened = StreamController<void>.broadcast();
  final StreamController<void> _closed = StreamController<void>.broadcast();
  final StreamController<Uint8List> _in = StreamController<Uint8List>.broadcast();

  /// Raw chunks the code under test sent.
  final List<Uint8List> sentChunks = [];
  bool closedByUs = false;

  @override
  Stream<void> get opened => _opened.stream;
  @override
  Stream<void> get closed => _closed.stream;
  @override
  Stream<Uint8List> get messages => _in.stream;

  @override
  void send(Uint8List data) => sentChunks.add(data);

  @override
  void close() {
    closedByUs = true;
    isOpen = false;
    _closed.add(null);
  }

  void open() {
    isOpen = true;
    _opened.add(null);
  }

  /// Delivers one logical message from the far end, chunked like the real thing.
  void deliver(NetworkMessage m) {
    for (final c in chunkMessage(m.encode())) {
      _in.add(c);
    }
  }

  void deliverRaw(Uint8List chunk) => _in.add(chunk);

  void remoteClose() {
    isOpen = false;
    _closed.add(null);
  }

  /// Everything the code under test sent, reassembled and decoded.
  List<NetworkMessage> get sent {
    final r = ChunkReassembler();
    final out = <NetworkMessage>[];
    for (final c in sentChunks) {
      final f = r.add(c);
      if (f != null) out.add(NetworkMessage.decode(f));
    }
    return out;
  }

  List<MessageType?> get sentTypes => [for (final m in sent) m.type];
}

class FakeLocalTrack implements LocalVideoTrack {}

class FakeCameraSession implements CameraSession {
  FakeCameraSession(this.owner);
  final FakeCamera owner;
  bool stopped = false;
  bool torch = false;
  double zoom = 1;
  int switches = 0;

  @override
  final FakeLocalTrack track = FakeLocalTrack();

  @override
  Widget buildPreview(BuildContext context) =>
      const ColoredBox(color: Color(0xFF000000));

  @override
  double? get aspectRatio => 16 / 9;

  @override
  Future<bool> hasTorch() async => owner.hasTorchDevice;

  @override
  Future<void> setTorch({required bool on}) async => torch = on;

  @override
  Future<void> setZoom(double level) async => zoom = level;

  @override
  Future<bool> switchCamera() async {
    switches++;
    return true;
  }

  @override
  Future<void> stop() async {
    stopped = true;
  }
}

class FakeCamera implements CameraSource {
  bool allow = true;
  bool hasTorchDevice = true;
  int permissionRequests = 0;
  final List<FakeCameraSession> sessions = [];

  /// Camera sessions that are currently running.
  int get running => sessions.where((s) => !s.stopped).length;

  @override
  Future<bool> requestPermission() async {
    permissionRequests++;
    return allow;
  }

  @override
  Future<CameraSession> start() async {
    final s = FakeCameraSession(this);
    sessions.add(s);
    return s;
  }
}

class FakeRemoteVideo implements RemoteVideo {
  @override
  Widget build(BuildContext context) =>
      const ColoredBox(color: Color(0xFF222222));
  @override
  double? get aspectRatio => 16 / 9;
  @override
  Future<void> dispose() async {}
}

class FakePeer implements PeerPort {
  final StreamController<IceCandidateInit> _ice = StreamController.broadcast();
  final StreamController<void> _gathered = StreamController.broadcast();
  final StreamController<PeerState> _state = StreamController.broadcast();
  final StreamController<DataChannelPort> _channels = StreamController.broadcast();
  final StreamController<RemoteVideo> _video = StreamController.broadcast();

  final Map<String, FakeChannel> channels = {};
  final List<String> log = [];
  final List<IceCandidateInit> addedCandidates = [];
  String? localSdp;
  String? remoteSdp;
  LocalVideoTrack? attached;
  int attachCalls = 0;
  bool closed = false;
  bool? slotSend;

  static const String offerSdp = 'v=0\r\nm=video 9 UDP/TLS/RTP/SAVPF 96 97\r\n'
      'a=rtpmap:96 VP8/90000\r\na=rtpmap:97 H264/90000\r\n'
      'a=fmtp:97 level-asymmetry-allowed=1;packetization-mode=1;profile-level-id=42e01f\r\n';

  @override
  Stream<IceCandidateInit> get iceCandidates => _ice.stream;
  @override
  Stream<void> get gatheringComplete => _gathered.stream;
  @override
  Stream<PeerState> get state => _state.stream;
  @override
  Stream<DataChannelPort> get incomingChannels => _channels.stream;
  @override
  Stream<RemoteVideo> get remoteVideo => _video.stream;

  @override
  Future<DataChannelPort> createChannel(String label) async {
    log.add('createChannel:$label');
    final c = FakeChannel(label, open: false);
    channels[label] = c;
    return c;
  }

  @override
  Future<void> addVideoSlot({required bool send}) async {
    log.add('slot:${send ? 'send' : 'recv'}');
    slotSend = send;
  }

  @override
  Future<String> createOffer() async {
    log.add('createOffer');
    return offerSdp;
  }

  @override
  Future<String> createAnswer() async {
    log.add('createAnswer');
    return offerSdp;
  }

  @override
  Future<void> setLocalDescription(SdpKind kind, String sdp) async {
    log.add('setLocal:${kind.name}');
    localSdp = sdp;
  }

  @override
  Future<void> setRemoteDescription(SdpKind kind, String sdp) async {
    log.add('setRemote:${kind.name}');
    remoteSdp = sdp;
  }

  @override
  Future<void> addCandidate(IceCandidateInit candidate) async {
    log.add('addCandidate');
    addedCandidates.add(candidate);
  }

  @override
  Future<void> attachVideo(LocalVideoTrack track) async {
    attachCalls++;
    attached = track;
  }

  @override
  Future<void> detachVideo() async {
    attached = null;
  }

  @override
  bool get hasVideoAttached => attached != null;

  @override
  Future<void> close() async {
    closed = true;
    attached = null;
  }

  // ---- test drivers ----
  void emitCandidate(String c) => _ice.add(IceCandidateInit(c, sdpMid: '0', sdpMLineIndex: 0));
  void emitGathered() => _gathered.add(null);
  void emitState(PeerState s) => _state.add(s);
  void emitChannel(FakeChannel c) {
    channels[c.label] = c;
    _channels.add(c);
  }

  void emitVideo(RemoteVideo v) => _video.add(v);
}

/// A signaling socket whose router end is the test.
class FakeSignalSocket implements SignalSocket {
  final StreamController<String> _in = StreamController<String>();
  final List<Map<String, Object?>> sent = [];
  bool closed = false;

  @override
  Stream<String> get frames => _in.stream;

  @override
  void send(String text) => sent.add(jsonDecode(text) as Map<String, Object?>);

  @override
  Future<void> close() async {
    closed = true;
    if (!_in.isClosed) unawaited(_in.close());
  }

  void deliver(SignalMessage m) => _in.add(m.encode());
  void drop() => unawaited(_in.close());

  List<String> get sentTypes => [for (final m in sent) m['type']! as String];
}

SignalingClient fakeSignaling(List<FakeSignalSocket> sockets) => SignalingClient(
      url: Uri.parse('wss://router.example.org/signal'),
      connector: (url) async {
        final s = FakeSignalSocket();
        sockets.add(s);
        return s;
      },
    );

Future<void> settle([int times = 3]) async {
  for (var i = 0; i < times; i++) {
    await Future<void>.delayed(Duration.zero);
  }
}
