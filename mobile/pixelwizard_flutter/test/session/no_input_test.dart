import 'dart:io';

import 'package:flutter_test/flutter_test.dart';

/// Input types 20-26 (mouse and key) must never be built or sent by this app.
/// Only the protocol's type table may name them.
void main() {
  final allowed = {'lib/protocol/message_type.dart'};
  final files = Directory('lib')
      .listSync(recursive: true)
      .whereType<File>()
      .where((f) => f.path.endsWith('.dart') && !allowed.contains(f.path))
      .toList();

  String code(File f) => f
      .readAsLinesSync()
      .where((l) => !l.trimLeft().startsWith('//'))
      .join('\n');

  test('the scan sees the library', () {
    expect(files.length, greaterThan(20));
  });

  test('no encoder or constructor names an input message type', () {
    final names = RegExp(
        r'MessageType\.(mouseMove|mouseClick|keyPress|keyRelease|mouseButtonDown|mouseButtonUp|mouseWheel)\b');
    final numeric = RegExp(r'typeValue:\s*(2[0-6])\b');
    final offenders = [
      for (final f in files)
        if (names.hasMatch(code(f)) || numeric.hasMatch(code(f))) f.path,
    ];
    expect(offenders, isEmpty);
  });

  test('no session API is named after input', () {
    final sessionFiles = files.where((f) => f.path.startsWith('lib/session/'));
    final api = RegExp(r'\b(send|build|encode)(Mouse|Key|Input|Click|Wheel)\w*',
        caseSensitive: false);
    expect([for (final f in sessionFiles) if (api.hasMatch(code(f))) f.path],
        isEmpty);
  });
}
