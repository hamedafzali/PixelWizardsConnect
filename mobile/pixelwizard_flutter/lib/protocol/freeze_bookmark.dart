import 'dart:typed_data';

import 'byte_io.dart';
import 'collab_wire.dart';

/// FreezeFrame (type 91): `[state][FrameRef 6][initiatorRole]`, fixed 8 bytes.
final class FreezeFrameMessage {
  const FreezeFrameMessage({
    required this.isOn,
    this.frame = WireFrameRef.zero,
    required this.initiatorRole,
  });

  static const int size = 8;
  static const String _name = 'FreezeFrame';

  final bool isOn;

  /// Zero-filled and ignored when [isOn] is false.
  final WireFrameRef frame;
  final CollabRole initiatorRole;

  Uint8List encode() {
    if (isOn && !frame.isValidKind) {
      throw bad(_name, 'unknown frame ref kind ${frame.refKind}');
    }
    final w = ByteWriter()..u8(isOn ? 1 : 0);
    writeFrameRef(w, isOn ? frame : WireFrameRef.zero);
    w.u8(initiatorRole.value);
    return w.toBytes();
  }

  static FreezeFrameMessage decode(Uint8List data) {
    if (data.length != size) {
      throw bad(_name, 'expected $size bytes, got ${data.length}');
    }
    final r = ByteReader(data);
    final state = r.u8('$_name state');
    if (state > 1) throw bad(_name, 'state $state is not 0 or 1');
    final frame = readFrameRef(r, _name, validate: false);
    final role = CollabRole.parse(r.u8('$_name initiatorRole'), _name);
    if (state == 1 && !frame.isValidKind) {
      throw bad(_name, 'unknown frame ref kind ${frame.refKind}');
    }
    return FreezeFrameMessage(
      isOn: state == 1,
      frame: state == 1 ? frame : WireFrameRef.zero,
      initiatorRole: role,
    );
  }
}

enum BookmarkOpKind {
  add(1),
  update(2),
  remove(3);

  const BookmarkOpKind(this.value);
  final int value;
}

/// BookmarkOp (type 100). Remove carries only `[op][id]`. Tags are not on the wire.
final class BookmarkOpMessage {
  const BookmarkOpMessage({
    required this.op,
    required this.id,
    this.frame = WireFrameRef.zero,
    this.authorRole,
    this.utcTicks = 0,
    this.label = '',
    this.note = '',
  });

  BookmarkOpMessage.remove(WireId id)
      : this(op: BookmarkOpKind.remove, id: id);

  static const String _name = 'BookmarkOp';

  final BookmarkOpKind op;
  final WireId id;
  final WireFrameRef frame;
  final CollabRole? authorRole;
  final int utcTicks;
  final String label;
  final String note;

  Uint8List encode() {
    final w = ByteWriter()..u8(op.value);
    writeId(w, id);
    if (op == BookmarkOpKind.remove) return w.toBytes();
    final role = authorRole;
    if (role == null) throw bad(_name, 'author role required');
    if (!frame.isValidKind) {
      throw bad(_name, 'unknown frame ref kind ${frame.refKind}');
    }
    checkTicks(utcTicks, _name);
    writeFrameRef(w, frame);
    w
      ..u8(role.value)
      ..i64(utcTicks);
    writeString16(w, label, CollabLimits.maxLabelBytes,
        CollabLimits.maxLabelChars, '$_name label');
    writeString16(w, note, CollabLimits.maxNoteBytes,
        CollabLimits.maxNoteChars, '$_name note');
    return w.toBytes();
  }

  static BookmarkOpMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final opByte = r.u8('$_name op');
    if (opByte < 1 || opByte > 3) throw bad(_name, 'unknown op $opByte');
    final op = BookmarkOpKind.values[opByte - 1];
    final id = readId(r, _name);
    if (op == BookmarkOpKind.remove) {
      r.expectEnd(_name);
      return BookmarkOpMessage.remove(id);
    }
    final frame = readFrameRef(r, _name);
    r.need(9, '$_name authorRole/UtcTicks');
    final role = CollabRole.parse(r.u8('$_name authorRole'), _name);
    final ticks = r.i64('$_name UtcTicks');
    checkTicks(ticks, _name);
    final label = readString16(r, CollabLimits.maxLabelBytes,
        CollabLimits.maxLabelChars, '$_name label');
    final note = readString16(r, CollabLimits.maxNoteBytes,
        CollabLimits.maxNoteChars, '$_name note');
    r.expectEnd(_name);
    return BookmarkOpMessage(
      op: op,
      id: id,
      frame: frame,
      authorRole: role,
      utcTicks: ticks,
      label: label,
      note: note,
    );
  }
}

/// TimelineMarker (type 101): `[16 id][8 UtcTicks][2 len][text]`, text at most
/// 320 bytes / 80 characters. Needs the Bookmarks feature bit. The author is the
/// sender, never read from the payload.
final class TimelineMarkerMessage {
  const TimelineMarkerMessage({
    required this.id,
    required this.utcTicks,
    required this.text,
  });

  static const String _name = 'TimelineMarker';

  final WireId id;
  final int utcTicks;
  final String text;

  Uint8List encode() {
    checkTicks(utcTicks, _name);
    final w = ByteWriter();
    writeId(w, id);
    w.i64(utcTicks);
    writeString16(w, text, CollabLimits.maxLabelBytes,
        CollabLimits.maxLabelChars, '$_name text');
    return w.toBytes();
  }

  static TimelineMarkerMessage decode(Uint8List data) {
    final r = ByteReader(data);
    final id = readId(r, _name);
    final ticks = r.i64('$_name UtcTicks');
    checkTicks(ticks, _name);
    final text = readString16(r, CollabLimits.maxLabelBytes,
        CollabLimits.maxLabelChars, '$_name text');
    r.expectEnd(_name);
    return TimelineMarkerMessage(id: id, utcTicks: ticks, text: text);
  }
}
