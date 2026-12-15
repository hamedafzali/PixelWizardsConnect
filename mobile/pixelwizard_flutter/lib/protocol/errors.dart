/// Typed failures for the wire protocol (docs/PROTOCOL.md, "Security posture").
///
/// The three outcomes of receiving a frame must never be collapsed:
///  * [FramingException]      - stream sync lost (bad outer length). Fatal.
///  * [InvalidDataException]  - well-framed but malformed contents, including an
///                              inner length that overruns the buffer. Fatal for
///                              the NetworkMessage frame itself; a malformed
///                              collaboration payload is dropped by the session.
///  * unknown message type    - NOT an error: the decoder returns a message whose
///                              `type` is null and the receiver skips it.
library;

/// Base class for every protocol failure.
class ProtocolException implements Exception {
  const ProtocolException(this.message);

  final String message;

  @override
  String toString() => '$runtimeType: $message';
}

/// The outer length is zero, negative or absurd: stream sync is lost and the
/// connection is unrecoverable.
class FramingException extends ProtocolException {
  const FramingException(super.message);
}

/// Bytes are well-framed but malformed: short buffer, a declared length that is
/// negative or exceeds what remains or its stated maximum, a bad enum, an
/// out-of-range value, invalid UTF-8, or trailing bytes.
class InvalidDataException extends ProtocolException {
  const InvalidDataException(super.message);
}

/// A data-channel chunk violated the chunking rules (bad header byte, empty
/// message, or a reassembled frame over the cap). The caller must close the
/// connection.
class ChunkingException extends ProtocolException {
  const ChunkingException(super.message);
}
