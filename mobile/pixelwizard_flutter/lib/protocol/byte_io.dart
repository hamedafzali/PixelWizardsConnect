import 'dart:convert';
import 'dart:typed_data';

import 'errors.dart';

/// Bounds-checked little-endian reader. Every read past the end throws
/// [InvalidDataException]; nothing is ever truncated silently.
final class ByteReader {
  ByteReader(Uint8List bytes)
      : _bytes = bytes,
        _view = ByteData.sublistView(bytes);

  final Uint8List _bytes;
  final ByteData _view;
  int _pos = 0;

  int get position => _pos;
  int get remaining => _bytes.length - _pos;

  /// Throws unless [count] bytes (not negative) remain.
  void need(int count, String what) {
    if (count < 0 || count > remaining) {
      throw InvalidDataException(
          '$what: needs $count byte(s) but only $remaining remain');
    }
  }

  int u8(String what) {
    need(1, what);
    return _view.getUint8(_pos++);
  }

  int u16(String what) {
    need(2, what);
    final v = _view.getUint16(_pos, Endian.little);
    _pos += 2;
    return v;
  }

  int u32(String what) {
    need(4, what);
    final v = _view.getUint32(_pos, Endian.little);
    _pos += 4;
    return v;
  }

  int i32(String what) {
    need(4, what);
    final v = _view.getInt32(_pos, Endian.little);
    _pos += 4;
    return v;
  }

  int i64(String what) {
    need(8, what);
    final v = _view.getInt64(_pos, Endian.little);
    _pos += 8;
    return v;
  }

  double f32(String what) {
    need(4, what);
    final v = _view.getFloat32(_pos, Endian.little);
    _pos += 4;
    return v;
  }

  /// Returns a view (no copy) of the next [count] bytes.
  Uint8List take(int count, String what) {
    need(count, what);
    final out = Uint8List.sublistView(_bytes, _pos, _pos + count);
    _pos += count;
    return out;
  }

  /// Throws if any bytes remain.
  void expectEnd(String what) {
    if (remaining != 0) {
      throw InvalidDataException('$what: $remaining unexpected trailing byte(s)');
    }
  }
}

/// Little-endian writer.
final class ByteWriter {
  final BytesBuilder _out = BytesBuilder();
  final ByteData _scratch = ByteData(8);

  void u8(int v) => _out.addByte(v & 0xff);

  void u16(int v) {
    _scratch.setUint16(0, v, Endian.little);
    _out.add(Uint8List.sublistView(_scratch, 0, 2));
  }

  void u32(int v) {
    _scratch.setUint32(0, v, Endian.little);
    _out.add(Uint8List.sublistView(_scratch, 0, 4));
  }

  void i32(int v) {
    _scratch.setInt32(0, v, Endian.little);
    _out.add(Uint8List.sublistView(_scratch, 0, 4));
  }

  void i64(int v) {
    _scratch.setInt64(0, v, Endian.little);
    _out.add(Uint8List.sublistView(_scratch, 0, 8));
  }

  void f32(double v) {
    _scratch.setFloat32(0, v, Endian.little);
    _out.add(Uint8List.sublistView(_scratch, 0, 4));
  }

  void bytes(List<int> v) => _out.add(v);

  Uint8List toBytes() => _out.toBytes();
}

/// Strict UTF-8 decode: malformed input (overlong forms, surrogates, values
/// above U+10FFFF, truncation) throws [InvalidDataException].
String decodeUtf8Strict(Uint8List bytes, String what) {
  try {
    // dart:convert drops a leading BOM; keep it so re-encoding is byte-identical.
    if (bytes.length >= 3 &&
        bytes[0] == 0xEF &&
        bytes[1] == 0xBB &&
        bytes[2] == 0xBF) {
      return '﻿${utf8.decode(Uint8List.sublistView(bytes, 3))}';
    }
    return utf8.decode(bytes);
  } on FormatException {
    throw InvalidDataException('$what: invalid UTF-8');
  }
}

/// Strict UTF-8 encode: a string holding a lone surrogate cannot be encoded.
Uint8List encodeUtf8Strict(String value, String what) {
  final units = value.codeUnits;
  for (var i = 0; i < units.length; i++) {
    final u = units[i];
    if (u >= 0xD800 && u <= 0xDBFF) {
      if (i + 1 < units.length && units[i + 1] >= 0xDC00 && units[i + 1] <= 0xDFFF) {
        i++;
        continue;
      }
      throw InvalidDataException('$what: lone surrogate cannot be encoded');
    }
    if (u >= 0xDC00 && u <= 0xDFFF) {
      throw InvalidDataException('$what: lone surrogate cannot be encoded');
    }
  }
  return Uint8List.fromList(utf8.encode(value));
}

/// Number of Unicode code points (not UTF-16 units) in [value].
int codePointCount(String value) => value.runes.length;
