/// [SessionLink] over a WebRTC data channel, using the chunker and reassembler.
library;

import 'dart:async';
import 'dart:typed_data';

import '../protocol/protocol.dart';
import '../session/session.dart';
import 'ports.dart';

/// Carries [NetworkMessage]s over one data channel.
///
/// Safety rules:
/// * Outbound input types (20-26) are refused here too, as defence in depth:
///   the mobile client never sends remote input.
/// * Inbound: one [ChunkReassembler] per channel; any chunking or framing
///   violation closes the channel. Unknown message types are skipped.
/// * [disconnect] closes the channel and reports it once through [onClosed].
final class DataChannelLink implements SessionLink {
  DataChannelLink(
    this.channel, {
    required this.onMessage,
    this.onClosed,
  }) {
    _subs
      ..add(channel.messages.listen(_onData))
      ..add(channel.closed.listen((_) => _finish()));
  }

  final DataChannelPort channel;
  final void Function(NetworkMessage message) onMessage;

  /// Called once when the channel closed, by either side or by a violation.
  final void Function()? onClosed;

  final ChunkReassembler _reassembler = ChunkReassembler();
  final List<StreamSubscription<Object?>> _subs = [];
  bool _done = false;

  bool get isClosed => _done;

  @override
  void send(NetworkMessage message) {
    if (_done) return;
    if (isInputTypeValue(message.typeValue)) {
      throw StateError('input messages are never sent from a mobile client');
    }
    if (!channel.isOpen) return;
    for (final chunk in chunkMessage(message.encode())) {
      channel.send(chunk);
    }
  }

  @override
  void disconnect() {
    if (_done) return;
    try {
      channel.close();
    } on Object {
      // Closing is best effort; we are done either way.
    }
    _finish();
  }

  void _onData(Uint8List data) {
    if (_done) return;
    try {
      final frame = _reassembler.add(data);
      if (frame == null) return;
      final message = NetworkMessage.decode(frame);
      if (message.isUnknown) return;
      onMessage(message);
    } on ChunkingException {
      disconnect();
    } on InvalidDataException {
      disconnect();
    }
  }

  void _finish() {
    if (_done) return;
    _done = true;
    for (final s in _subs) {
      unawaited(s.cancel());
    }
    _subs.clear();
    onClosed?.call();
  }
}
