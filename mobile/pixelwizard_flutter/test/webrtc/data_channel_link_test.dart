import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:pixelwizard_flutter/protocol/protocol.dart';
import 'package:pixelwizard_flutter/webrtc/webrtc.dart';

import '../support/fake_rtc.dart';

NetworkMessage _big(int n) => NetworkMessage.of(
    MessageType.chatMessage, Uint8List.fromList(List.filled(n, 7)));

void main() {
  late FakeChannel ch;
  late List<NetworkMessage> got;
  late int closes;
  late DataChannelLink link;

  setUp(() {
    ch = FakeChannel('control');
    got = [];
    closes = 0;
    link = DataChannelLink(ch, onMessage: got.add, onClosed: () => closes++);
  });

  test('a small message is one chunk with header 0', () {
    link.send(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    expect(ch.sentChunks, hasLength(1));
    expect(ch.sentChunks.single[0], chunkLast);
    expect(ch.sentTypes, [MessageType.ping]);
  });

  test('a large message is chunked and round-trips through the reassembler', () async {
    final m = _big(40000);
    link.send(m);
    expect(ch.sentChunks.length, 3);
    expect(ch.sentChunks.first[0], chunkMore);
    expect(ch.sentChunks.last[0], chunkLast);
    expect(ch.sentChunks.every((c) => c.length <= maxChunkPayload + 1), isTrue);
    expect(ch.sent.single.data, m.data);

    ch.deliver(m);
    await settle();
    expect(got.single.data, m.data);
    expect(got.single.type, MessageType.chatMessage);
  });

  test('input types are refused on send', () {
    for (final t in [
      MessageType.mouseMove,
      MessageType.mouseClick,
      MessageType.keyPress,
      MessageType.keyRelease,
      MessageType.mouseButtonDown,
      MessageType.mouseButtonUp,
      MessageType.mouseWheel,
    ]) {
      expect(() => link.send(NetworkMessage.of(t, Uint8List(0))),
          throwsStateError);
    }
    expect(ch.sentChunks, isEmpty);
  });

  test('unknown types are skipped, not an error', () async {
    ch.deliver(NetworkMessage(
        typeValue: 250, timestampTicks: 1, data: Uint8List(2)));
    ch.deliver(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    await settle();
    expect(got.map((m) => m.type), [MessageType.ping]);
    expect(link.isClosed, isFalse);
  });

  test('a bad chunk header closes the link once', () async {
    ch.deliverRaw(Uint8List.fromList([9, 1, 2]));
    await settle();
    expect(link.isClosed, isTrue);
    expect(ch.closedByUs, isTrue);
    expect(closes, 1);
    ch.deliver(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    await settle();
    expect(got, isEmpty);
  });

  test('a frame with a bad inner length closes the link', () async {
    ch.deliverRaw(Uint8List.fromList([chunkLast, 1, 2, 3]));
    await settle();
    expect(link.isClosed, isTrue);
    expect(closes, 1);
  });

  test('remote close reports once; disconnect afterwards is harmless', () async {
    ch.remoteClose();
    await settle();
    expect(closes, 1);
    link.disconnect();
    expect(closes, 1);
  });

  test('send before the channel is open is dropped, not queued', () {
    final c = FakeChannel('control', open: false);
    final l = DataChannelLink(c, onMessage: (_) {});
    l.send(NetworkMessage.of(MessageType.ping, Uint8List(0)));
    expect(c.sentChunks, isEmpty);
  });
}
