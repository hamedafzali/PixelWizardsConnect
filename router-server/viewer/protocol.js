// Message type values, Hello/HelloRejected, StreamFrame and ScreenDelta (docs/PROTOCOL.md).
import { ProtocolError } from './framing.js';

export const MessageType = Object.freeze({
  Disconnect: 6,
  ScreenDelta: 10,
  FullScreen: 11,
  ScreenSize: 12,
  Ping: 30,
  Pong: 31,
  Handshake: 40,
  HandshakeOk: 41,
  HandshakeFailed: 42,
  Hello: 70,
  HelloAck: 71,
  HelloRejected: 72,
  StreamFrame: 80,
  AnnotationOp: 90,
  FreezeFrame: 91,
  BookmarkOp: 100,
  TimelineMarker: 101,
  AiConsentRequest: 110,
  AiConsentDecision: 111,
  AiConsentRevoked: 112,
  AiContext: 113,
  AiSummaryOffer: 114,
});

export const PROTOCOL_VERSION = 2;
export const PeerRole = Object.freeze({ Full: 1, ShareOnly: 2 });
export const Codecs = Object.freeze({ None: 0, Jpeg: 1, H264: 2 });
export const Features = Object.freeze({ Annotations: 1, FreezeFrame: 2, Bookmarks: 4, AiCopilot: 8 });
export const HelloRejectReason = Object.freeze({ VersionMismatch: 1, IncompatibleCapabilities: 2 });
export const StreamKind = Object.freeze({ Screen: 1, Camera: 2, Overlay: 3 });

/** Bounds-checked little-endian reader. Every read past the end throws ProtocolError. */
export class Reader {
  constructor(bytes) {
    this.bytes = bytes;
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
    this.pos = 0;
  }
  get remaining() {
    return this.bytes.length - this.pos;
  }
  _need(n) {
    if (n < 0 || n > this.remaining) throw new ProtocolError(`need ${n} byte(s), ${this.remaining} remain`);
  }
  u8() { this._need(1); return this.view.getUint8(this.pos++); }
  u16() { this._need(2); const v = this.view.getUint16(this.pos, true); this.pos += 2; return v; }
  u32() { this._need(4); const v = this.view.getUint32(this.pos, true); this.pos += 4; return v; }
  i32() { this._need(4); const v = this.view.getInt32(this.pos, true); this.pos += 4; return v; }
  i64() { this._need(8); const v = this.view.getBigInt64(this.pos, true); this.pos += 8; return v; }
  f32() { this._need(4); const v = this.view.getFloat32(this.pos, true); this.pos += 4; return v; }
  take(n) {
    this._need(n);
    const out = this.bytes.subarray(this.pos, this.pos + n);
    this.pos += n;
    return out;
  }
}

/** Hello / HelloAck: 4 bytes, plus the optional 5th Features byte. Reserved Features bits 4-7 are ignored. */
export function encodeHello({ protocolVersion = PROTOCOL_VERSION, role = PeerRole.Full, codecs, maxConcurrentStreams = 1, features = 0 }) {
  // The Features byte is written only when non-zero after masking (matches the C# encoder).
  const out = new Uint8Array(features === undefined || features === null || (features & 0x0f) === 0 ? 4 : 5);
  out[0] = protocolVersion;
  out[1] = role;
  out[2] = codecs;
  out[3] = maxConcurrentStreams;
  if (out.length === 5) out[4] = features & 0x0f;
  return out;
}

export function decodeHello(data) {
  const r = new Reader(data);
  const hello = { protocolVersion: r.u8(), role: r.u8(), codecs: r.u8(), maxConcurrentStreams: r.u8(), features: 0 };
  if (r.remaining >= 1) hello.features = r.u8() & 0x0f;
  return hello;
}

const MAX_REJECT_MESSAGE_BYTES = 4096;

export function decodeHelloRejected(data) {
  const r = new Reader(data);
  const reason = r.u8();
  const length = r.i32();
  if (length < 0 || length > r.remaining) throw new ProtocolError('HelloRejected message length overruns the buffer');
  const text = new TextDecoder('utf-8', { fatal: false }).decode(r.take(Math.min(length, MAX_REJECT_MESSAGE_BYTES)));
  return { reason, message: text };
}

// Hostile-input caps for decoded images: a JPEG can claim any dimensions.
export const MAX_IMAGE_BYTES = 32 * 1024 * 1024;
export const MAX_REGION_SIDE = 16384;

function checkRegion(x, y, width, height) {
  if (x < 0 || y < 0 || width <= 0 || height <= 0 || width > MAX_REGION_SIDE || height > MAX_REGION_SIDE
    || x + width > MAX_REGION_SIDE * 2 || y + height > MAX_REGION_SIDE * 2) {
    throw new ProtocolError('image region out of range');
  }
}

/** ScreenDelta (10): [x][y][w][h][len][image], int32 LE. */
export function decodeScreenDelta(data) {
  const r = new Reader(data);
  const x = r.i32(), y = r.i32(), width = r.i32(), height = r.i32();
  const length = r.i32();
  if (length < 0 || length > r.remaining) throw new ProtocolError('ScreenDelta image length overruns the buffer');
  if (length > MAX_IMAGE_BYTES) throw new ProtocolError('ScreenDelta image too large');
  checkRegion(x, y, width, height);
  return { x, y, width, height, image: r.take(length) };
}

/** StreamFrame (80): [streamId][kind][seq u32][ticks i64][x][y][w][h][len][image]. */
export function decodeStreamFrame(data) {
  const r = new Reader(data);
  const streamId = r.u8();
  const kind = r.u8();
  const sequence = r.u32();
  const captureTicks = r.i64();
  const x = r.i32(), y = r.i32(), width = r.i32(), height = r.i32();
  const length = r.i32();
  if (length < 0 || length > r.remaining) throw new ProtocolError('StreamFrame image length overruns the buffer');
  if (length > MAX_IMAGE_BYTES) throw new ProtocolError('StreamFrame image too large');
  checkRegion(x, y, width, height);
  return { streamId, kind, sequence, captureTicks, x, y, width, height, image: r.take(length) };
}

/** FrameRef (6 bytes): [streamId][refKind][value u32]. RefKind 1 = StreamFrame sequence, 2 = RTP timestamp. */
export const RefKind = Object.freeze({ StreamFrameSequence: 1, RtpTimestamp: 2 });

export function writeFrameRef(view, offset, ref) {
  view.setUint8(offset, ref.streamId & 0xff);
  view.setUint8(offset + 1, ref.refKind & 0xff);
  view.setUint32(offset + 2, ref.value >>> 0, true);
}

export function readFrameRef(reader) {
  return { streamId: reader.u8(), refKind: reader.u8(), value: reader.u32() };
}

/** Does this browser decode H.264? Used for the Hello Codecs byte. */
export function browserCanDecodeH264(receiver = globalThis.RTCRtpReceiver) {
  try {
    const caps = receiver?.getCapabilities?.('video');
    return !!caps?.codecs?.some((c) => /^video\/h264$/i.test(c.mimeType));
  } catch {
    return false;
  }
}

/** `ai` adds the AiCopilot bit; it is set only when the operator configured an AI origin for this server. */
export function buildViewerHello({ h264, ai = false }) {
  return encodeHello({
    protocolVersion: PROTOCOL_VERSION,
    role: PeerRole.Full,
    codecs: h264 ? Codecs.Jpeg | Codecs.H264 : Codecs.Jpeg,
    maxConcurrentStreams: 1,
    features: Features.Annotations | Features.FreezeFrame | Features.Bookmarks | (ai ? Features.AiCopilot : 0),
  });
}
