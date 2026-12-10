import test from 'node:test';
import assert from 'node:assert/strict';
import { ProtocolError } from '../framing.js';
import {
  Codecs, Features, browserCanDecodeH264, buildViewerHello, decodeHello, decodeHelloRejected, decodeScreenDelta,
  decodeStreamFrame, encodeHello,
} from '../protocol.js';
import { fromHex, hex } from './helpers.mjs';

test('4-byte Hello (no Features)', () => {
  const b = encodeHello({ protocolVersion: 2, role: 1, codecs: Codecs.Jpeg, maxConcurrentStreams: 1, features: null });
  assert.equal(hex(b), '02010101');
  assert.deepEqual(decodeHello(b), { protocolVersion: 2, role: 1, codecs: 1, maxConcurrentStreams: 1, features: 0 });
});

test('5-byte Hello carries Features; reserved bits are not sent and are ignored on receipt', () => {
  const b = encodeHello({ protocolVersion: 2, role: 1, codecs: 3, maxConcurrentStreams: 1, features: 0xf7 });
  assert.equal(hex(b), '0201030107');
  assert.equal(decodeHello(Uint8Array.of(2, 1, 3, 1, 0xf5)).features, 0x05);
});

test('the viewer Hello: version 2, Full, JPEG (+H.264 when decodable), 1 stream, Annotations|Freeze|Bookmarks', () => {
  assert.equal(hex(buildViewerHello({ h264: false })), '0201010107');
  assert.equal(hex(buildViewerHello({ h264: true })), '0201030107');
  assert.equal(Features.Annotations | Features.FreezeFrame | Features.Bookmarks, 7);
});

test('decodeHello rejects a buffer under 4 bytes', () => {
  assert.throws(() => decodeHello(Uint8Array.of(2, 1, 1)), ProtocolError);
});

test('browserCanDecodeH264 reads RTCRtpReceiver capabilities', () => {
  const withH264 = { getCapabilities: () => ({ codecs: [{ mimeType: 'video/VP8' }, { mimeType: 'video/H264' }] }) };
  const without = { getCapabilities: () => ({ codecs: [{ mimeType: 'video/VP8' }] }) };
  assert.equal(browserCanDecodeH264(withH264), true);
  assert.equal(browserCanDecodeH264(without), false);
  assert.equal(browserCanDecodeH264(undefined), false);
  assert.equal(browserCanDecodeH264({ getCapabilities: () => { throw new Error('x'); } }), false);
});

test('HelloRejected: reason plus length-prefixed UTF-8, bounds checked', () => {
  const msg = new TextEncoder().encode('no codec');
  const body = new Uint8Array(5 + msg.length);
  body[0] = 2; body[1] = msg.length; body.set(msg, 5);
  assert.deepEqual(decodeHelloRejected(body), { reason: 2, message: 'no codec' });
  body[1] = msg.length + 1;
  assert.throws(() => decodeHelloRejected(body), ProtocolError);
  body.set([0xff, 0xff, 0xff, 0xff], 1); // -1
  assert.throws(() => decodeHelloRejected(body), ProtocolError);
});

const streamFrameHex =
  '00' + '01' + '2a000000' + '0100000000000000' + '0a000000' + '14000000' + '02000000' + '03000000' + '03000000' + 'ffd8ff';

test('StreamFrame decodes every field (int32/uint32/int64 little-endian)', () => {
  const f = decodeStreamFrame(fromHex(streamFrameHex));
  assert.equal(f.streamId, 0);
  assert.equal(f.kind, 1);
  assert.equal(f.sequence, 42);
  assert.equal(f.captureTicks, 1n);
  assert.deepEqual([f.x, f.y, f.width, f.height], [10, 20, 2, 3]);
  assert.equal(hex(f.image), 'ffd8ff');
});

test('StreamFrame sequence is unsigned', () => {
  const b = fromHex(streamFrameHex);
  b.set([0xff, 0xff, 0xff, 0xff], 2);
  assert.equal(decodeStreamFrame(b).sequence, 0xffffffff);
});

test('StreamFrame rejects an overrunning, negative or oversized image length and bad regions', () => {
  const ok = fromHex(streamFrameHex);
  assert.throws(() => decodeStreamFrame(ok.subarray(0, ok.length - 1)), ProtocolError);
  const neg = fromHex(streamFrameHex);
  neg.set([0xff, 0xff, 0xff, 0xff], 30);
  assert.throws(() => decodeStreamFrame(neg), ProtocolError);
  const zeroW = fromHex(streamFrameHex);
  zeroW.set([0, 0, 0, 0], 22);
  assert.throws(() => decodeStreamFrame(zeroW), ProtocolError);
  assert.throws(() => decodeStreamFrame(new Uint8Array(5)), ProtocolError);
});

test('ScreenDelta decodes region and image; rejects overruns', () => {
  const b = fromHex('05000000' + '06000000' + '02000000' + '02000000' + '02000000' + 'abcd');
  const d = decodeScreenDelta(b);
  assert.deepEqual([d.x, d.y, d.width, d.height], [5, 6, 2, 2]);
  assert.equal(hex(d.image), 'abcd');
  assert.throws(() => decodeScreenDelta(b.subarray(0, b.length - 1)), ProtocolError);
});
