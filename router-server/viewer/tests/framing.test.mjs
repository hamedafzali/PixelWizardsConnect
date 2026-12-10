import test from 'node:test';
import assert from 'node:assert/strict';
import {
  CHUNK_SIZE, Reassembler, chunkFrame, decodeMessage, encodeMessage, ProtocolError,
} from '../framing.js';
import { hex } from './helpers.mjs';

test('encodeMessage lays out type, little-endian ticks, little-endian length, data', () => {
  const frame = encodeMessage(70, Uint8Array.of(2, 1, 3, 1), 0x0102030405060708n);
  assert.equal(hex(frame), '46' + '0807060504030201' + '04000000' + '02010301');
});

test('decodeMessage round-trips and returns a view of the data', () => {
  const frame = encodeMessage(11, Uint8Array.of(9, 8, 7), 123456789n);
  const msg = decodeMessage(frame);
  assert.equal(msg.type, 11);
  assert.equal(msg.timestamp, 123456789n);
  assert.deepEqual([...msg.data], [9, 8, 7]);
});

test('decodeMessage keeps negative timestamps (int64)', () => {
  assert.equal(decodeMessage(encodeMessage(1, new Uint8Array(0), -5n)).timestamp, -5n);
});

test('decodeMessage rejects short frames, overrunning and negative lengths', () => {
  assert.throws(() => decodeMessage(new Uint8Array(12)), ProtocolError);
  const over = encodeMessage(1, Uint8Array.of(1, 2, 3));
  over[9] = 4; // declares 4, has 3
  assert.throws(() => decodeMessage(over), ProtocolError);
  const neg = encodeMessage(1, Uint8Array.of(1));
  neg.set([0xff, 0xff, 0xff, 0xff], 9);
  assert.throws(() => decodeMessage(neg), ProtocolError);
});

test('decodeMessage tolerates trailing bytes beyond the declared length, like the host', () => {
  const frame = encodeMessage(1, Uint8Array.of(1, 2));
  const padded = new Uint8Array(frame.length + 3);
  padded.set(frame);
  assert.deepEqual([...decodeMessage(padded).data], [1, 2]);
});

test('chunking: exactly 16 KiB is one chunk with header 0', () => {
  const chunks = chunkFrame(new Uint8Array(CHUNK_SIZE));
  assert.equal(chunks.length, 1);
  assert.equal(chunks[0][0], 0);
  assert.equal(chunks[0].length, 1 + CHUNK_SIZE);
});

test('chunking: 16 KiB + 1 is two chunks, header 1 then 0', () => {
  const chunks = chunkFrame(new Uint8Array(CHUNK_SIZE + 1));
  assert.deepEqual(chunks.map((c) => c[0]), [1, 0]);
  assert.deepEqual(chunks.map((c) => c.length - 1), [CHUNK_SIZE, 1]);
});

test('chunking: 2 x 16 KiB is exactly two chunks and an empty frame is one header-0 message', () => {
  assert.deepEqual(chunkFrame(new Uint8Array(2 * CHUNK_SIZE)).map((c) => c[0]), [1, 0]);
  const empty = chunkFrame(new Uint8Array(0));
  assert.equal(empty.length, 1);
  assert.deepEqual([...empty[0]], [0]);
});

test('reassembler restores a multi-chunk frame at every size boundary', () => {
  for (const size of [0, 1, CHUNK_SIZE - 1, CHUNK_SIZE, CHUNK_SIZE + 1, 3 * CHUNK_SIZE, 3 * CHUNK_SIZE + 7]) {
    const frame = new Uint8Array(size).map((_, i) => (i * 31) & 0xff);
    const r = new Reassembler();
    let out = null;
    for (const c of chunkFrame(frame)) {
      assert.equal(out, null, 'frame finished early');
      out = r.push(c);
    }
    assert.deepEqual(out, frame, `size ${size}`);
    assert.equal(r.pendingBytes, 0);
  }
});

test('reassembler: one channel finishes one frame then starts the next', () => {
  const r = new Reassembler();
  assert.equal(r.push(Uint8Array.of(1, 1, 2)), null);
  assert.deepEqual([...r.push(Uint8Array.of(0, 3))], [1, 2, 3]);
  assert.deepEqual([...r.push(Uint8Array.of(0, 9))], [9]);
});

test('reassembler: separate channels interleave without mixing bodies', () => {
  const control = new Reassembler();
  const media = new Reassembler();
  assert.equal(media.push(Uint8Array.of(1, 0xaa)), null);
  assert.deepEqual([...control.push(Uint8Array.of(0, 0x01, 0x02))], [1, 2]); // a small control frame lands mid-media
  assert.deepEqual([...media.push(Uint8Array.of(0, 0xbb))], [0xaa, 0xbb]);
});

test('reassembler ignores an empty message', () => {
  const r = new Reassembler();
  assert.equal(r.push(new Uint8Array(0)), null);
  assert.equal(r.pendingBytes, 0);
});

test('reassembler: over the cap throws, discards what it held, and recovers', () => {
  const r = new Reassembler(100);
  assert.equal(r.push(Uint8Array.of(1, ...new Uint8Array(60))), null);
  assert.throws(() => r.push(Uint8Array.of(1, ...new Uint8Array(41))), ProtocolError);
  assert.equal(r.pendingBytes, 0);
  assert.deepEqual([...r.push(Uint8Array.of(0, 5))], [5]);
});

test('reassembler: a frame of exactly the cap is accepted', () => {
  const r = new Reassembler(100);
  assert.equal(r.push(Uint8Array.of(1, ...new Uint8Array(60))), null);
  assert.equal(r.push(Uint8Array.of(0, ...new Uint8Array(40))).length, 100);
});

test('the default cap is 64 MiB', () => {
  assert.equal(new Reassembler().maxFrameSize, 64 * 1024 * 1024);
});
