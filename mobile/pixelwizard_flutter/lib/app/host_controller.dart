/// The Field Camera host flow (DESIGN-SYSTEM 6c.2 to 6c.4): signaling, WebRTC,
/// consent, camera and collaboration, wired behind the ports so it runs against
/// fakes. Flutter widgets only listen to this object.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';

import '../protocol/protocol.dart';
import '../session/session.dart';
import '../signaling/signaling.dart';
import '../webrtc/webrtc.dart';

/// "Stops in 60 s if you don't answer" (DESIGN-SYSTEM 6c.3).
const Duration hostConsentTimeout = Duration(seconds: 60);

enum HostUiState {
  idle,
  requestingCamera,
  cameraBlocked,
  registering,

  /// Code shown; nobody has joined yet.
  waiting,

  /// A helper joined; WebRTC and the handshake are in progress.
  connecting,

  /// The helper is verified; the consent sheet is up. No media yet.
  awaitingConsent,

  /// Approved and sending the camera.
  sharing,

  /// Approved, but sharing is paused (app in the background). Nothing is sent.
  paused,

  /// Over. See [HostController.endReason].
  ended,
}

enum HostEndReason {
  stopped,
  denied,
  timedOut,
  helperLeft,
  connectionLost,
  codeProblem,
  error,
}

/// Owns one host session. Create one per "Share my camera" tap.
///
/// Safety rules:
/// * The camera track is attached to the peer only while
///   [HostSessionCore.mayStreamMedia] is true and sharing is not paused. It is
///   detached and the camera stopped on stop, deny, timeout, link loss and
///   background, before anything else happens.
/// * Consent uses a [ConsentGate] with a 60 s timeout; a dismissed or unanswered
///   sheet is Deny, and nothing is remembered between connections.
/// * Annotations are state only; they are never drawn into the outgoing video.
class HostController extends ChangeNotifier {
  HostController({
    required this.signaling,
    required this.peerFactory,
    required this.camera,
    this.consentTimeout = hostConsentTimeout,
    DateTime Function()? clock,
  }) : _clock = clock ?? DateTime.now;

  final SignalingClient signaling;
  final PeerFactory peerFactory;
  final CameraSource camera;
  final Duration consentTimeout;
  final DateTime Function() _clock;

  /// Frame reference used for freeze: the video track has no sequence number.
  static const WireFrameRef frameRef = WireFrameRef(0, RefKind.rtpTimestamp, 0);

  HostUiState _state = HostUiState.idle;
  HostEndReason? _endReason;
  String? _code;
  DateTime? _consentAskedAt;
  bool _consentAnswered = false;
  Completer<bool?>? _consentCompleter;

  PeerPort? _peer;
  DataChannelLink? _link;
  HostSessionCore? _core;
  CameraSession? _session;
  final List<StreamSubscription<Object?>> _subs = [];
  final List<IceCandidateInit> _pendingCandidates = [];
  bool _remoteSet = false;
  bool _paused = false;
  int _mediaGeneration = 0;

  bool _torchAvailable = false;
  bool _torchOn = false;
  double _zoom = 1;
  bool _drawingsHidden = false;

  // ---- read side for the UI ----

  HostUiState get state => _state;
  HostEndReason? get endReason => _endReason;
  String? get code => _code;
  DateTime? get consentAskedAt => _consentAskedAt;
  CameraSession? get cameraSession => _session;
  bool get torchAvailable => _torchAvailable;
  bool get torchOn => _torchOn;
  double get zoom => _zoom;
  bool get drawingsHidden => _drawingsHidden;
  bool get isEnded => _state == HostUiState.ended;

  /// The session core, for tests and read-only state.
  HostSessionCore? get core => _core;

  /// True while the badge must show: a helper is connected and sharing (or
  /// paused). Never true before approval.
  bool get showBadge =>
      _state == HostUiState.sharing || _state == HostUiState.paused;

  List<Annotation> get annotations =>
      _core?.collab.endpoint.annotations.snapshot ?? const [];
  FreezeState get freeze => _core?.collab.endpoint.freeze ?? FreezeState.off;

  // ---- flow ----

  /// Share my camera: permission, then register with the router and wait.
  Future<void> start() async {
    if (_state != HostUiState.idle) return;
    _set(HostUiState.requestingCamera);
    final bool granted;
    try {
      granted = await camera.requestPermission();
    } on Object {
      return _end(HostEndReason.error);
    }
    if (isEnded) return;
    if (!granted) {
      _set(HostUiState.cameraBlocked);
      return;
    }
    _set(HostUiState.registering);
    _subs
      ..add(signaling.messages.listen(_onSignal))
      ..add(signaling.states.listen(_onSignalState));
    try {
      await signaling.startHost();
    } on Object {
      return _end(HostEndReason.error);
    }
  }

  void _onSignalState(SignalState s) {
    if (s == SignalState.ended &&
        (_state == HostUiState.registering || _state == HostUiState.waiting)) {
      unawaited(_end(HostEndReason.codeProblem));
    }
  }

  void _onSignal(SignalMessage m) {
    if (isEnded) return;
    switch (m) {
      case SignalRegistered(:final code):
        _code = code;
        _set(HostUiState.waiting);
      case SignalPeerJoined():
        unawaited(_beginPeer());
      case SignalAnswer(:final sdp):
        unawaited(_onAnswer(sdp));
      case SignalCandidate():
        _onRemoteCandidate(IceCandidateInit(m.candidate,
            sdpMid: m.sdpMid, sdpMLineIndex: m.sdpMLineIndex));
      case SignalPeerLeft() || SignalBye():
        unawaited(_end(HostEndReason.helperLeft));
      case SignalError():
        unawaited(_end(HostEndReason.error));
      default:
        break;
    }
  }

  Future<void> _beginPeer() async {
    if (_peer != null) return;
    _set(HostUiState.connecting);
    try {
      final iceServers = signaling.turn?.toIceServers() ?? const [];
      final peer = await peerFactory(iceServers);
      if (isEnded) {
        await peer.close();
        return;
      }
      _peer = peer;
      _subs
        ..add(peer.iceCandidates.listen((c) => signaling.sendCandidate(
            c.candidate,
            sdpMid: c.sdpMid,
            sdpMLineIndex: c.sdpMLineIndex)))
        ..add(peer.gatheringComplete.listen((_) => signaling.sendEndOfCandidates()))
        ..add(peer.state.listen(_onPeerState));

      // Both channels exist before the offer so the viewer gets them through
      // ondatachannel (PROTOCOL.md). media-jpeg stays unused on the H.264 path.
      final control = await peer.createChannel('control');
      await peer.createChannel('media-jpeg');
      final link = DataChannelLink(
        control,
        onMessage: _onControlMessage,
        onClosed: _onControlClosed,
      );
      _link = link;
      _core = HostSessionCore(
        link: link,
        secret: '',
        onHandshakeVerified: () => unawaited(_askConsent()),
      );
      _subs.add(control.opened.listen((_) => _core?.onConnected()));
      if (control.isOpen) _core?.onConnected();

      // A send-only slot with no track: nothing is sent until approval.
      await peer.addVideoSlot(send: true);
      final offer = preferH264(await peer.createOffer());
      await peer.setLocalDescription(SdpKind.offer, offer);
      if (!isEnded) signaling.sendOffer(offer);
    } on Object {
      await _end(HostEndReason.error);
    }
  }

  Future<void> _onAnswer(String sdp) async {
    final peer = _peer;
    if (peer == null || _remoteSet) return;
    try {
      await peer.setRemoteDescription(SdpKind.answer, sdp);
      _remoteSet = true;
      for (final c in _pendingCandidates) {
        await peer.addCandidate(c);
      }
      _pendingCandidates.clear();
    } on Object {
      await _end(HostEndReason.error);
    }
  }

  void _onRemoteCandidate(IceCandidateInit c) {
    final peer = _peer;
    if (peer == null) return;
    if (!_remoteSet) {
      if (_pendingCandidates.length < 256) _pendingCandidates.add(c);
      return;
    }
    unawaited(peer.addCandidate(c).catchError((Object _) {}));
  }

  void _onPeerState(PeerState s) {
    if (s == PeerState.disconnected ||
        s == PeerState.failed ||
        s == PeerState.closed) {
      // Fail closed: media stops now; the session ends.
      _core?.onLinkLost();
      unawaited(_end(HostEndReason.connectionLost));
    }
  }

  void _onControlMessage(NetworkMessage m) {
    final core = _core;
    if (core == null || isEnded) return;
    core.onMessage(m);
    // The core may have hung up (protocol violation) or changed collab state.
    if (!core.connected && !isEnded) {
      unawaited(_end(HostEndReason.error));
      return;
    }
    notifyListeners();
  }

  void _onControlClosed() {
    if (isEnded) return;
    _core?.onLinkLost();
    unawaited(_end(HostEndReason.connectionLost));
  }

  // ---- consent ----

  Future<void> _askConsent() async {
    if (isEnded) return;
    _consentAskedAt = _clock();
    _consentAnswered = false;
    _set(HostUiState.awaitingConsent);
    final gate = ConsentGate(decider: _decide, timeout: consentTimeout);
    final ok = await gate.decide();
    if (isEnded) return;
    _consentCompleter = null;
    if (!ok) {
      await _end(_consentAnswered ? HostEndReason.denied : HostEndReason.timedOut);
      return;
    }
    final core = _core;
    if (core == null || !core.approve()) {
      await _end(HostEndReason.connectionLost);
      return;
    }
    _set(HostUiState.sharing);
    // The viewer infers approval from the first traffic after the handshake.
    _link?.send(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    await _syncMedia();
  }

  Future<bool?> _decide() {
    final c = _consentCompleter = Completer<bool?>();
    return c.future;
  }

  /// The person's answer from the consent sheet. Only an explicit `true`
  /// approves; null (dismissed, back, swipe-back) is Deny.
  void answerConsent(bool? approve) {
    if (_state != HostUiState.awaitingConsent) return;
    _consentAnswered = true;
    final c = _consentCompleter;
    if (c != null && !c.isCompleted) c.complete(approve == true);
  }

  // ---- media gate ----

  /// Makes the peer's video slot match [HostSessionCore.mayStreamMedia]: the
  /// track goes in only when allowed and not paused, and out the moment it is
  /// not.
  Future<void> _syncMedia() async {
    final gen = ++_mediaGeneration;
    final peer = _peer;
    final core = _core;
    final allowed = core != null &&
        core.mayStreamMedia &&
        !_paused &&
        !isEnded &&
        peer != null;
    if (!allowed) {
      await _releaseMedia();
      return;
    }
    if (peer.hasVideoAttached) return;
    try {
      final session = _session ?? await camera.start();
      // Re-check after the await: the session may have been stopped meanwhile.
      if (gen != _mediaGeneration || !core.mayStreamMedia || _paused || isEnded) {
        if (!identical(session, _session)) await session.stop();
        return;
      }
      _session = session;
      _torchAvailable = await session.hasTorch();
      if (gen != _mediaGeneration || !core.mayStreamMedia || _paused || isEnded) {
        return;
      }
      await peer.attachVideo(session.track);
      notifyListeners();
    } on Object {
      await _end(HostEndReason.error);
    }
  }

  Future<void> _releaseMedia() async {
    _mediaGeneration++;
    final peer = _peer;
    final session = _session;
    _session = null;
    _torchOn = false;
    _zoom = 1;
    try {
      await peer?.detachVideo();
    } on Object {
      // Detach is best effort; closing the peer follows on every end path.
    }
    try {
      await session?.stop();
    } on Object {
      // The camera is being released either way.
    }
  }

  // ---- background ----

  /// Feed `AppLifecycleState` here. Leaving the foreground pauses sharing;
  /// coming back never resumes by itself.
  void onLifecycle(AppLifecycleState s) {
    if (s == AppLifecycleState.resumed) return;
    if (_state != HostUiState.sharing) return;
    _paused = true;
    _set(HostUiState.paused);
    unawaited(_syncMedia());
  }

  /// The person tapped Resume sharing.
  Future<void> resumeSharing() async {
    if (_state != HostUiState.paused) return;
    _paused = false;
    _set(HostUiState.sharing);
    await _syncMedia();
  }

  // ---- stop ----

  /// Stop sharing / Cancel / Deny. Always works, in every state.
  Future<void> stop() async {
    if (isEnded) return;
    await _end(HostEndReason.stopped);
  }

  Future<void> _end(HostEndReason reason) async {
    if (isEnded) return;
    _endReason = reason;
    _state = HostUiState.ended;
    _paused = false;
    final consent = _consentCompleter;
    if (consent != null && !consent.isCompleted) consent.complete(false);
    notifyListeners();
    // Media first: nothing may keep flowing while the rest tears down. The
    // detach call is issued before the core hangs up and before any await.
    final release = _releaseMedia();
    _core?.stop(); // clears mayStreamMedia and hangs up the link
    await release;
    for (final s in _subs) {
      unawaited(s.cancel());
    }
    _subs.clear();
    try {
      await _peer?.close();
    } on Object {
      // Already closed.
    }
    try {
      await signaling.bye(reason: reason.name);
    } on Object {
      // The router may already be gone.
    }
    notifyListeners();
  }

  // ---- field controls ----

  Future<void> toggleTorch() async {
    final s = _session;
    if (s == null || !_torchAvailable) return;
    final next = !_torchOn;
    await s.setTorch(on: next);
    _torchOn = next;
    notifyListeners();
  }

  Future<void> setZoom(double level) async {
    final s = _session;
    if (s == null) return;
    await s.setZoom(level);
    _zoom = level;
    notifyListeners();
  }

  Future<void> switchCamera() async {
    final s = _session;
    if (s == null) return;
    await s.switchCamera();
    _torchAvailable = await s.hasTorch();
    _torchOn = false;
    notifyListeners();
  }

  /// Freeze for both / Resume, through [CollabSession] (FreezeFrame 91).
  ApplyResult toggleFreeze() {
    final core = _core;
    if (core == null) return ApplyResult.rejectedUnavailable;
    final r = core.collab.setFreeze(on: !freeze.isFrozen, frame: frameRef);
    notifyListeners();
    return r;
  }

  void setDrawingsHidden(bool hidden) {
    _drawingsHidden = hidden;
    notifyListeners();
  }

  /// Clear drawings for both sides (AnnotationOp clear-all).
  ApplyResult clearDrawings() {
    final core = _core;
    if (core == null) return ApplyResult.rejectedUnavailable;
    final r = core.collab.clearAnnotations();
    notifyListeners();
    return r;
  }

  bool _disposed = false;

  @override
  void notifyListeners() {
    if (!_disposed) super.notifyListeners();
  }

  void _set(HostUiState s) {
    if (_state == s) return;
    _state = s;
    notifyListeners();
  }

  @override
  void dispose() {
    unawaited(_end(HostEndReason.stopped));
    _disposed = true;
    super.dispose();
  }
}
