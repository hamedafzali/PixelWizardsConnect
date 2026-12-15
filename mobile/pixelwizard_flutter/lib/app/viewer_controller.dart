/// The Expert Viewer flow (DESIGN-SYSTEM 6c.5): join by code, answer the host's
/// offer, run the viewer core, draw and mark. Widgets only listen to this.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';

import '../protocol/protocol.dart';
import '../session/session.dart';
import '../signaling/signaling.dart';
import '../webrtc/webrtc.dart';
import 'annotation_composer.dart';

enum ViewerUiState {
  idle,

  /// "Joining with K73MQ9..."
  joining,

  /// "Connecting to the camera..."
  connecting,

  /// Handshake done; "Waiting for them to say yes..."
  waitingForHost,

  live,
  ended,
}

enum ViewerEndReason {
  left,
  badCode,
  cannotConnect,
  denied,
  hostEnded,
  connectionLost,
}

/// How long a laser dot lives before the viewer removes it.
const Duration laserLifetime = Duration(seconds: 3);

/// One viewer session. Create one per "Join" tap.
///
/// Safety rules:
/// * The only messages this class can cause to be sent are Hello/Handshake (by
///   the core), annotations (90), freeze (91) and markers (101), all through
///   [CollabSession] / [ViewerSessionCore]. It has no input path (types 20-26).
class ViewerController extends ChangeNotifier {
  ViewerController({
    required this.signaling,
    required this.peerFactory,
    AnnotationComposer? composer,
    int Function()? ticks,
  })  : composer = composer ?? AnnotationComposer(),
        _ticks = ticks ?? nowTicks;

  final SignalingClient signaling;
  final PeerFactory peerFactory;
  final AnnotationComposer composer;
  final int Function() _ticks;

  ViewerUiState _state = ViewerUiState.idle;
  ViewerEndReason? _endReason;
  String? _code;
  RemoteVideo? _video;

  PeerPort? _peer;
  DataChannelLink? _link;
  ViewerSessionCore? _core;
  final List<StreamSubscription<Object?>> _subs = [];
  final List<IceCandidateInit> _pendingCandidates = [];
  final List<WireId> _myMarks = [];
  final List<Timer> _laserTimers = [];
  bool _remoteSet = false;
  bool _disposed = false;
  bool _bookmarkJustAdded = false;

  ViewerUiState get state => _state;
  ViewerEndReason? get endReason => _endReason;
  String? get code => _code;
  RemoteVideo? get video => _video;
  bool get isEnded => _state == ViewerUiState.ended;
  ViewerSessionCore? get core => _core;
  bool get bookmarkJustAdded => _bookmarkJustAdded;

  List<Annotation> get annotations =>
      _core?.collab.endpoint.annotations.snapshot ?? const [];
  FreezeState get freeze => _core?.collab.endpoint.freeze ?? FreezeState.off;

  /// True when the host approved and both sides support [feature].
  bool featureAvailable(int feature) =>
      _core != null &&
      _core!.hostApproved &&
      HelloMessage.bothSupport(
          ViewerSessionCore.localHello, _core!.peerHello, feature);

  bool get annotationsAvailable => featureAvailable(PeerFeatures.annotations);
  bool get freezeAvailable => featureAvailable(PeerFeatures.freezeFrame);
  bool get bookmarksAvailable => featureAvailable(PeerFeatures.bookmarks);

  /// Why drawing is off, as plain text, or null when it is available.
  String? get annotationsDisabledReason {
    if (_state != ViewerUiState.live) return 'Waiting for them to say yes';
    if (!annotationsAvailable) return "Their app can't show drawings";
    return null;
  }

  // ---- flow ----

  /// Joins with [rawCode] (normalised: upper-case, no spaces or dashes).
  Future<void> join(String rawCode) async {
    if (_state != ViewerUiState.idle) return;
    final code = normalizeCode(rawCode);
    if (!isValidCode(code)) {
      unawaited(_endWith(ViewerEndReason.badCode));
      return;
    }
    _code = code;
    _set(ViewerUiState.joining);
    _subs
      ..add(signaling.messages.listen(_onSignal))
      ..add(signaling.states.listen((s) {
        if (s == SignalState.ended &&
            (_state == ViewerUiState.joining ||
                _state == ViewerUiState.connecting)) {
          final e = signaling.lastError?.code;
          _endWith(e == SignalErrorCode.codeUnknown || e == SignalErrorCode.codeUsed
              ? ViewerEndReason.badCode
              : ViewerEndReason.cannotConnect);
        }
      }));
    try {
      await signaling.startViewer(code);
    } on Object {
      await _endWith(ViewerEndReason.cannotConnect);
    }
  }

  void _onSignal(SignalMessage m) {
    if (isEnded) return;
    switch (m) {
      case SignalJoined():
        _set(ViewerUiState.connecting);
      case SignalOffer(:final sdp):
        unawaited(_onOffer(sdp));
      case SignalCandidate():
        _onRemoteCandidate(IceCandidateInit(m.candidate,
            sdpMid: m.sdpMid, sdpMLineIndex: m.sdpMLineIndex));
      case SignalPeerLeft() || SignalBye():
        unawaited(_endWith(_state == ViewerUiState.live
            ? ViewerEndReason.hostEnded
            : ViewerEndReason.cannotConnect));
      case SignalError(:final code):
        unawaited(_endWith(code == SignalErrorCode.codeUnknown ||
                code == SignalErrorCode.codeUsed
            ? ViewerEndReason.badCode
            : ViewerEndReason.cannotConnect));
      default:
        break;
    }
  }

  Future<void> _onOffer(String sdp) async {
    if (_peer != null) return;
    try {
      final peer = await peerFactory(signaling.turn?.toIceServers() ?? const []);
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
        ..add(peer.state.listen(_onPeerState))
        ..add(peer.incomingChannels.listen(_onChannel))
        ..add(peer.remoteVideo.listen((v) {
          _video = v;
          notifyListeners();
        }));
      await peer.setRemoteDescription(SdpKind.offer, sdp);
      _remoteSet = true;
      for (final c in _pendingCandidates) {
        await peer.addCandidate(c);
      }
      _pendingCandidates.clear();
      final answer = preferH264(await peer.createAnswer());
      await peer.setLocalDescription(SdpKind.answer, answer);
      if (!isEnded) signaling.sendAnswer(answer);
    } on Object {
      await _endWith(ViewerEndReason.cannotConnect);
    }
  }

  void _onRemoteCandidate(IceCandidateInit c) {
    final peer = _peer;
    if (peer == null || !_remoteSet) {
      if (_pendingCandidates.length < 256) _pendingCandidates.add(c);
      return;
    }
    unawaited(peer.addCandidate(c).catchError((Object _) {}));
  }

  void _onPeerState(PeerState s) {
    if (s == PeerState.failed || s == PeerState.closed) {
      unawaited(_endWith(_state == ViewerUiState.live
          ? ViewerEndReason.connectionLost
          : ViewerEndReason.cannotConnect));
    } else if (s == PeerState.disconnected && _state == ViewerUiState.live) {
      unawaited(_endWith(ViewerEndReason.connectionLost));
    }
  }

  void _onChannel(DataChannelPort channel) {
    // media-jpeg is unused on the H.264 path; only `control` carries the session.
    if (channel.label != 'control' || _link != null) return;
    final link = DataChannelLink(
      channel,
      onMessage: _onControlMessage,
      onClosed: _onControlClosed,
    );
    _link = link;
    _core = ViewerSessionCore(
      link: link,
      secret: '',
      onHandshakeAccepted: () => _set(ViewerUiState.waitingForHost),
    );
    _subs.add(channel.opened.listen((_) => _core?.onConnected()));
    if (channel.isOpen) _core?.onConnected();
  }

  void _onControlMessage(NetworkMessage m) {
    final core = _core;
    if (core == null || isEnded) return;
    core.onMessage(m);
    if (!core.connected && !isEnded) {
      unawaited(_endWith(ViewerEndReason.cannotConnect));
      return;
    }
    if (core.hostApproved && _state == ViewerUiState.waitingForHost) {
      _set(ViewerUiState.live);
    }
    notifyListeners();
  }

  void _onControlClosed() {
    if (isEnded) return;
    _core?.onLinkLost();
    unawaited(_endWith(switch (_state) {
      ViewerUiState.waitingForHost => ViewerEndReason.denied,
      ViewerUiState.live => ViewerEndReason.hostEnded,
      _ => ViewerEndReason.cannotConnect,
    }));
  }

  /// Leave / Cancel. Always works.
  Future<void> leave() => _endWith(ViewerEndReason.left);

  Future<void> _endWith(ViewerEndReason reason) async {
    if (isEnded) return;
    _endReason = reason;
    _state = ViewerUiState.ended;
    notifyListeners();
    for (final t in _laserTimers) {
      t.cancel();
    }
    _laserTimers.clear();
    _core?.disconnect();
    for (final s in _subs) {
      unawaited(s.cancel());
    }
    _subs.clear();
    try {
      await _video?.dispose();
    } on Object {
      // Released either way.
    }
    _video = null;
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

  // ---- drawing ----

  void selectTool(ViewerTool t) {
    composer.selectTool(t);
    notifyListeners();
  }

  void selectColor(int i) {
    composer.selectColor(i);
    notifyListeners();
  }

  void strokeStart(AnnotationPoint p) {
    if (!annotationsAvailable) return;
    composer.begin(p);
    notifyListeners();
  }

  void strokeUpdate(AnnotationPoint p) {
    composer.update(p);
    notifyListeners();
  }

  void strokeEnd() {
    final m = composer.end();
    if (m != null) _commit(m);
    notifyListeners();
  }

  /// Text tool: a tap places the anchor and the UI opens the inline field.
  void placeText(AnnotationPoint p) {
    if (!annotationsAvailable) return;
    composer.placeText(p);
    notifyListeners();
  }

  void commitText(String text) {
    final m = composer.commitText(text);
    if (m != null) _commit(m);
    notifyListeners();
  }

  void cancelText() {
    composer.cancel();
    notifyListeners();
  }

  void _commit(AnnotationOpMessage m) {
    final core = _core;
    if (core == null) return;
    final r = core.collab.addAnnotation(m);
    if (r != ApplyResult.applied) return;
    final id = m.id!;
    if (m.shape == AnnotationShape.laser) {
      late final Timer t;
      t = Timer(laserLifetime, () {
        _laserTimers.remove(t);
        if (!isEnded) {
          core.collab.removeAnnotation(id);
          notifyListeners();
        }
      });
      _laserTimers.add(t);
    } else {
      _myMarks.add(id);
    }
  }

  bool get canUndo => _myMarks.isNotEmpty;

  /// Removes the viewer's own last mark.
  void undo() {
    final core = _core;
    if (core == null || _myMarks.isEmpty) return;
    final id = _myMarks.removeLast();
    core.collab.removeAnnotation(id);
    notifyListeners();
  }

  /// Clear all drawings for both sides (the UI asks first).
  void clearAll() {
    _core?.collab.clearAnnotations();
    _myMarks.clear();
    notifyListeners();
  }

  /// Freeze for both / Resume (FreezeFrame 91 through [CollabSession]).
  ApplyResult toggleFreeze() {
    final core = _core;
    if (core == null) return ApplyResult.rejectedUnavailable;
    final r = core.collab.setFreeze(
        on: !freeze.isFrozen, frame: composer.frame);
    notifyListeners();
    return r;
  }

  /// Add bookmark: a TimelineMarker (101) via [ViewerSessionCore.sendMarker].
  ApplyResult addBookmark([String label = 'Bookmark']) {
    final core = _core;
    if (core == null) return ApplyResult.rejectedUnavailable;
    final r = core.sendMarker(label, _ticks());
    _bookmarkJustAdded = r == ApplyResult.applied;
    notifyListeners();
    return r;
  }

  void acknowledgeBookmark() {
    _bookmarkJustAdded = false;
    notifyListeners();
  }

  void _set(ViewerUiState s) {
    if (_state == s) return;
    _state = s;
    notifyListeners();
  }

  @override
  void notifyListeners() {
    if (!_disposed) super.notifyListeners();
  }

  @override
  void dispose() {
    unawaited(_endWith(ViewerEndReason.left));
    _disposed = true;
    super.dispose();
  }
}
