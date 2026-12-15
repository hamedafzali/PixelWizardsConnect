import 'dart:async';
import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/session/session.dart';

void main() {
  test('no decider means deny', () async {
    expect(await ConsentGate().decide(), isFalse);
  });

  test('only an explicit true approves', () async {
    expect(await ConsentGate(decider: () async => true).decide(), isTrue);
    expect(await ConsentGate(decider: () async => false).decide(), isFalse);
    expect(await ConsentGate(decider: () async => null).decide(), isFalse);
  });

  test('a throw or a fault means deny', () async {
    expect(await ConsentGate(decider: () async => throw StateError('x')).decide(),
        isFalse);
    expect(
        await ConsentGate(decider: () => throw StateError('sync')).decide(),
        isFalse);
  });

  test('a timeout means deny', () async {
    final never = Completer<bool?>();
    final gate = ConsentGate(
        decider: () => never.future, timeout: const Duration(milliseconds: 20));
    expect(await gate.decide(), isFalse);
  });

  test('each call decides afresh (nothing is remembered)', () async {
    final answers = [true, false];
    final gate = ConsentGate(decider: () async => answers.removeAt(0));
    expect(await gate.decide(), isTrue);
    expect(await gate.decide(), isFalse);
  });

  test('the gate exposes no remember or auto-approve API', () {
    final src = File('lib/session/consent_gate.dart').readAsStringSync();
    final code = src
        .split('\n')
        .where((l) => !l.trimLeft().startsWith('///'))
        .join('\n');
    expect(RegExp(r'remember|autoApprove|alwaysAllow|trust', caseSensitive: false)
        .hasMatch(code), isFalse);
  });
}
