/// Annotation and bookmark stores with ownership rules (mirrors the .NET
/// AnnotationBoard and BookmarkBook). Pure Dart.
library;

import '../protocol/protocol.dart';

/// Outcome of applying one collaboration operation.
enum ApplyResult {
  applied,
  rejectedNotAuthor,
  rejectedUnknown,
  rejectedDuplicate,
  rejectedMalformed,
  rejectedFull,
  rejectedUnavailable,
}

/// Store size limits.
abstract final class BoardLimits {
  static const int maxAnnotations = 1024;
  static const int maxBookmarks = 1024;
  static const int maxMarkers = 1000;
}

/// One annotation. [author] is the sender's session role, never a payload byte.
final class Annotation {
  const Annotation(this.id, this.author, this.op);

  final WireId id;
  final CollabRole author;

  /// The add or update message that carries the shape data.
  final AnnotationOpMessage op;
}

/// Ordered annotation store.
///
/// Ownership: Add needs author == actor. Update needs both the stored and the
/// new author == actor. Remove needs author == actor or actor == host. Clear-all
/// is allowed for either role.
final class AnnotationBoard {
  final Map<WireId, Annotation> _items = {};

  int get count => _items.length;
  List<Annotation> get snapshot => List.unmodifiable(_items.values);
  Annotation? get(WireId id) => _items[id];

  ApplyResult add(Annotation a, CollabRole actor) {
    if (a.author != actor) return ApplyResult.rejectedNotAuthor;
    if (_items.containsKey(a.id)) return ApplyResult.rejectedDuplicate;
    if (_items.length >= BoardLimits.maxAnnotations) {
      return ApplyResult.rejectedFull;
    }
    _items[a.id] = a;
    return ApplyResult.applied;
  }

  ApplyResult update(Annotation a, CollabRole actor) {
    final existing = _items[a.id];
    if (existing == null) return ApplyResult.rejectedUnknown;
    if (existing.author != actor || a.author != actor) {
      return ApplyResult.rejectedNotAuthor;
    }
    _items[a.id] = a;
    return ApplyResult.applied;
  }

  ApplyResult remove(WireId id, CollabRole actor) {
    final existing = _items[id];
    if (existing == null) return ApplyResult.rejectedUnknown;
    if (existing.author != actor && actor != CollabRole.host) {
      return ApplyResult.rejectedNotAuthor;
    }
    _items.remove(id);
    return ApplyResult.applied;
  }

  ApplyResult clearAll(CollabRole actor) {
    _items.clear();
    return ApplyResult.applied;
  }

  void reset() => _items.clear();
}

/// One bookmark. Tags are local-only and never on the wire.
final class Bookmark {
  const Bookmark(this.id, this.author, this.op, {this.tags = const []});

  final WireId id;
  final CollabRole author;
  final BookmarkOpMessage op;
  final List<String> tags;
}

/// Ordered bookmark store. Unlike annotations, only the author may remove a
/// bookmark (the host has no override), as in the .NET BookmarkBook.
final class BookmarkBook {
  final Map<WireId, Bookmark> _items = {};

  int get count => _items.length;
  List<Bookmark> get snapshot => List.unmodifiable(_items.values);
  Bookmark? get(WireId id) => _items[id];

  ApplyResult add(Bookmark b, CollabRole actor) {
    if (b.author != actor) return ApplyResult.rejectedNotAuthor;
    if (_items.containsKey(b.id)) return ApplyResult.rejectedDuplicate;
    if (_items.length >= BoardLimits.maxBookmarks) {
      return ApplyResult.rejectedFull;
    }
    _items[b.id] = b;
    return ApplyResult.applied;
  }

  ApplyResult update(Bookmark b, CollabRole actor) {
    final existing = _items[b.id];
    if (existing == null) return ApplyResult.rejectedUnknown;
    if (existing.author != actor || b.author != actor) {
      return ApplyResult.rejectedNotAuthor;
    }
    _items[b.id] = b;
    return ApplyResult.applied;
  }

  ApplyResult remove(WireId id, CollabRole actor) {
    final existing = _items[id];
    if (existing == null) return ApplyResult.rejectedUnknown;
    if (existing.author != actor) return ApplyResult.rejectedNotAuthor;
    _items.remove(id);
    return ApplyResult.applied;
  }

  void reset() => _items.clear();
}

/// Shared freeze-frame state.
final class FreezeState {
  const FreezeState({
    required this.isFrozen,
    this.frame,
    this.initiator,
  });

  static const FreezeState off = FreezeState(isFrozen: false);

  final bool isFrozen;
  final WireFrameRef? frame;
  final CollabRole? initiator;
}
