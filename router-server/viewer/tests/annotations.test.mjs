import test from 'node:test';
import assert from 'node:assert/strict';
import {
  AnnotationStore, BookmarkStore, LASER_LIFETIME_MS, MAX_ANNOTATIONS, currentFrameRef, hitTest, pick, simplifyPoints,
} from '../annotations.js';
import { AnnotationOpKind, AuthorRole, BookmarkOpKind, Shape } from '../collab.js';

const idN = (n) => Uint8Array.from({ length: 16 }, (_, i) => (i === 15 ? n : 0));
const ref = { streamId: 0, refKind: 1, value: 1 };
const add = (n, role, extra = {}) => ({
  op: AnnotationOpKind.Add, id: idN(n), authorRole: role, frameRef: ref, shape: Shape.Rectangle, colorIndex: 0, widthPx: 4,
  flags: 0, points: [{ x: 0.2, y: 0.2 }, { x: 0.6, y: 0.6 }], text: '', ...extra,
});

test('the host may add, update and remove the viewer\'s items; clear-all applies', () => {
  const s = new AnnotationStore();
  s.addLocal(add(1, AuthorRole.Viewer));
  assert.equal(s.apply({ ...add(1, AuthorRole.Viewer), op: AnnotationOpKind.Update, colorIndex: 3 }, AuthorRole.Host).changed, true);
  assert.equal(s.list()[0].colorIndex, 3);
  assert.equal(s.list()[0].authorRole, AuthorRole.Viewer, 'authorship is kept on a host update');
  assert.equal(s.apply({ op: AnnotationOpKind.Remove, id: idN(1) }, AuthorRole.Host).changed, true);
  assert.equal(s.size, 0);
  s.addLocal(add(2, AuthorRole.Viewer));
  assert.equal(s.apply({ op: AnnotationOpKind.ClearAll }, AuthorRole.Host).changed, true);
  assert.equal(s.size, 0);
});

test('a host add is stored as the host\'s, whatever authorRole the payload claims', () => {
  const s = new AnnotationStore();
  s.apply(add(5, AuthorRole.Viewer), AuthorRole.Host);
  assert.equal(s.list()[0].authorRole, AuthorRole.Host);
});

test('a non-host sender cannot touch the other side\'s items', () => {
  const s = new AnnotationStore();
  s.apply(add(1, AuthorRole.Host), AuthorRole.Host);
  assert.equal(s.apply({ op: AnnotationOpKind.Remove, id: idN(1) }, AuthorRole.Viewer).why, 'not-owner');
  assert.equal(s.apply({ ...add(1, AuthorRole.Viewer), op: AnnotationOpKind.Update }, AuthorRole.Viewer).why, 'not-owner');
  assert.equal(s.size, 1);
});

test('update or remove of an unknown id changes nothing; the store is capped', () => {
  const s = new AnnotationStore();
  assert.equal(s.apply({ op: AnnotationOpKind.Remove, id: idN(9) }, AuthorRole.Host).changed, false);
  assert.equal(s.apply({ ...add(9, AuthorRole.Host), op: AnnotationOpKind.Update }, AuthorRole.Host).changed, false);
  for (let i = 0; i < MAX_ANNOTATIONS; i++) {
    const id = new Uint8Array(16); new DataView(id.buffer).setUint32(0, i + 1);
    s.apply({ ...add(0, AuthorRole.Host), id }, AuthorRole.Host);
  }
  assert.equal(s.size, MAX_ANNOTATIONS);
  assert.equal(s.apply(add(200, AuthorRole.Host), AuthorRole.Host).why, 'full');
});

test('lastOwn skips lasers and other people\'s items; ephemeral items expire', () => {
  const s = new AnnotationStore();
  s.addLocal(add(1, AuthorRole.Viewer));
  s.addLocal(add(2, AuthorRole.Host));
  s.addLocal(add(3, AuthorRole.Viewer, { shape: Shape.Laser, flags: 2, points: [{ x: 0.5, y: 0.5 }] }), 1000);
  assert.equal(s.lastOwn(AuthorRole.Viewer).id[15], 1);
  assert.equal(s.prune(1000 + LASER_LIFETIME_MS - 1), false);
  assert.equal(s.prune(1000 + LASER_LIFETIME_MS), true);
  assert.equal(s.size, 2);
});

test('bookmarks: the host cannot edit or remove the viewer\'s', () => {
  const s = new BookmarkStore();
  const id = idN(1);
  s.addLocal({ id, frameRef: ref, authorRole: AuthorRole.Viewer, label: 'mine', note: '' });
  assert.equal(s.apply({ op: BookmarkOpKind.Update, id, label: 'x', note: '' }, AuthorRole.Host).why, 'not-owner');
  assert.equal(s.apply({ op: BookmarkOpKind.Remove, id }, AuthorRole.Host).why, 'not-owner');
  const hid = idN(2);
  assert.equal(s.apply({ op: BookmarkOpKind.Add, id: hid, frameRef: ref, authorRole: AuthorRole.Viewer, label: 'h', note: 'n' }, AuthorRole.Host).item.authorRole, AuthorRole.Host);
  assert.equal(s.apply({ op: BookmarkOpKind.Update, id: hid, label: 'h2', note: '' }, AuthorRole.Host).changed, true);
  assert.equal(s.get(s.list()[1].key).label, 'h2');
  assert.equal(s.apply({ op: BookmarkOpKind.Remove, id: hid }, AuthorRole.Host).changed, true);
});

test('currentFrameRef: RTP for video, sequence for JPEG, falling back to 0', () => {
  assert.deepEqual(currentFrameRef({ usingVideo: true, lastRtp: 90000, lastSequence: 3 }), { streamId: 0, refKind: 2, value: 90000 });
  assert.deepEqual(currentFrameRef({ usingVideo: false, lastRtp: 90000, lastSequence: 3 }), { streamId: 0, refKind: 1, value: 3 });
  assert.deepEqual(currentFrameRef({ usingVideo: false, lastRtp: null, lastSequence: null }), { streamId: 0, refKind: 1, value: 0 });
  assert.equal(currentFrameRef({ usingVideo: true, lastRtp: -1 }).value, 0xffffffff);
});

test('simplifyPoints drops near-duplicates, keeps the last point and the cap', () => {
  const dense = Array.from({ length: 5000 }, (_, i) => ({ x: i / 5000, y: 0.5 }));
  const out = simplifyPoints(dense, 0.0001, 1000);
  assert.equal(out.length, 1000);
  assert.deepEqual(out[0], dense[0]);
  assert.deepEqual(out.at(-1), dense.at(-1));
  assert.equal(simplifyPoints([{ x: 0.1, y: 0.1 }, { x: 0.1, y: 0.1 }, { x: 0.1005, y: 0.1 }]).length, 2);
});

test('hit testing per shape, and pick returns the newest', () => {
  const rect = { shape: Shape.Rectangle, points: [{ x: 0.2, y: 0.2 }, { x: 0.6, y: 0.6 }], text: '' };
  assert.equal(hitTest(rect, 0.4, 0.2), true, 'on the edge');
  assert.equal(hitTest(rect, 0.4, 0.4), false, 'inside is not the outline');
  const ell = { shape: Shape.Ellipse, points: [{ x: 0.2, y: 0.2 }, { x: 0.6, y: 0.6 }], text: '' };
  assert.equal(hitTest(ell, 0.6, 0.4), true);
  assert.equal(hitTest(ell, 0.4, 0.4), false);
  const text = { shape: Shape.Text, points: [{ x: 0.5, y: 0.5 }], text: 'hello' };
  assert.equal(hitTest(text, 0.52, 0.48), true);
  assert.equal(hitTest(text, 0.9, 0.9), false);
  const stroke = { shape: Shape.Stroke, points: [{ x: 0, y: 0 }, { x: 1, y: 1 }], text: '' };
  assert.equal(hitTest(stroke, 0.5, 0.505), true);
  assert.equal(hitTest(stroke, 0.5, 0.7), false);
  const s = new AnnotationStore();
  s.addLocal(add(1, AuthorRole.Viewer));
  s.addLocal(add(2, AuthorRole.Host));
  assert.equal(pick(s, 0.4, 0.2, 0.015).id[15], 2);
  assert.equal(pick(s, 0.9, 0.9, 0.015), null);
});
