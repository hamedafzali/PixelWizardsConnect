import 'dart:typed_data';

import 'errors.dart';
import 'network_message.dart';

/// Maximum payload bytes per data-channel chunk (excluding the header byte).
const int maxChunkPayload = 16384;

/// Header byte: this chunk is the last of the message.
const int chunkLast = 0;

/// Header byte: more chunks follow.
const int chunkMore = 1;

/// Splits one encoded NetworkMessage frame into data-channel chunks:
/// `[1 header byte: 0 last, 1 more][<= 16384 bytes]`. An empty message is
/// rejected: it would produce a lone header byte, which the receiver treats as a
/// protocol violation.
List<Uint8List> chunkMessage(Uint8List frame) {
  if (frame.isEmpty) {
    throw const ChunkingException('cannot chunk an empty message');
  }
  final chunks = <Uint8List>[];
  for (var offset = 0; offset < frame.length; offset += maxChunkPayload) {
    final end = offset + maxChunkPayload < frame.length
        ? offset + maxChunkPayload
        : frame.length;
    final chunk = Uint8List(1 + end - offset);
    chunk[0] = end == frame.length ? chunkLast : chunkMore;
    chunk.setRange(1, chunk.length, frame, offset);
    chunks.add(chunk);
  }
  return chunks;
}

/// Reassembles chunks for ONE data channel (one reassembler per channel, never
/// shared). Any violation throws [ChunkingException]; the caller must then close
/// the connection, and this reassembler refuses further input.
final class ChunkReassembler {
  ChunkReassembler({this.maxMessageSize = maxFrameSize});

  final int maxMessageSize;
  final BytesBuilder _buffer = BytesBuilder(copy: false);
  bool _closed = false;

  bool get isClosed => _closed;

  /// Bytes buffered for the in-flight message.
  int get pendingBytes => _buffer.length;

  /// Feeds one chunk. Returns the complete frame when [chunk] was the last one,
  /// otherwise null.
  Uint8List? add(Uint8List chunk) {
    if (_closed) {
      throw const ChunkingException('channel already closed');
    }
    if (chunk.isEmpty) _fail('empty chunk has no header byte');
    final header = chunk[0];
    if (header != chunkLast && header != chunkMore) {
      _fail('bad chunk header byte $header');
    }
    if (_buffer.length + chunk.length - 1 > maxMessageSize) {
      _fail('reassembled message exceeds $maxMessageSize bytes');
    }
    _buffer.add(Uint8List.sublistView(chunk, 1));
    if (header == chunkMore) return null;
    final message = _buffer.takeBytes();
    if (message.isEmpty) _fail('empty message');
    return message;
  }

  Never _fail(String why) {
    _closed = true;
    _buffer.clear();
    throw ChunkingException(why);
  }
}
