// TimelineMarker (101) and AI (110-114) codecs against the shared golden vectors and every PROTOCOL.md limit.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { ProtocolError } from '../framing.js';
import {
  AiProviderKind, AiScopes, decodeAiConsentDecision, decodeAiConsentRequest, decodeAiConsentRevoked, decodeAiContext,
  decodeAiSummaryOffer, decodeTimelineMarker, encodeAiConsentDecision, encodeAiConsentRequest, encodeAiConsentRevoked,
  encodeAiContext, encodeAiSummaryOffer, encodeTimelineMarker, idToHex, MAX_TICKS,
} from '../collab.js';
import { MessageType } from '../protocol.js';
import { fromHex, hex } from './helpers.mjs';

const dir = fileURLToPath(new URL('../../../tests/fixtures/collab/', import.meta.url));
const fixture = (name) => fromHex(readFileSync(`${dir}${name}.hex`, 'utf8').trim());
const GOLDEN_ID = '00112233445566778899aabbccddeeff';
const goldenId = fromHex(GOLDEN_ID);
const ticks = 638000000000000000n;

test('message type numbers match PROTOCOL.md', () => {
  assert.deepEqual(
    [MessageType.TimelineMarker, MessageType.AiConsentRequest, MessageType.AiConsentDecision, MessageType.AiConsentRevoked, MessageType.AiContext, MessageType.AiSummaryOffer],
    [101, 110, 111, 112, 113, 114]);
});

// ── 101 ──────────────────────────────────────────────────────────────────────

test('golden: marker-add-host and marker-unicode-viewer decode and re-encode identically', () => {
  for (const [name, text] of [['marker-add-host', 'Repro'], ['marker-unicode-viewer', 'café']]) {
    const bytes = fixture(name);
    const m = decodeTimelineMarker(bytes);
    assert.equal(idToHex(m.id), GOLDEN_ID);
    assert.equal(m.utcTicks, ticks);
    assert.equal(m.text, text);
    assert.equal(hex(encodeTimelineMarker(m)), hex(bytes));
  }
});

function markerBytes(n, fill = 0x61) {
  const b = new Uint8Array(26 + n).fill(fill);
  b.set(goldenId, 0);
  new DataView(b.buffer).setBigInt64(16, ticks, true);
  new DataView(b.buffer).setUint16(24, n, true);
  return b;
}

test('TimelineMarker enforces every limit', () => {
  const ok = { id: goldenId, utcTicks: ticks, text: 'x'.repeat(80) };
  assert.equal(decodeTimelineMarker(encodeTimelineMarker(ok)).text.length, 80);
  assert.throws(() => encodeTimelineMarker({ ...ok, text: 'x'.repeat(81) }), RangeError);
  assert.throws(() => encodeTimelineMarker({ ...ok, utcTicks: -1n }), RangeError);
  assert.throws(() => encodeTimelineMarker({ ...ok, utcTicks: MAX_TICKS + 1n }), RangeError);
  assert.throws(() => encodeTimelineMarker({ ...ok, id: new Uint8Array(4) }), RangeError);
  assert.throws(() => encodeTimelineMarker({ ...ok, text: '\u{1F600}'.repeat(81) }), RangeError);
  const good = fixture('marker-add-host');
  assert.throws(() => decodeTimelineMarker(good.subarray(0, good.length - 1)), ProtocolError); // text overruns
  assert.throws(() => decodeTimelineMarker(Uint8Array.of(...good, 0)), ProtocolError); // trailing byte
  assert.throws(() => decodeTimelineMarker(good.subarray(0, 10)), ProtocolError);
  const neg = good.slice(); new DataView(neg.buffer).setBigInt64(16, -1n, true);
  assert.throws(() => decodeTimelineMarker(neg), ProtocolError);
  const huge = good.slice(); new DataView(huge.buffer).setBigInt64(16, MAX_TICKS + 1n, true);
  assert.throws(() => decodeTimelineMarker(huge), ProtocolError);
  assert.throws(() => decodeTimelineMarker(markerBytes(81)), ProtocolError);
  assert.throws(() => decodeTimelineMarker(markerBytes(321)), ProtocolError);
  assert.equal(decodeTimelineMarker(markerBytes(80)).text.length, 80);
  const bad = markerBytes(1); bad[26] = 0xff;
  assert.throws(() => decodeTimelineMarker(bad), ProtocolError);
});

// ── 110 ──────────────────────────────────────────────────────────────────────

test('golden: AiConsentRequest local/timeline and cloud/both', () => {
  const a = fixture('ai-consent-request-local-timeline');
  assert.deepEqual(decodeAiConsentRequest(a), { scopes: 1, providerKind: AiProviderKind.Local, name: 'Ollama' });
  assert.equal(hex(encodeAiConsentRequest({ scopes: 1, providerKind: 1, name: 'Ollama' })), hex(a));
  const b = fixture('ai-consent-request-cloud-both');
  assert.deepEqual(decodeAiConsentRequest(b), { scopes: 3, providerKind: AiProviderKind.Cloud, name: 'api.example.com' });
  assert.equal(hex(encodeAiConsentRequest({ scopes: 3, providerKind: 2, name: 'api.example.com' })), hex(b));
});

test('AiConsentRequest rejects bad scopes, kinds, lengths and trailing bytes', () => {
  assert.throws(() => encodeAiConsentRequest({ scopes: 0, providerKind: 1, name: 'x' }), RangeError);
  assert.throws(() => encodeAiConsentRequest({ scopes: 4, providerKind: 1, name: 'x' }), RangeError);
  assert.throws(() => encodeAiConsentRequest({ scopes: 1, providerKind: 3, name: 'x' }), RangeError);
  assert.throws(() => encodeAiConsentRequest({ scopes: 1, providerKind: 1, name: 'x'.repeat(257) }), RangeError);
  assert.equal(decodeAiConsentRequest(encodeAiConsentRequest({ scopes: 1, providerKind: 1, name: 'x'.repeat(256) })).name.length, 256);
  assert.throws(() => decodeAiConsentRequest(fromHex('00010000')), ProtocolError); // scopes 0
  assert.throws(() => decodeAiConsentRequest(fromHex('04010000')), ProtocolError); // scopes 4
  assert.throws(() => decodeAiConsentRequest(fromHex('01030000')), ProtocolError); // kind 3
  assert.throws(() => decodeAiConsentRequest(fromHex('0101' + '0101')), ProtocolError); // len 257 > max
  assert.throws(() => decodeAiConsentRequest(fromHex('0101' + '0200' + '41')), ProtocolError); // overrun
  assert.throws(() => decodeAiConsentRequest(fromHex('0101' + '0100' + '4142')), ProtocolError); // trailing
  assert.throws(() => decodeAiConsentRequest(fromHex('0101' + '0100' + 'ff')), ProtocolError); // bad UTF-8
  assert.throws(() => decodeAiConsentRequest(fromHex('01')), ProtocolError);
});

// ── 111 ──────────────────────────────────────────────────────────────────────

test('golden: AiConsentDecision granted and denied', () => {
  assert.deepEqual(decodeAiConsentDecision(fixture('ai-consent-decision-granted')), { granted: true, scopesGranted: 1 });
  assert.deepEqual(decodeAiConsentDecision(fixture('ai-consent-decision-denied')), { granted: false, scopesGranted: 0 });
  assert.equal(hex(encodeAiConsentDecision({ granted: true, scopesGranted: 1 })), '0101');
  assert.equal(hex(encodeAiConsentDecision({ granted: false, scopesGranted: 0 })), '0000');
});

test('AiConsentDecision is exactly 2 bytes with consistent fields', () => {
  for (const bad of ['', '01', '010101', '0200', '0100', '0001', '0104']) {
    assert.throws(() => decodeAiConsentDecision(fromHex(bad)), ProtocolError, bad);
  }
  assert.throws(() => encodeAiConsentDecision({ granted: true, scopesGranted: 0 }), RangeError);
  assert.throws(() => encodeAiConsentDecision({ granted: false, scopesGranted: 1 }), RangeError);
});

// ── 112 ──────────────────────────────────────────────────────────────────────

test('golden: AiConsentRevoked is empty and nothing else is accepted', () => {
  const bytes = fixture('ai-consent-revoked');
  assert.equal(bytes.length, 0);
  assert.deepEqual(decodeAiConsentRevoked(bytes), {});
  assert.equal(encodeAiConsentRevoked().length, 0);
  assert.throws(() => decodeAiConsentRevoked(Uint8Array.of(0)), ProtocolError);
});

// ── 113 ──────────────────────────────────────────────────────────────────────

test('golden: AiContext timeline decodes and re-encodes identically', () => {
  const bytes = fixture('ai-context-timeline');
  const c = decodeAiContext(bytes);
  assert.deepEqual([c.scope, c.seq, c.redactionCount], [AiScopes.Timeline, 7, 2]);
  assert.equal(c.text, '10:15:00 Approved: Viewer approved\n10:15:02 Disconnected');
  assert.equal(hex(encodeAiContext(c)), hex(bytes));
});

test('AiContext enforces scope, length and UTF-8', () => {
  const ok = encodeAiContext({ scope: 2, seq: 1, redactionCount: 0, text: 'x'.repeat(65536) });
  assert.equal(decodeAiContext(ok).text.length, 65536);
  assert.throws(() => encodeAiContext({ scope: 1, seq: 1, redactionCount: 0, text: 'x'.repeat(65537) }), RangeError);
  assert.throws(() => encodeAiContext({ scope: 0, seq: 1, redactionCount: 0, text: 'x' }), RangeError);
  assert.throws(() => encodeAiContext({ scope: 3, seq: 1, redactionCount: 0, text: 'x' }), RangeError);
  const good = fixture('ai-context-timeline');
  for (const scope of [0, 3]) { const b = good.slice(); b[0] = scope; assert.throws(() => decodeAiContext(b), ProtocolError); }
  const neg = good.slice(); new DataView(neg.buffer).setInt32(7, -1, true);
  assert.throws(() => decodeAiContext(neg), ProtocolError);
  const over = good.slice(); new DataView(over.buffer).setInt32(7, good.length, true);
  assert.throws(() => decodeAiContext(over), ProtocolError);
  const big = new Uint8Array(11 + 65537).fill(0x61); big[0] = 1; new DataView(big.buffer).setInt32(7, 65537, true);
  assert.throws(() => decodeAiContext(big), ProtocolError);
  assert.throws(() => decodeAiContext(Uint8Array.of(...good, 0)), ProtocolError);
  const bad = good.slice(); bad[11] = 0xff;
  assert.throws(() => decodeAiContext(bad), ProtocolError);
  assert.throws(() => decodeAiContext(good.subarray(0, 8)), ProtocolError);
  assert.equal(new DataView(encodeAiContext({ scope: 1, seq: 1, redactionCount: 99999, text: 'a' }).buffer).getUint16(5, true), 65535);
});

// ── 114 ──────────────────────────────────────────────────────────────────────

test('golden: AiSummaryOffer decodes and re-encodes identically', () => {
  const bytes = fixture('ai-summary-offer');
  const s = decodeAiSummaryOffer(bytes);
  assert.equal(idToHex(s.id), GOLDEN_ID);
  assert.equal(s.text, 'Fixed the printer queue.');
  assert.equal(hex(encodeAiSummaryOffer(s)), hex(bytes));
});

test('AiSummaryOffer enforces the 32768-byte cap, length sanity and UTF-8', () => {
  assert.equal(decodeAiSummaryOffer(encodeAiSummaryOffer({ id: goldenId, text: 'x'.repeat(32768) })).text.length, 32768);
  assert.throws(() => encodeAiSummaryOffer({ id: goldenId, text: 'x'.repeat(32769) }), RangeError);
  assert.throws(() => encodeAiSummaryOffer({ id: new Uint8Array(2), text: 'x' }), RangeError);
  const good = fixture('ai-summary-offer');
  const neg = good.slice(); new DataView(neg.buffer).setInt32(16, -5, true);
  assert.throws(() => decodeAiSummaryOffer(neg), ProtocolError);
  const over = good.slice(); new DataView(over.buffer).setInt32(16, 1000, true);
  assert.throws(() => decodeAiSummaryOffer(over), ProtocolError);
  const big = new Uint8Array(20 + 32769).fill(0x61); new DataView(big.buffer).setInt32(16, 32769, true);
  assert.throws(() => decodeAiSummaryOffer(big), ProtocolError);
  assert.throws(() => decodeAiSummaryOffer(Uint8Array.of(...good, 1)), ProtocolError);
  const bad = good.slice(); bad[20] = 0xc0;
  assert.throws(() => decodeAiSummaryOffer(bad), ProtocolError);
  assert.equal(decodeAiSummaryOffer(encodeAiSummaryOffer({ id: goldenId, text: '' })).text, '');
});
