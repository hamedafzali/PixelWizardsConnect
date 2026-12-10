// NetworkMessage framing and WebRTC data-channel chunking (docs/PROTOCOL.md).
// Every byte here comes from the peer and is treated as hostile: lengths are bounds-checked and
// nothing is allocated from an unchecked number.

export class ProtocolError extends Error {
  constructor(message) {
    super(message);
    this.name = 'ProtocolError';
  }
}

export const CHUNK_SIZE = 16384;
export const MAX_FRAME_SIZE = 64 * 1024 * 1024;
export const NETWORK_HEADER_SIZE = 13; // type(1) + timestamp(8) + inner length(4)

// DateTime.Ticks (100 ns) at the Unix epoch.
const UNIX_EPOCH_TICKS = 621355968000000000n;

export function nowTicks() {
  return UNIX_EPOCH_TICKS + BigInt(Date.now()) * 10000n;
}

/** Serialize one NetworkMessage: [type][8-byte LE timestamp][4-byte LE length][data]. */
export function encodeMessage(type, data = new Uint8Array(0), ticks = nowTicks()) {
  if (!Number.isInteger(type) || type < 0 || type > 255) throw new RangeError('message type out of range');
  const out = new Uint8Array(NETWORK_HEADER_SIZE + data.length);
  const view = new DataView(out.buffer);
  out[0] = type;
  view.setBigInt64(1, BigInt.asIntN(64, ticks), true);
  view.setInt32(9, data.length, true);
  out.set(data, NETWORK_HEADER_SIZE);
  return out;
}

/** Parse one reassembled frame. Throws ProtocolError on a short buffer or a length that overruns it. */
export function decodeMessage(frame) {
  if (!(frame instanceof Uint8Array)) throw new TypeError('frame must be a Uint8Array');
  if (frame.length < NETWORK_HEADER_SIZE) throw new ProtocolError('NetworkMessage shorter than its header');
  const view = new DataView(frame.buffer, frame.byteOffset, frame.byteLength);
  const length = view.getInt32(9, true);
  const remaining = frame.length - NETWORK_HEADER_SIZE;
  if (length < 0 || length > remaining) {
    throw new ProtocolError(`NetworkMessage declared ${length} byte(s) but ${remaining} remain`);
  }
  return {
    type: frame[0],
    timestamp: view.getBigInt64(1, true),
    data: frame.subarray(NETWORK_HEADER_SIZE, NETWORK_HEADER_SIZE + length),
  };
}

/**
 * Split one frame into data-channel messages: a 1-byte header (0 = last, 1 = more follow) plus at
 * most CHUNK_SIZE bytes of the frame. An empty frame is one message holding just header 0.
 */
export function chunkFrame(frame, chunkSize = CHUNK_SIZE) {
  const chunks = [];
  let offset = 0;
  do {
    const end = Math.min(offset + chunkSize, frame.length);
    const chunk = new Uint8Array(1 + (end - offset));
    chunk[0] = end >= frame.length ? 0 : 1;
    chunk.set(frame.subarray(offset, end), 1);
    chunks.push(chunk);
    offset = end;
  } while (offset < frame.length);
  return chunks;
}

/**
 * Reassembles one channel's chunks into frames. Each data channel owns its own instance, so
 * interleaving across channels cannot mix bodies. A reassembled frame over the cap throws
 * ProtocolError and the caller must close the connection.
 */
export class Reassembler {
  constructor(maxFrameSize = MAX_FRAME_SIZE) {
    this.maxFrameSize = maxFrameSize;
    this._parts = [];
    this._size = 0;
  }

  /** @returns {Uint8Array | null} the finished frame when this was the last chunk, else null. */
  push(message) {
    if (!(message instanceof Uint8Array)) throw new TypeError('message must be a Uint8Array');
    if (message.length < 1) return null; // an empty message carries nothing, not even a header
    const more = message[0] !== 0; // same reading as the host: anything but 0 means more follows
    const bodyLength = message.length - 1;
    if (this._size + bodyLength > this.maxFrameSize) {
      this.reset();
      throw new ProtocolError('reassembled frame exceeds the size cap');
    }
    if (bodyLength > 0) {
      this._parts.push(message.subarray(1));
      this._size += bodyLength;
    }
    if (more) return null;
    const frame = new Uint8Array(this._size);
    let at = 0;
    for (const part of this._parts) {
      frame.set(part, at);
      at += part.length;
    }
    this.reset();
    return frame;
  }

  get pendingBytes() {
    return this._size;
  }

  reset() {
    this._parts = [];
    this._size = 0;
  }
}
