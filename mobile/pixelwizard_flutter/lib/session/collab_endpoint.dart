/// Collaboration state and rules shared by the host and viewer cores (mirrors
/// the .NET CollaborationEndpoint). Pure Dart.
library;

import 'dart:math';
import 'dart:typed_data';

import '../protocol/protocol.dart';
import 'collab_boards.dart';

/// What a local collaboration action did, and the message to send if it applied.
final class CollabOutcome {
  const CollabOutcome(this.result, [this.message]);

  final ApplyResult result;
  final NetworkMessage? message;
}

/// One timeline marker received from the peer.
final class TimelineMarker {
  const TimelineMarker(this.id, this.author, this.utcTicks, this.text);

  final WireId id;
  final CollabRole author;
  final int utcTicks;
  final String text;
}

/// The three stores, applying messages from the peer, and building messages for
/// local actions. It never touches the transport and knows nothing about input.
///
/// Safety rules:
/// * The author of every received op is the peer's session role. A payload
///   whose authorRole or initiatorRole disagrees is dropped and counted in
///   [rejectedCount]; the connection stays up.
/// * Local actions always stamp the local role as author.
/// * Input types 20-26 are not handled here and no code path builds them.
final class CollabEndpoint {
  CollabEndpoint(this.self, {Random? random}) : _random = random ?? Random.secure();

  final CollabRole self;
  final Random _random;

  final AnnotationBoard annotations = AnnotationBoard();
  final BookmarkBook bookmarks = BookmarkBook();
  final List<TimelineMarker> markers = [];
  final Set<WireId> _markerIds = {};
  FreezeState _freeze = FreezeState.off;
  int _rejected = 0;

  FreezeState get freeze => _freeze;
  int get rejectedCount => _rejected;
  CollabRole get peer => self.other;

  /// Drops all shared state (new connection, link loss, rejoin).
  void reset() {
    annotations.reset();
    bookmarks.reset();
    markers.clear();
    _markerIds.clear();
    _freeze = FreezeState.off;
  }

  // ---- inbound ----

  /// Applies one collaboration message from the peer. Never throws for bad input.
  void receive(NetworkMessage msg) {
    try {
      switch (msg.type) {
        case MessageType.annotationOp:
          _receiveAnnotation(AnnotationOpMessage.decode(msg.data));
        case MessageType.freezeFrame:
          _receiveFreeze(FreezeFrameMessage.decode(msg.data));
        case MessageType.bookmarkOp:
          _receiveBookmark(BookmarkOpMessage.decode(msg.data));
        case MessageType.timelineMarker:
          _receiveMarker(TimelineMarkerMessage.decode(msg.data));
        default:
          break;
      }
    } on InvalidDataException {
      _rejected++;
    }
  }

  void _check(ApplyResult r) {
    if (r != ApplyResult.applied) _rejected++;
  }

  void _receiveAnnotation(AnnotationOpMessage m) {
    switch (m.op) {
      case AnnotationOpKind.add:
      case AnnotationOpKind.update:
        final id = m.id;
        if (id == null || m.authorRole != peer) {
          _rejected++;
          return;
        }
        final a = Annotation(id, peer, m);
        _check(m.op == AnnotationOpKind.add
            ? annotations.add(a, peer)
            : annotations.update(a, peer));
      case AnnotationOpKind.remove:
        final id = m.id;
        if (id == null) {
          _rejected++;
          return;
        }
        _check(annotations.remove(id, peer));
      case AnnotationOpKind.clearAll:
        annotations.clearAll(peer);
    }
  }

  void _receiveFreeze(FreezeFrameMessage m) {
    if (m.initiatorRole != peer) {
      _rejected++;
      return;
    }
    _freeze = m.isOn
        ? FreezeState(isFrozen: true, frame: m.frame, initiator: peer)
        : FreezeState(isFrozen: false, initiator: peer);
  }

  void _receiveBookmark(BookmarkOpMessage m) {
    switch (m.op) {
      case BookmarkOpKind.add:
      case BookmarkOpKind.update:
        if (m.authorRole != peer) {
          _rejected++;
          return;
        }
        // Tags are local-only: a peer update must not wipe the ones kept here.
        final tags = bookmarks.get(m.id)?.tags ?? const <String>[];
        final b = Bookmark(m.id, peer, m, tags: tags);
        _check(m.op == BookmarkOpKind.add
            ? bookmarks.add(b, peer)
            : bookmarks.update(b, peer));
      case BookmarkOpKind.remove:
        _check(bookmarks.remove(m.id, peer));
    }
  }

  void _receiveMarker(TimelineMarkerMessage m) {
    if (m.text.trim().isEmpty) {
      _rejected++;
      return;
    }
    final r = _registerMarker(m.id, peer, m.utcTicks, m.text);
    if (r != ApplyResult.applied && r != ApplyResult.rejectedDuplicate) {
      _rejected++;
    }
  }

  ApplyResult _registerMarker(WireId id, CollabRole author, int ticks, String text) {
    if (_markerIds.contains(id)) return ApplyResult.rejectedDuplicate;
    if (_markerIds.length >= BoardLimits.maxMarkers) return ApplyResult.rejectedFull;
    _markerIds.add(id);
    markers.add(TimelineMarker(id, author, ticks, text));
    return ApplyResult.applied;
  }

  // ---- local actions ----

  static CollabOutcome _no(ApplyResult r) => CollabOutcome(r);

  static AnnotationOpMessage _stamp(
      AnnotationOpMessage m, AnnotationOpKind op, CollabRole author) {
    return AnnotationOpMessage(
      op: op,
      id: m.id,
      authorRole: author,
      frame: m.frame,
      shape: m.shape,
      colorIndex: m.colorIndex,
      widthPx: m.widthPx,
      ephemeral: m.ephemeral,
      pose: m.pose,
      points: m.points,
      text: m.text,
    );
  }

  CollabOutcome _annotationWrite(AnnotationOpMessage m, AnnotationOpKind kind) {
    final id = m.id;
    if (id == null) return _no(ApplyResult.rejectedMalformed);
    final stamped = _stamp(m, kind, self);
    final Uint8List data;
    try {
      data = stamped.encode();
    } on InvalidDataException {
      return _no(ApplyResult.rejectedMalformed);
    }
    final a = Annotation(id, self, stamped);
    final r = kind == AnnotationOpKind.add
        ? annotations.add(a, self)
        : annotations.update(a, self);
    if (r != ApplyResult.applied) return _no(r);
    return CollabOutcome(r, NetworkMessage.of(MessageType.annotationOp, data));
  }

  CollabOutcome addAnnotation(AnnotationOpMessage m) =>
      _annotationWrite(m, AnnotationOpKind.add);

  CollabOutcome updateAnnotation(AnnotationOpMessage m) =>
      _annotationWrite(m, AnnotationOpKind.update);

  CollabOutcome removeAnnotation(WireId id) {
    final r = annotations.remove(id, self);
    if (r != ApplyResult.applied) return _no(r);
    return CollabOutcome(
        r,
        NetworkMessage.of(
            MessageType.annotationOp, AnnotationOpMessage.remove(id).encode()));
  }

  CollabOutcome clearAnnotations() {
    annotations.clearAll(self);
    return CollabOutcome(
        ApplyResult.applied,
        NetworkMessage.of(MessageType.annotationOp,
            const AnnotationOpMessage.clearAll().encode()));
  }

  CollabOutcome setFreeze({required bool on, WireFrameRef? frame}) {
    if (on && (frame == null || !frame.isValidKind)) {
      return _no(ApplyResult.rejectedMalformed);
    }
    final m = FreezeFrameMessage(
        isOn: on, frame: on ? frame! : WireFrameRef.zero, initiatorRole: self);
    _freeze = on
        ? FreezeState(isFrozen: true, frame: frame, initiator: self)
        : FreezeState(isFrozen: false, initiator: self);
    return CollabOutcome(
        ApplyResult.applied, NetworkMessage.of(MessageType.freezeFrame, m.encode()));
  }

  CollabOutcome _bookmarkWrite(BookmarkOpMessage m, BookmarkOpKind kind) {
    final stamped = BookmarkOpMessage(
      op: kind,
      id: m.id,
      frame: m.frame,
      authorRole: self,
      utcTicks: m.utcTicks,
      label: m.label,
      note: m.note,
    );
    final Uint8List data;
    try {
      data = stamped.encode();
    } on InvalidDataException {
      return _no(ApplyResult.rejectedMalformed);
    }
    final b = Bookmark(m.id, self, stamped);
    final r = kind == BookmarkOpKind.add
        ? bookmarks.add(b, self)
        : bookmarks.update(b, self);
    if (r != ApplyResult.applied) return _no(r);
    return CollabOutcome(r, NetworkMessage.of(MessageType.bookmarkOp, data));
  }

  CollabOutcome addBookmark(BookmarkOpMessage m) =>
      _bookmarkWrite(m, BookmarkOpKind.add);

  CollabOutcome updateBookmark(BookmarkOpMessage m) =>
      _bookmarkWrite(m, BookmarkOpKind.update);

  CollabOutcome removeBookmark(WireId id) {
    final r = bookmarks.remove(id, self);
    if (r != ApplyResult.applied) return _no(r);
    return CollabOutcome(
        r,
        NetworkMessage.of(
            MessageType.bookmarkOp, BookmarkOpMessage.remove(id).encode()));
  }

  /// A timeline marker; [text] is at most 80 characters / 320 bytes.
  CollabOutcome addMarker(String text, int utcTicks) {
    if (text.trim().isEmpty) return _no(ApplyResult.rejectedMalformed);
    final id = WireId([for (var i = 0; i < 16; i++) _random.nextInt(256)]);
    final Uint8List data;
    try {
      data = TimelineMarkerMessage(id: id, utcTicks: utcTicks, text: text).encode();
    } on InvalidDataException {
      return _no(ApplyResult.rejectedMalformed);
    }
    final r = _registerMarker(id, self, utcTicks, text);
    if (r != ApplyResult.applied) return _no(r);
    return CollabOutcome(r, NetworkMessage.of(MessageType.timelineMarker, data));
  }
}
