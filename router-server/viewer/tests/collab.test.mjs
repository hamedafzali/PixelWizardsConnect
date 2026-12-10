import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { ProtocolError } from '../framing.js';
import {
  AnnotationOpKind, AuthorRole, BookmarkOpKind, Shape, charCount, decodeAnnotationOp, decodeBookmarkOp,
  decodeFreezeFrame, encodeAnnotationOp, encodeBookmarkOp, encodeFreezeFrame, idToHex,
} from '../collab.js';
import { decodeHello, encodeHello } from '../protocol.js';
import { fromHex, hex } from './helpers.mjs';

const id = Uint8Array.from({ length: 16 }, (_, i) => 0x10 + i);
const idHex = '101112131415161718191a1b1c1d1e1f';

const rect = {
  op: AnnotationOpKind.Add, id, authorRole: AuthorRole.Viewer, frameRef: { streamId: 0, refKind: 1, value: 5 },
  shape: Shape.Rectangle, colorIndex: 2, widthPx: 4, flags: 0,
  points: [{ x: 0.5, y: 0.25 }, { x: 1, y: 1 }], text: '',
};
const rectHex = '01' + idHex + '02' + '000105000000' + '03' + '02' + '04' + '00' + '0200' +
  '0000003f' + '0000803e' + '0000803f' + '0000803f' + '0000';

test('AnnotationOp add (rectangle) matches the hand-computed vector', () => {
  assert.equal(hex(encodeAnnotationOp(rect)), rectHex);
});

test('AnnotationOp add decodes back to the same fields', () => {
  const d = decodeAnnotationOp(fromHex(rectHex));
  assert.equal(d.op, 1);
  assert.equal(idToHex(d.id), idHex);
  assert.equal(d.authorRole, 2);
  assert.deepEqual(d.frameRef, { streamId: 0, refKind: 1, value: 5 });
  assert.deepEqual([d.shape, d.colorIndex, d.widthPx, d.flags], [3, 2, 4, 0]);
  assert.deepEqual(d.points, rect.points);
  assert.equal(d.text, '');
});

test('AnnotationOp text carries UTF-8 and one anchor', () => {
  const a = { ...rect, shape: Shape.Text, points: [{ x: 0.5, y: 0.5 }], text: 'Hi' };
  const bytes = encodeAnnotationOp(a);
  assert.equal(hex(bytes).slice(-24), '0000003f' + '0000003f' + '0200' + '4869');
  assert.equal(decodeAnnotationOp(bytes).text, 'Hi');
});

test('AnnotationOp remove and clear-all', () => {
  assert.equal(hex(encodeAnnotationOp({ op: AnnotationOpKind.Remove, id })), '03' + idHex);
  assert.equal(hex(encodeAnnotationOp({ op: AnnotationOpKind.ClearAll })), '04');
  assert.equal(idToHex(decodeAnnotationOp(fromHex('03' + idHex)).id), idHex);
  assert.deepEqual(decodeAnnotationOp(fromHex('04')), { op: 4 });
});

test('AnnotationOp encoder validates ranges', () => {
  assert.throws(() => encodeAnnotationOp({ ...rect, colorIndex: 6 }), RangeError);
  assert.throws(() => encodeAnnotationOp({ ...rect, points: [{ x: 1.1, y: 0 }] }), RangeError);
  assert.throws(() => encodeAnnotationOp({ ...rect, points: Array(4097).fill({ x: 0, y: 0 }) }), RangeError);
  assert.throws(() => encodeAnnotationOp({ ...rect, shape: Shape.Text, points: [{ x: 0, y: 0 }], text: 'x'.repeat(121) }), RangeError);
  assert.throws(() => encodeAnnotationOp({ ...rect, text: 'nope' }), RangeError);
  assert.throws(() => encodeAnnotationOp({ ...rect, id: new Uint8Array(3) }), RangeError);
});

test('AnnotationOp decoder rejects malformed input', () => {
  assert.throws(() => decodeAnnotationOp(new Uint8Array(0)), ProtocolError);
  assert.throws(() => decodeAnnotationOp(fromHex('09')), ProtocolError);
  assert.throws(() => decodeAnnotationOp(fromHex('03' + '1011')), ProtocolError);
  assert.throws(() => decodeAnnotationOp(fromHex(rectHex).subarray(0, 20)), ProtocolError);
  const badColor = fromHex(rectHex); badColor[25] = 9;
  assert.throws(() => decodeAnnotationOp(badColor), ProtocolError);
  const badRole = fromHex(rectHex); badRole[17] = 3;
  assert.throws(() => decodeAnnotationOp(badRole), ProtocolError);
  const badFlags = fromHex(rectHex); badFlags[27] = 0x80;
  assert.throws(() => decodeAnnotationOp(badFlags), ProtocolError);
  const outside = fromHex(rectHex); outside.set([0, 0, 0x80, 0x3f], 30); // x = 1.0 ok
  assert.doesNotThrow(() => decodeAnnotationOp(outside));
  outside.set([0, 0, 0x80, 0x40], 30); // x = 4.0
  assert.throws(() => decodeAnnotationOp(outside), ProtocolError);
  const nan = fromHex(rectHex); nan.set([0, 0, 0xc0, 0x7f], 30);
  assert.throws(() => decodeAnnotationOp(nan), ProtocolError);
});

test('AnnotationOp decoder: a huge pointCount cannot overrun or allocate', () => {
  const b = fromHex(rectHex); b.set([0xff, 0xff], 28);
  assert.throws(() => decodeAnnotationOp(b), ProtocolError);
  const b2 = fromHex(rectHex); b2.set([0xe8, 0x03], 28); // 1000 points claimed, 2 present
  assert.throws(() => decodeAnnotationOp(b2), ProtocolError);
});

test('AnnotationOp decoder: text limits and encoding', () => {
  const tail = (textBytes) => {
    const base = encodeAnnotationOp({ ...rect, shape: Shape.Text, points: [{ x: 0, y: 0 }], text: '' });
    const out = new Uint8Array(base.length + textBytes.length);
    out.set(base); out.set(textBytes, base.length);
    new DataView(out.buffer).setUint16(base.length - 2, textBytes.length, true);
    return out;
  };
  assert.equal(decodeAnnotationOp(tail(new TextEncoder().encode('ok'))).text, 'ok');
  assert.throws(() => decodeAnnotationOp(tail(Uint8Array.of(0xff, 0xfe))), ProtocolError);
  assert.throws(() => decodeAnnotationOp(tail(new Uint8Array(481).fill(0x61))), ProtocolError);
  assert.throws(() => decodeAnnotationOp(tail(new Uint8Array(121).fill(0x61))), ProtocolError);
});

test('FreezeFrame on/off vectors and round trip', () => {
  const on = encodeFreezeFrame({ state: 1, frameRef: { streamId: 0, refKind: 2, value: 7 }, initiatorRole: 2 });
  assert.equal(hex(on), '01' + '000207000000' + '02');
  assert.deepEqual(decodeFreezeFrame(on), { state: 1, frameRef: { streamId: 0, refKind: 2, value: 7 }, initiatorRole: 2 });
  const off = encodeFreezeFrame({ state: 0, initiatorRole: 2 });
  assert.equal(hex(off), '00' + '000000000000' + '02');
  assert.deepEqual(decodeFreezeFrame(off), { state: 0, frameRef: null, initiatorRole: 2 });
});

test('FreezeFrame decoder rejects short, bad state and bad role', () => {
  assert.throws(() => decodeFreezeFrame(new Uint8Array(7)), ProtocolError);
  assert.throws(() => decodeFreezeFrame(fromHex('02000000000000' + '02')), ProtocolError);
  assert.throws(() => decodeFreezeFrame(fromHex('01000000000000' + '05')), ProtocolError);
});

const bm = {
  op: BookmarkOpKind.Add, id, frameRef: { streamId: 0, refKind: 2, value: 0x01020304 }, authorRole: 2,
  utcTicks: 0x0123456789abcdefn, label: 'A', note: '',
};
const bmHex = '01' + idHex + '000204030201' + '02' + 'efcdab8967452301' + '0100' + '41' + '0000';

test('BookmarkOp add matches the hand-computed vector and round-trips', () => {
  assert.equal(hex(encodeBookmarkOp(bm)), bmHex);
  const d = decodeBookmarkOp(fromHex(bmHex));
  assert.equal(d.utcTicks, 0x0123456789abcdefn);
  assert.equal(d.label, 'A');
  assert.equal(d.note, '');
  assert.deepEqual(d.frameRef, bm.frameRef);
});

test('BookmarkOp remove vector', () => {
  assert.equal(hex(encodeBookmarkOp({ op: BookmarkOpKind.Remove, id })), '03' + idHex);
  assert.equal(idToHex(decodeBookmarkOp(fromHex('03' + idHex)).id), idHex);
});

test('BookmarkOp limits count characters, not UTF-16 units', () => {
  const emoji = '\u{1F600}'.repeat(80);
  assert.equal(charCount(emoji), 80);
  assert.doesNotThrow(() => encodeBookmarkOp({ ...bm, label: emoji })); // 320 bytes exactly
  assert.throws(() => encodeBookmarkOp({ ...bm, label: emoji + 'a' }), RangeError);
  assert.throws(() => encodeBookmarkOp({ ...bm, note: 'n'.repeat(2001) }), RangeError);
  assert.doesNotThrow(() => encodeBookmarkOp({ ...bm, note: 'n'.repeat(2000) }));
});

test('BookmarkOp decoder rejects overruns, bad UTF-8 and unknown ops', () => {
  const b = fromHex(bmHex);
  assert.throws(() => decodeBookmarkOp(b.subarray(0, b.length - 1)), ProtocolError);
  const over = fromHex(bmHex); over[33] = 9; // label length 9, only 3 bytes left
  assert.throws(() => decodeBookmarkOp(over), ProtocolError);
  const bad = fromHex(bmHex); bad[35] = 0xff;
  assert.throws(() => decodeBookmarkOp(bad), ProtocolError);
  assert.throws(() => decodeBookmarkOp(fromHex('09' + idHex)), ProtocolError);
});

// Shared fixtures from the C# side, if the other worktree has landed them. Each *.hex file is one
// message; the file name starts with annotation-, freeze- or bookmark-.
// Golden vectors shared with the C# tests (tests/fixtures/collab/README.md). Layout of the path:
// <repo>/router-server/viewer/tests/collab.test.mjs: three directory hops up is the repo root.
const fixtureDir = fileURLToPath(new URL('../../../tests/fixtures/collab/', import.meta.url));
const fixture = (name) => fromHex(readFileSync(`${fixtureDir}${name}.hex`, 'utf8').trim());
const fixtureNames = () => readdirSync(fixtureDir).filter((n) => n.endsWith('.hex')).map((n) => n.slice(0, -4));
const GOLDEN_ID = '00112233445566778899aabbccddeeff';

test('the collab fixtures directory is present (13 vectors)', () => {
  assert.equal(existsSync(fixtureDir), true);
  assert.equal(fixtureNames().length, 13);
});

test('golden: annotation add arrow (viewer) decodes and re-encodes identically', () => {
  const bytes = fixture('annotation-add-arrow-viewer');
  const d = decodeAnnotationOp(bytes);
  assert.equal(idToHex(d.id), GOLDEN_ID);
  assert.deepEqual([d.authorRole, d.shape, d.colorIndex, d.widthPx], [2, Shape.Arrow, 3, 4]);
  assert.deepEqual(d.frameRef, { streamId: 0, refKind: 1, value: 42 });
  assert.deepEqual(d.points, [{ x: 0, y: 0.5 }, { x: 1, y: 0.25 }]);
  assert.equal(hex(encodeAnnotationOp(d)), hex(bytes));
});

test('golden: annotation add laser (viewer, ephemeral) round-trips', () => {
  const bytes = fixture('annotation-add-laser-viewer');
  const d = decodeAnnotationOp(bytes);
  assert.equal(d.shape, Shape.Laser);
  assert.equal(d.flags & 2, 2);
  assert.deepEqual([d.colorIndex, d.widthPx], [5, 6]);
  assert.equal(hex(encodeAnnotationOp(d)), hex(bytes));
});

test('golden: annotation add text with a pose decodes (the pose is skipped) and is never produced by this viewer', () => {
  const d = decodeAnnotationOp(fixture('annotation-add-text-host-pose'));
  assert.equal(d.authorRole, 1);
  assert.equal(d.shape, Shape.Text);
  assert.equal(d.text, 'Hi');
  assert.deepEqual(d.frameRef, { streamId: 1, refKind: 2, value: 90000 });
  assert.deepEqual(d.points, [{ x: 0.5, y: 0.5 }]);
  assert.throws(() => encodeAnnotationOp(d), RangeError);
});

test('golden: annotation update stroke (host) round-trips', () => {
  const bytes = fixture('annotation-update-stroke-host');
  const d = decodeAnnotationOp(bytes);
  assert.deepEqual([d.op, d.authorRole, d.shape, d.points.length], [2, 1, Shape.Stroke, 3]);
  assert.equal(hex(encodeAnnotationOp(d)), hex(bytes));
});

test('golden: annotation remove and clear-all', () => {
  const rm = decodeAnnotationOp(fixture('annotation-remove'));
  assert.equal(rm.op, 3);
  assert.equal(idToHex(rm.id), GOLDEN_ID);
  assert.equal(hex(encodeAnnotationOp(rm)), hex(fixture('annotation-remove')));
  assert.deepEqual(decodeAnnotationOp(fixture('annotation-clear-all')), { op: 4 });
  assert.equal(hex(encodeAnnotationOp({ op: 4 })), '04');
});

test('golden: freeze on (host) and off (viewer) round-trip', () => {
  const on = fixture('freeze-on-host');
  assert.deepEqual(decodeFreezeFrame(on), { state: 1, frameRef: { streamId: 0, refKind: 1, value: 42 }, initiatorRole: 1 });
  assert.equal(hex(encodeFreezeFrame(decodeFreezeFrame(on))), hex(on));
  const off = fixture('freeze-off-viewer');
  assert.deepEqual(decodeFreezeFrame(off), { state: 0, frameRef: null, initiatorRole: 2 });
  assert.equal(hex(encodeFreezeFrame(decodeFreezeFrame(off))), hex(off));
});

test('golden: bookmark add (viewer), update (unicode) and remove', () => {
  const add = fixture('bookmark-add-viewer');
  const a = decodeBookmarkOp(add);
  assert.deepEqual([a.label, a.note, a.authorRole, a.utcTicks], ['Bug', 'ok', 2, 638000000000000000n]);
  assert.equal(hex(encodeBookmarkOp(a)), hex(add));
  const upd = fixture('bookmark-update-unicode');
  const u = decodeBookmarkOp(upd);
  assert.deepEqual([u.op, u.label, u.note], [2, 'café', '']);
  assert.equal(hex(encodeBookmarkOp(u)), hex(upd));
  const rm = decodeBookmarkOp(fixture('bookmark-remove'));
  assert.equal(rm.op, 3);
  assert.equal(idToHex(rm.id), GOLDEN_ID);
});

test('golden: the Hello vectors match our encoder and decoder', () => {
  assert.equal(hex(fixture('hello-4byte-no-features')), '02010301');
  assert.equal(hex(fixture('hello-5byte-features')), '0201030105');
  assert.equal(hex(encodeHello({ protocolVersion: 2, role: 1, codecs: 3, maxConcurrentStreams: 1, features: 5 })), '0201030105');
  assert.equal(hex(encodeHello({ protocolVersion: 2, role: 1, codecs: 3, maxConcurrentStreams: 1, features: 0 })), '02010301');
  assert.equal(decodeHello(fixture('hello-5byte-features')).features, 5);
});

test('decoders reject trailing bytes and unknown FrameRef kinds', () => {
  const withTail = (name) => Uint8Array.of(...fixture(name), 0);
  for (const n of ['annotation-add-arrow-viewer', 'annotation-remove', 'annotation-clear-all', 'bookmark-add-viewer', 'bookmark-remove']) {
    const fn = n.startsWith('bookmark') ? decodeBookmarkOp : decodeAnnotationOp;
    assert.throws(() => fn(withTail(n)), ProtocolError, n);
  }
  assert.throws(() => decodeFreezeFrame(withTail('freeze-on-host')), ProtocolError);
  const badKind = fixture('annotation-add-arrow-viewer');
  badKind[19] = 9; // refKind
  assert.throws(() => decodeAnnotationOp(badKind), ProtocolError);
});
