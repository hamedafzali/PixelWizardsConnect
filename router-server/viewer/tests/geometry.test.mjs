import test from 'node:test';
import assert from 'node:assert/strict';
import { containRect, fromNormalized, insideRect, toFloat32, toNormalized } from '../geometry.js';

test('containRect letterboxes a wide frame in a tall box', () => {
  assert.deepEqual(containRect(100, 200, 200, 100), { x: 0, y: 75, w: 100, h: 50 });
});

test('containRect pillarboxes a tall frame in a wide box', () => {
  assert.deepEqual(containRect(200, 100, 100, 200), { x: 75, y: 0, w: 50, h: 100 });
});

test('containRect with an equal aspect fills the box; degenerate sizes give an empty rect', () => {
  assert.deepEqual(containRect(160, 90, 1920, 1080), { x: 0, y: 0, w: 160, h: 90 });
  assert.deepEqual(containRect(0, 90, 10, 10), { x: 0, y: 0, w: 0, h: 0 });
  assert.deepEqual(containRect(100, 100, 0, 10), { x: 0, y: 0, w: 0, h: 0 });
});

test('toNormalized maps into 0..1 of the frame, not the box, and clamps', () => {
  const r = containRect(100, 200, 200, 100); // frame occupies y 75..125
  assert.deepEqual(toNormalized(50, 100, r), { x: 0.5, y: 0.5 });
  assert.deepEqual(toNormalized(0, 75, r), { x: 0, y: 0 });
  assert.deepEqual(toNormalized(100, 125, r), { x: 1, y: 1 });
  assert.deepEqual(toNormalized(-30, 500, r), { x: 0, y: 1 });
  assert.equal(toNormalized(1, 1, { x: 0, y: 0, w: 0, h: 0 }), null);
});

test('insideRect distinguishes the frame from the letterbox bars', () => {
  const r = containRect(100, 200, 200, 100);
  assert.equal(insideRect(50, 100, r), true);
  assert.equal(insideRect(50, 10, r), false);
  assert.equal(insideRect(50, 190, r), false);
});

test('fromNormalized scales to the overlay size; toFloat32 matches the wire precision', () => {
  assert.deepEqual(fromNormalized({ x: 0.25, y: 0.5 }, 400, 200), { x: 100, y: 100 });
  assert.equal(toFloat32(0.1), Math.fround(0.1));
  assert.notEqual(toFloat32(0.1), 0.1);
});
