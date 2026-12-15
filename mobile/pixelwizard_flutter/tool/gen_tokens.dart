// Generates lib/theme/tokens.g.dart from design/tokens.json.
//
// Run from mobile/pixelwizard_flutter:  dart run tool/gen_tokens.dart
// A test re-runs [generateTokens] in memory and compares it to the committed file.
import 'dart:convert';
import 'dart:io';

/// JSON group path -> generated class name.
const List<(List<String>, String)> _groups = [
  (['color', 'light'], 'PwColorLight'),
  (['color', 'dark'], 'PwColorDark'),
  (['color', 'fixed'], 'PwColorFixed'),
  (['font', 'size'], 'PwFontSize'),
  (['space'], 'PwSpace'),
  (['radius'], 'PwRadius'),
  (['size'], 'PwSize'),
  (['motion'], 'PwMotion'),
];

const String _header = '''// GENERATED, do not edit.
// Source: design/tokens.json. Regenerate: dart run tool/gen_tokens.dart
// ignore_for_file: lines_longer_than_80_chars

import 'package:flutter/painting.dart';
''';

/// Returns the full text of tokens.g.dart for the given tokens.json text.
String generateTokens(String tokensJson) {
  final root = jsonDecode(tokensJson) as Map<String, Object?>;
  final out = StringBuffer(_header);
  for (final (path, className) in _groups) {
    Map<String, Object?> node = root;
    for (final segment in path) {
      node = node[segment]! as Map<String, Object?>;
    }
    final type = node[r'$type'] as String?;
    final entries = <(String, String, String?)>[];
    _collect(node, const [], type, entries);
    out
      ..writeln()
      ..writeln('/// Generated from `${path.join('.')}`.')
      ..writeln('abstract final class $className {');
    for (final (name, expr, description) in entries) {
      if (description != null) out.writeln('  /// $description');
      final dartType = expr.startsWith('Color(')
          ? 'Color'
          : expr.startsWith('Duration(')
              ? 'Duration'
              : 'double';
      out.writeln('  static const $dartType $name = $expr;');
    }
    out.writeln('}');
  }
  return out.toString();
}

void _collect(
  Map<String, Object?> node,
  List<String> prefix,
  String? inheritedType,
  List<(String, String, String?)> out,
) {
  for (final entry in node.entries) {
    if (entry.key.startsWith(r'$')) continue;
    final value = entry.value! as Map<String, Object?>;
    final path = [...prefix, entry.key];
    if (value.containsKey(r'$value')) {
      final type = (value[r'$type'] as String?) ?? inheritedType;
      out.add((
        _dartName(path),
        _expression(type, value[r'$value']! as String),
        value[r'$description'] as String?,
      ));
    } else {
      _collect(value, path, (value[r'$type'] as String?) ?? inheritedType, out);
    }
  }
}

/// bg.canvas -> bgCanvas; annotation.0 -> annotation0; 3 -> n3.
String _dartName(List<String> path) {
  final buffer = StringBuffer();
  for (var i = 0; i < path.length; i++) {
    final part = path[i];
    final isDigits = RegExp(r'^\d+$').hasMatch(part);
    if (i == 0) {
      buffer.write(isDigits ? 'n$part' : part);
    } else if (isDigits) {
      buffer.write(part);
    } else {
      buffer.write(part[0].toUpperCase() + part.substring(1));
    }
  }
  return buffer.toString();
}

String _expression(String? type, String raw) {
  switch (type) {
    case 'color':
      return _color(raw);
    case 'dimension':
      if (!raw.endsWith('px')) throw FormatException('Bad dimension: $raw');
      return '${int.parse(raw.substring(0, raw.length - 2))}.0';
    case 'duration':
      if (!raw.endsWith('ms')) throw FormatException('Bad duration: $raw');
      return 'Duration(milliseconds: ${int.parse(raw.substring(0, raw.length - 2))})';
  }
  throw FormatException('Unsupported token type $type for $raw');
}

/// #RRGGBB or #RRGGBBAA (CSS order) -> Color(0xAARRGGBB).
String _color(String raw) {
  final match = RegExp(r'^#([0-9A-Fa-f]{6})([0-9A-Fa-f]{2})?$').firstMatch(raw);
  if (match == null) throw FormatException('Bad colour: $raw');
  final rgb = match.group(1)!.toUpperCase();
  final alpha = (match.group(2) ?? 'FF').toUpperCase();
  return 'Color(0x$alpha$rgb)';
}

void main(List<String> args) {
  final source = File('../../design/tokens.json').readAsStringSync();
  File('lib/theme/tokens.g.dart').writeAsStringSync(generateTokens(source));
  stdout.writeln('Wrote lib/theme/tokens.g.dart');
}
