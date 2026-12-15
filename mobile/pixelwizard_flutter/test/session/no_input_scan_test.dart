import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/session/session.dart';

import 'fakes.dart';

/// Complements no_input_test.dart: a whole-of-lib scan for ways to BUILD message
/// types 20-26, plus a runtime sweep of what an approved host does with them.
void main() {
  final libFiles = Directory('lib')
      .listSync(recursive: true)
      .whereType<File>()
      .where((f) => f.path.endsWith('.dart'))
      .toList();

  String code(File f) => f
      .readAsLinesSync()
      .map((l) {
        final i = l.indexOf('//');
        return i < 0 ? l : l.substring(0, i);
      })
      .join('\n');

  bool isTable(File f) => f.path == 'lib/protocol/message_type.dart';

  test('the scan sees the library', () {
    expect(libFiles.length, greaterThan(20));
  });

  test('only the type table names the input enum values', () {
    final names = RegExp(
      r'\b(mouseMove|mouseClick|keyPress|keyRelease|mouseButtonDown|mouseButtonUp|mouseWheel)\b',
    );
    final offenders = [
      for (final f in libFiles)
        if (!isTable(f) && names.hasMatch(code(f))) f.path,
    ];
    expect(offenders, isEmpty);
  });

  test('no construction path takes a raw type byte outside the codec', () {
    // NetworkMessage(...) with a raw typeValue, or MessageType.fromValue, is the
    // only way to mint an input type from a number. `typeValue:` is the named
    // argument every construction needs; a bare read of `.typeValue` (such as
    // the link's send-side guard that refuses input types) builds nothing.
    final raw = RegExp(r'NetworkMessage\s*\(|MessageType\.fromValue|typeValue\s*:');
    final allowed = {
      'lib/protocol/network_message.dart',
      'lib/protocol/message_type.dart',
    };
    final offenders = [
      for (final f in libFiles)
        if (!allowed.contains(f.path) && raw.hasMatch(code(f))) f.path,
    ];
    expect(offenders, isEmpty);
  });

  test(
    'no integer literal 20..26 is used as a message type anywhere in lib/',
    () {
      final literal = RegExp(
        r'(type(Value)?\s*[:=]=?\s*|\bu8\(\s*|\bfromValue\(\s*|case\s+)(2[0-6])\b',
      );
      final offenders = [
        for (final f in libFiles)
          if (!isTable(f) && literal.hasMatch(code(f))) f.path,
      ];
      expect(offenders, isEmpty);
    },
  );

  test('session code builds only the types it is allowed to', () {
    final used = <String>{};
    final re = RegExp(r'MessageType\.(\w+)');
    for (final f in libFiles.where((f) => f.path.startsWith('lib/session/'))) {
      for (final m in re.allMatches(code(f))) {
        used.add(m.group(1)!);
      }
    }
    expect(used, {
      'annotationOp',
      'freezeFrame',
      'bookmarkOp',
      'timelineMarker',
      'hello',
      'helloAck',
      'helloRejected',
      'handshake',
      'handshakeOk',
      'handshakeFailed',
      'streamFrame',
    });
    for (final name in used) {
      expect(MessageType.values.byName(name).isInput, isFalse, reason: name);
    }
  });

  test('every input type is classified as input and as control-plane', () {
    final inputs = [
      for (final t in MessageType.values)
        if (t.isInput) t,
    ];
    expect(inputs.map((t) => t.value).toList()..sort(), [
      20,
      21,
      22,
      23,
      24,
      25,
      26,
    ]);
    expect(inputs.every((t) => !t.isCollaboration && !t.isAi), isTrue);
    for (var v = 0; v < 256; v++) {
      expect(isInputTypeValue(v), v >= 20 && v <= 26, reason: '$v');
    }
  });

  group('an approved host drops input', () {
    HostSessionCore approvedHost(FakeLink link) {
      final h = HostSessionCore(link: link, secret: secret)
        ..onConnected()
        ..onMessage(helloMsg())
        ..onMessage(handshakeMsg());
      expect(h.approve(), isTrue);
      return h;
    }

    test(
      'types 20-26 with realistic payloads: no reply, no state, no hang-up',
      () {
        final link = FakeLink();
        final h = approvedHost(link);
        final sent = link.sent.length;
        for (var v = 20; v <= 26; v++) {
          for (final payload in [
            Uint8List(0),
            Uint8List.fromList([1, 2, 3, 4, 5, 6, 7, 8]),
            Uint8List(4096),
          ]) {
            h.onMessage(
              NetworkMessage(typeValue: v, timestampTicks: 1, data: payload),
            );
          }
        }
        expect(link.sent.length, sent);
        expect(link.disconnects, 0);
        expect(h.approved, isTrue);
        expect(h.collab.endpoint.annotations.count, 0);
        expect(h.collab.endpoint.rejectedCount, 0);
      },
    );

    test('a sweep of all 256 type bytes only ever reaches collaboration', () {
      final link = FakeLink();
      final h = approvedHost(link);
      final sent = link.sent.length;
      for (var v = 0; v < 256; v++) {
        final t = MessageType.fromValue(v);
        if (t != null && t.isCollaboration) continue;
        h.onMessage(
          NetworkMessage(typeValue: v, timestampTicks: 0, data: Uint8List(3)),
        );
      }
      expect(link.sent.length, sent, reason: 'nothing is sent in reply');
      expect(link.disconnects, 0);
      expect(h.approved, isTrue);
    });

    test('input is dropped before approval too (and in every phase)', () {
      final link = FakeLink();
      final h = HostSessionCore(link: link, secret: secret);
      for (var v = 20; v <= 26; v++) {
        h.onMessage(
          NetworkMessage(typeValue: v, timestampTicks: 0, data: Uint8List(0)),
        );
      }
      expect(link.sent, isEmpty);
      h.onConnected();
      h.onMessage(helloMsg());
      h.onMessage(handshakeMsg());
      for (var v = 20; v <= 26; v++) {
        h.onMessage(
          NetworkMessage(typeValue: v, timestampTicks: 0, data: Uint8List(0)),
        );
      }
      expect(h.phase, HostPhase.awaitingApproval);
    });

    test('the host never advertises or sends input-capable role', () {
      expect(HostSessionCore.localHello.role, PeerRole.shareOnly);
      expect(ViewerSessionCore.localHello.role, PeerRole.shareOnly);
    });

    test('the viewer never forwards input types to its media callback', () {
      final link = FakeLink();
      final media = <NetworkMessage>[];
      final v = ViewerSessionCore(
        link: link,
        secret: secret,
        onMedia: media.add,
      );
      v.onConnected();
      v.onMessage(helloMsg(type: MessageType.helloAck));
      v.onMessage(empty(MessageType.handshakeOk));
      final sent = link.sent.length;
      for (var t = 20; t <= 26; t++) {
        v.onMessage(
          NetworkMessage(typeValue: t, timestampTicks: 0, data: Uint8List(0)),
        );
      }
      expect(media, isEmpty);
      expect(link.sent.length, sent);
      expect(link.disconnects, 0);
    });
  });
}
