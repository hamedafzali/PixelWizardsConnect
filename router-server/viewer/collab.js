// AnnotationOp (90), FreezeFrame (91), BookmarkOp (100), TimelineMarker (101) and AI (110-114) codecs,
// exactly per docs/PROTOCOL.md "Collaboration and AI messages". Little-endian throughout.
// Decoders treat every byte as hostile.
import { ProtocolError } from './framing.js';
import { Reader, readFrameRef, writeFrameRef } from './protocol.js';

export const AuthorRole = Object.freeze({ Host: 1, Viewer: 2 });
export const AnnotationOpKind = Object.freeze({ Add: 1, Update: 2, Remove: 3, ClearAll: 4 });
export const Shape = Object.freeze({ Stroke: 1, Arrow: 2, Rectangle: 3, Ellipse: 4, Text: 5, Laser: 6 });
export const BookmarkOpKind = Object.freeze({ Add: 1, Update: 2, Remove: 3 });
export const AnnotationFlags = Object.freeze({ HasPose: 1, Ephemeral: 2 });

export const MAX_POINTS = 4096;
export const MAX_TEXT_BYTES = 480;
export const MAX_TEXT_CHARS = 120;
export const MAX_LABEL_BYTES = 320;
export const MAX_LABEL_CHARS = 80;
export const MAX_NOTE_BYTES = 8000;
export const MAX_NOTE_CHARS = 2000;
export const COLOR_COUNT = 6;
export const POSE_BYTES = 80;
export const ID_BYTES = 16;

const encoder = new TextEncoder();
const decoder = new TextDecoder('utf-8', { fatal: true });

/** Characters as the user sees them (code points), which is how the 120/80/2000 limits are counted. */
export function charCount(text) {
  let n = 0;
  for (const _ of text) n++; // eslint-disable-line no-unused-vars
  return n;
}

function checkId(id) {
  if (!(id instanceof Uint8Array) || id.length !== ID_BYTES) throw new RangeError('id must be 16 bytes');
}

function readRef(r, allowZero = false) {
  const ref = readFrameRef(r);
  const zero = ref.streamId === 0 && ref.refKind === 0 && ref.value === 0;
  if (ref.refKind !== 1 && ref.refKind !== 2 && !(allowZero && zero)) throw new ProtocolError('unknown FrameRef kind');
  return ref;
}

function noTrailing(r) {
  if (r.remaining !== 0) throw new ProtocolError('trailing bytes');
}

function decodeText(bytes, maxBytes, maxChars, what) {
  if (bytes.length > maxBytes) throw new ProtocolError(`${what} too long`);
  let text;
  try {
    text = decoder.decode(bytes);
  } catch {
    throw new ProtocolError(`${what} is not valid UTF-8`);
  }
  if (charCount(text) > maxChars) throw new ProtocolError(`${what} has too many characters`);
  return text;
}

export function newId() {
  const id = new Uint8Array(ID_BYTES);
  crypto.getRandomValues(id);
  return id;
}

export function idToHex(id) {
  let s = '';
  for (const b of id) s += b.toString(16).padStart(2, '0');
  return s;
}

// ── AnnotationOp ─────────────────────────────────────────────────────────────

/**
 * @param {{op:number,id?:Uint8Array,authorRole?:number,frameRef?:{streamId:number,refKind:number,value:number},
 *   shape?:number,colorIndex?:number,widthPx?:number,flags?:number,points?:{x:number,y:number}[],text?:string}} a
 */
export function encodeAnnotationOp(a) {
  if (a.op === AnnotationOpKind.ClearAll) return Uint8Array.of(AnnotationOpKind.ClearAll);
  checkId(a.id);
  if (a.op === AnnotationOpKind.Remove) {
    const out = new Uint8Array(1 + ID_BYTES);
    out[0] = AnnotationOpKind.Remove;
    out.set(a.id, 1);
    return out;
  }
  if (a.op !== AnnotationOpKind.Add && a.op !== AnnotationOpKind.Update) throw new RangeError('unknown annotation op');
  if (a.shape < Shape.Stroke || a.shape > Shape.Laser) throw new RangeError('unknown shape');
  if (!(a.colorIndex >= 0 && a.colorIndex < COLOR_COUNT)) throw new RangeError('colorIndex out of range');
  const flags = a.flags ?? 0;
  if ((flags & ~(AnnotationFlags.HasPose | AnnotationFlags.Ephemeral)) !== 0) throw new RangeError('unknown flag bits');
  if (flags & AnnotationFlags.HasPose) throw new RangeError('pose is not supported by this viewer');
  const points = a.points ?? [];
  if (points.length > MAX_POINTS) throw new RangeError('too many points');
  if (a.shape === Shape.Text && points.length !== 1) throw new RangeError('text needs exactly one anchor point');
  if (a.shape === Shape.Laser && points.length < 1) throw new RangeError('laser needs a point');
  for (const p of points) {
    if (!(p.x >= 0 && p.x <= 1 && p.y >= 0 && p.y <= 1)) throw new RangeError('point outside 0..1');
  }
  const text = a.text ?? '';
  if (a.shape !== Shape.Text && text.length > 0) throw new RangeError('text only on the text shape');
  const textBytes = encoder.encode(text);
  if (textBytes.length > MAX_TEXT_BYTES || charCount(text) > MAX_TEXT_CHARS) throw new RangeError('text too long');

  const size = 1 + ID_BYTES + 1 + 6 + 4 + 2 + points.length * 8 + 2 + textBytes.length;
  const out = new Uint8Array(size);
  const view = new DataView(out.buffer);
  let o = 0;
  out[o++] = a.op;
  out.set(a.id, o); o += ID_BYTES;
  out[o++] = a.authorRole;
  writeFrameRef(view, o, a.frameRef); o += 6;
  out[o++] = a.shape;
  out[o++] = a.colorIndex;
  out[o++] = a.widthPx;
  out[o++] = flags;
  view.setUint16(o, points.length, true); o += 2;
  for (const p of points) {
    view.setFloat32(o, p.x, true); o += 4;
    view.setFloat32(o, p.y, true); o += 4;
  }
  view.setUint16(o, textBytes.length, true); o += 2;
  out.set(textBytes, o);
  return out;
}

/** Decode an AnnotationOp from the peer. Throws ProtocolError on anything malformed. */
export function decodeAnnotationOp(data) {
  const r = new Reader(data);
  const op = r.u8();
  if (op === AnnotationOpKind.ClearAll) { noTrailing(r); return { op }; }
  if (op !== AnnotationOpKind.Add && op !== AnnotationOpKind.Update && op !== AnnotationOpKind.Remove) {
    throw new ProtocolError('unknown annotation op');
  }
  const id = r.take(ID_BYTES).slice();
  if (op === AnnotationOpKind.Remove) { noTrailing(r); return { op, id }; }
  const authorRole = r.u8();
  if (authorRole !== AuthorRole.Host && authorRole !== AuthorRole.Viewer) throw new ProtocolError('bad authorRole');
  const frameRef = readRef(r);
  const shape = r.u8();
  if (shape < Shape.Stroke || shape > Shape.Laser) throw new ProtocolError('unknown shape');
  const colorIndex = r.u8();
  if (colorIndex >= COLOR_COUNT) throw new ProtocolError('colorIndex out of range');
  const widthPx = r.u8();
  const flags = r.u8();
  if ((flags & ~3) !== 0) throw new ProtocolError('reserved flag bits set');
  if (flags & AnnotationFlags.HasPose) r.take(POSE_BYTES);
  const pointCount = r.u16();
  if (pointCount > MAX_POINTS) throw new ProtocolError('too many points');
  if (pointCount * 8 > r.remaining) throw new ProtocolError('points overrun the buffer');
  const points = [];
  for (let i = 0; i < pointCount; i++) {
    const x = r.f32(), y = r.f32();
    if (!(x >= 0 && x <= 1 && y >= 0 && y <= 1)) throw new ProtocolError('point outside 0..1');
    points.push({ x, y });
  }
  const textLen = r.u16();
  if (textLen > r.remaining) throw new ProtocolError('text overruns the buffer');
  const text = decodeText(r.take(textLen), MAX_TEXT_BYTES, MAX_TEXT_CHARS, 'annotation text');
  if (shape === Shape.Text && pointCount !== 1) throw new ProtocolError('text needs one anchor');
  if (shape === Shape.Laser && pointCount < 1) throw new ProtocolError('laser needs a point');
  if (shape !== Shape.Text && textLen !== 0) throw new ProtocolError('text on a non-text shape');
  noTrailing(r);
  return { op, id, authorRole, frameRef, shape, colorIndex, widthPx, flags, points, text };
}

// ── FreezeFrame ──────────────────────────────────────────────────────────────

/** [state][FrameRef 6][initiatorRole], 8 bytes. For state 0 the FrameRef is zero-filled. */
export function encodeFreezeFrame({ state, frameRef, initiatorRole }) {
  if (state !== 0 && state !== 1) throw new RangeError('state must be 0 or 1');
  const out = new Uint8Array(8);
  const view = new DataView(out.buffer);
  out[0] = state;
  if (state === 1) writeFrameRef(view, 1, frameRef);
  out[7] = initiatorRole;
  return out;
}

export function decodeFreezeFrame(data) {
  if (data.length !== 8) throw new ProtocolError('FreezeFrame is not 8 bytes');
  const r = new Reader(data);
  const state = r.u8();
  if (state !== 0 && state !== 1) throw new ProtocolError('bad freeze state');
  const frameRef = readRef(r, state === 0);
  const initiatorRole = r.u8();
  if (initiatorRole !== AuthorRole.Host && initiatorRole !== AuthorRole.Viewer) throw new ProtocolError('bad initiatorRole');
  return { state, frameRef: state === 1 ? frameRef : null, initiatorRole };
}

// ── BookmarkOp ───────────────────────────────────────────────────────────────

export function encodeBookmarkOp(b) {
  if (b.op === BookmarkOpKind.Remove) {
    checkId(b.id);
    const out = new Uint8Array(1 + ID_BYTES);
    out[0] = BookmarkOpKind.Remove;
    out.set(b.id, 1);
    return out;
  }
  if (b.op !== BookmarkOpKind.Add && b.op !== BookmarkOpKind.Update) throw new RangeError('unknown bookmark op');
  checkId(b.id);
  const label = encoder.encode(b.label ?? '');
  const note = encoder.encode(b.note ?? '');
  if (label.length > MAX_LABEL_BYTES || charCount(b.label ?? '') > MAX_LABEL_CHARS) throw new RangeError('label too long');
  if (note.length > MAX_NOTE_BYTES || charCount(b.note ?? '') > MAX_NOTE_CHARS) throw new RangeError('note too long');
  const out = new Uint8Array(1 + ID_BYTES + 6 + 1 + 8 + 2 + label.length + 2 + note.length);
  const view = new DataView(out.buffer);
  let o = 0;
  out[o++] = b.op;
  out.set(b.id, o); o += ID_BYTES;
  writeFrameRef(view, o, b.frameRef); o += 6;
  out[o++] = b.authorRole;
  view.setBigInt64(o, BigInt.asIntN(64, b.utcTicks), true); o += 8;
  view.setUint16(o, label.length, true); o += 2;
  out.set(label, o); o += label.length;
  view.setUint16(o, note.length, true); o += 2;
  out.set(note, o);
  return out;
}

export function decodeBookmarkOp(data) {
  const r = new Reader(data);
  const op = r.u8();
  if (op !== BookmarkOpKind.Add && op !== BookmarkOpKind.Update && op !== BookmarkOpKind.Remove) {
    throw new ProtocolError('unknown bookmark op');
  }
  const id = r.take(ID_BYTES).slice();
  if (op === BookmarkOpKind.Remove) { noTrailing(r); return { op, id }; }
  const frameRef = readRef(r);
  const authorRole = r.u8();
  if (authorRole !== AuthorRole.Host && authorRole !== AuthorRole.Viewer) throw new ProtocolError('bad authorRole');
  const utcTicks = r.i64();
  const labelLen = r.u16();
  if (labelLen > r.remaining) throw new ProtocolError('label overruns the buffer');
  const label = decodeText(r.take(labelLen), MAX_LABEL_BYTES, MAX_LABEL_CHARS, 'bookmark label');
  const noteLen = r.u16();
  if (noteLen > r.remaining) throw new ProtocolError('note overruns the buffer');
  const note = decodeText(r.take(noteLen), MAX_NOTE_BYTES, MAX_NOTE_CHARS, 'bookmark note');
  noTrailing(r);
  return { op, id, frameRef, authorRole, utcTicks, label, note };
}

// ── TimelineMarker (101) ─────────────────────────────────────────────────────

export const MAX_TICKS = 3155378975999999999n; // DateTime.MaxValue.Ticks

/** [16 id][8 UtcTicks i64][2 len][text]. Text is at most 320 bytes and 80 characters. */
export function encodeTimelineMarker({ id, utcTicks, text }) {
  checkId(id);
  if (typeof utcTicks !== 'bigint' || utcTicks < 0n || utcTicks > MAX_TICKS) throw new RangeError('UtcTicks out of range');
  const bytes = encoder.encode(text ?? '');
  if (bytes.length > MAX_LABEL_BYTES || charCount(text ?? '') > MAX_LABEL_CHARS) throw new RangeError('marker text too long');
  const out = new Uint8Array(ID_BYTES + 8 + 2 + bytes.length);
  const view = new DataView(out.buffer);
  out.set(id, 0);
  view.setBigInt64(ID_BYTES, utcTicks, true);
  view.setUint16(ID_BYTES + 8, bytes.length, true);
  out.set(bytes, ID_BYTES + 10);
  return out;
}

export function decodeTimelineMarker(data) {
  const r = new Reader(data);
  const id = r.take(ID_BYTES).slice();
  const utcTicks = r.i64();
  if (utcTicks < 0n || utcTicks > MAX_TICKS) throw new ProtocolError('UtcTicks out of range');
  const len = r.u16();
  if (len > r.remaining) throw new ProtocolError('marker text overruns the buffer');
  const text = decodeText(r.take(len), MAX_LABEL_BYTES, MAX_LABEL_CHARS, 'marker text');
  noTrailing(r);
  return { id, utcTicks, text };
}

// ── AI messages (110-114) ────────────────────────────────────────────────────

export const AiScopes = Object.freeze({ None: 0, Timeline: 1, ScreenText: 2 });
export const AiProviderKind = Object.freeze({ Local: 1, Cloud: 2 });
export const MAX_AI_PROVIDER_NAME_BYTES = 256;
export const MAX_AI_CONTEXT_BYTES = 65536;
export const MAX_AI_SUMMARY_BYTES = 32768;

// BOM-preserving, like the .NET side, so the bytes round-trip.
const strictDecoder = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true });

function decodeBody(bytes, what) {
  try {
    return strictDecoder.decode(bytes);
  } catch {
    throw new ProtocolError(`${what} is not valid UTF-8`);
  }
}

/** 110, viewer to host: [1 scopes][1 providerKind][2 len][name]. */
export function encodeAiConsentRequest({ scopes, providerKind, name }) {
  if (!Number.isInteger(scopes) || scopes < 1 || scopes > 3) throw new RangeError('scopes must be 1..3');
  if (providerKind !== AiProviderKind.Local && providerKind !== AiProviderKind.Cloud) throw new RangeError('unknown providerKind');
  const bytes = encoder.encode(name ?? '');
  if (bytes.length > MAX_AI_PROVIDER_NAME_BYTES) throw new RangeError('provider name too long');
  const out = new Uint8Array(4 + bytes.length);
  new DataView(out.buffer).setUint16(2, bytes.length, true);
  out[0] = scopes;
  out[1] = providerKind;
  out.set(bytes, 4);
  return out;
}

export function decodeAiConsentRequest(data) {
  const r = new Reader(data);
  const scopes = r.u8();
  if (scopes < 1 || scopes > 3) throw new ProtocolError('bad AI scopes');
  const providerKind = r.u8();
  if (providerKind !== AiProviderKind.Local && providerKind !== AiProviderKind.Cloud) throw new ProtocolError('bad providerKind');
  const len = r.u16();
  if (len > MAX_AI_PROVIDER_NAME_BYTES) throw new ProtocolError('provider name too long');
  if (len > r.remaining) throw new ProtocolError('provider name overruns the buffer');
  const name = decodeBody(r.take(len), 'provider name');
  noTrailing(r);
  return { scopes, providerKind, name };
}

/** 111, host to viewer: exactly [1 granted][1 scopesGranted]. */
export function encodeAiConsentDecision({ granted, scopesGranted }) {
  if (typeof granted !== 'boolean') throw new RangeError('granted must be a boolean');
  if (!Number.isInteger(scopesGranted) || scopesGranted < 0 || scopesGranted > 3) throw new RangeError('scopesGranted out of range');
  if (granted ? scopesGranted === 0 : scopesGranted !== 0) throw new RangeError('scopesGranted does not match granted');
  return Uint8Array.of(granted ? 1 : 0, scopesGranted);
}

export function decodeAiConsentDecision(data) {
  if (data.length !== 2) throw new ProtocolError('AiConsentDecision is not 2 bytes');
  const [g, scopesGranted] = data;
  if (g !== 0 && g !== 1) throw new ProtocolError('bad granted flag');
  if (scopesGranted > 3) throw new ProtocolError('bad scopesGranted');
  if (g === 1 ? scopesGranted === 0 : scopesGranted !== 0) throw new ProtocolError('scopesGranted does not match granted');
  return { granted: g === 1, scopesGranted };
}

/** 112, either direction: no payload at all. */
export function encodeAiConsentRevoked() {
  return new Uint8Array(0);
}

export function decodeAiConsentRevoked(data) {
  if (data.length !== 0) throw new ProtocolError('AiConsentRevoked must be empty');
  return {};
}

/** 113, host to viewer: [1 scope][4 seq u32][2 redactionCount u16][4 len i32][text]. Scope is exactly 1 or 2. */
export function encodeAiContext({ scope, seq, redactionCount, text }) {
  if (scope !== AiScopes.Timeline && scope !== AiScopes.ScreenText) throw new RangeError('scope must be 1 or 2');
  const bytes = encoder.encode(text ?? '');
  if (bytes.length > MAX_AI_CONTEXT_BYTES) throw new RangeError('context too long');
  const out = new Uint8Array(11 + bytes.length);
  const view = new DataView(out.buffer);
  out[0] = scope;
  view.setUint32(1, seq >>> 0, true);
  view.setUint16(5, Math.min(65535, Math.max(0, redactionCount | 0)), true);
  view.setInt32(7, bytes.length, true);
  out.set(bytes, 11);
  return out;
}

export function decodeAiContext(data) {
  const r = new Reader(data);
  const scope = r.u8();
  if (scope !== AiScopes.Timeline && scope !== AiScopes.ScreenText) throw new ProtocolError('bad AI context scope');
  const seq = r.u32();
  const redactionCount = r.u16();
  const len = r.i32();
  if (len < 0 || len > r.remaining) throw new ProtocolError('AiContext length overruns the buffer');
  if (len > MAX_AI_CONTEXT_BYTES) throw new ProtocolError('AiContext too long');
  const text = decodeBody(r.take(len), 'AiContext text');
  noTrailing(r);
  return { scope, seq, redactionCount, text };
}

/** 114, viewer to host: [16 id][4 len i32][text], at most 32768 bytes. */
export function encodeAiSummaryOffer({ id, text }) {
  checkId(id);
  const bytes = encoder.encode(text ?? '');
  if (bytes.length > MAX_AI_SUMMARY_BYTES) throw new RangeError('summary too long');
  const out = new Uint8Array(ID_BYTES + 4 + bytes.length);
  out.set(id, 0);
  new DataView(out.buffer).setInt32(ID_BYTES, bytes.length, true);
  out.set(bytes, ID_BYTES + 4);
  return out;
}

export function decodeAiSummaryOffer(data) {
  const r = new Reader(data);
  const id = r.take(ID_BYTES).slice();
  const len = r.i32();
  if (len < 0 || len > r.remaining) throw new ProtocolError('AiSummaryOffer length overruns the buffer');
  if (len > MAX_AI_SUMMARY_BYTES) throw new ProtocolError('AiSummaryOffer too long');
  const text = decodeBody(r.take(len), 'summary text');
  noTrailing(r);
  return { id, text };
}
