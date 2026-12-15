/// Feature-gated collaboration actions shared by both session cores. Pure Dart.
library;

import '../protocol/protocol.dart';
import 'collab_boards.dart';
import 'collab_endpoint.dart';

/// Where a core writes to and how it hangs up. Implemented over a data channel
/// or socket by the app, and by a fake in tests.
abstract interface class SessionLink {
  void send(NetworkMessage message);
  void disconnect();
}

/// Local collaboration actions and inbound collaboration messages, each gated.
///
/// Safety rules:
/// * Nothing is applied or sent unless [open] says the feature is available
///   (negotiated by both Hellos, approved, connected). Otherwise the action
///   returns [ApplyResult.rejectedUnavailable] and inbound messages are dropped.
/// * The only message types this class can build are 90, 91, 100 and 101.
///   There is no path to input types 20-26.
final class CollabSession {
  CollabSession({
    required CollabRole self,
    required this.link,
    required this.open,
  }) : endpoint = CollabEndpoint(self);

  final SessionLink link;

  /// True when the given [PeerFeatures] bit may be used right now.
  final bool Function(int feature) open;

  final CollabEndpoint endpoint;

  static int? featureFor(MessageType? type) => switch (type) {
        MessageType.annotationOp => PeerFeatures.annotations,
        MessageType.freezeFrame => PeerFeatures.freezeFrame,
        MessageType.bookmarkOp ||
        MessageType.timelineMarker =>
          PeerFeatures.bookmarks,
        _ => null,
      };

  /// Applies an inbound collaboration message if its feature is open.
  void receive(NetworkMessage msg) {
    final feature = featureFor(msg.type);
    if (feature == null || !open(feature)) return;
    endpoint.receive(msg);
  }

  ApplyResult _go(int feature, CollabOutcome Function() action) {
    if (!open(feature)) return ApplyResult.rejectedUnavailable;
    final o = action();
    final m = o.message;
    if (o.result == ApplyResult.applied && m != null) link.send(m);
    return o.result;
  }

  ApplyResult addAnnotation(AnnotationOpMessage m) =>
      _go(PeerFeatures.annotations, () => endpoint.addAnnotation(m));
  ApplyResult updateAnnotation(AnnotationOpMessage m) =>
      _go(PeerFeatures.annotations, () => endpoint.updateAnnotation(m));
  ApplyResult removeAnnotation(WireId id) =>
      _go(PeerFeatures.annotations, () => endpoint.removeAnnotation(id));
  ApplyResult clearAnnotations() =>
      _go(PeerFeatures.annotations, endpoint.clearAnnotations);
  ApplyResult setFreeze({required bool on, WireFrameRef? frame}) => _go(
      PeerFeatures.freezeFrame, () => endpoint.setFreeze(on: on, frame: frame));
  ApplyResult addBookmark(BookmarkOpMessage m) =>
      _go(PeerFeatures.bookmarks, () => endpoint.addBookmark(m));
  ApplyResult updateBookmark(BookmarkOpMessage m) =>
      _go(PeerFeatures.bookmarks, () => endpoint.updateBookmark(m));
  ApplyResult removeBookmark(WireId id) =>
      _go(PeerFeatures.bookmarks, () => endpoint.removeBookmark(id));
  ApplyResult addMarker(String text, int utcTicks) =>
      _go(PeerFeatures.bookmarks, () => endpoint.addMarker(text, utcTicks));
}
