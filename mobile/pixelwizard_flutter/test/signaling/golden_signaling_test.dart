import 'dart:convert';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/signaling/signaling.dart';

const _dir = '../../router-server/testdata/signaling';

void main() {
  final files = Directory(_dir)
      .listSync()
      .whereType<File>()
      .where((f) => f.path.endsWith('.json'))
      .toList()
    ..sort((a, b) => a.path.compareTo(b.path));

  test('all 14 router vectors are present', () {
    expect(files.length, 14);
  });

  for (final f in files) {
    final name = f.path.split('/').last;
    test('$name parses and re-serialises to the same JSON value', () {
      final text = f.readAsStringSync();
      final message = parseSignal(text);
      expect(message, isNotNull, reason: 'type must be known');
      expect(message!.toJson(), jsonDecode(text));
      // And the encoded string parses back to the same thing.
      expect(jsonDecode(message.encode()), jsonDecode(text));
    });
  }

  test('fixture types map to the expected classes', () {
    SignalMessage parse(String file) =>
        parseSignal(File('$_dir/$file').readAsStringSync())!;
    expect(parse('registered.json'), isA<SignalRegistered>());
    expect((parse('registered.json') as SignalRegistered).code, 'K7Q2MX');
    expect(parse('joined.json'), isA<SignalJoined>());
    expect((parse('joined.json') as SignalJoined).turn!.urls.length, 2);
    expect(parse('joined.json') as SignalJoined, isA<SignalJoined>());
    expect((parse('joined.json') as SignalJoined).rejoinToken, isNull);
    expect(parse('error.json'), isA<SignalError>());
    expect((parse('candidate.json') as SignalCandidate).sdpMLineIndex, 0);
    expect(parse('end-of-candidates.json'), isA<SignalEndOfCandidates>());
  });
}
