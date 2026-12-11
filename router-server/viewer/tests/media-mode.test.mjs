import test from 'node:test';
import assert from 'node:assert/strict';
import { MediaMode } from '../media-mode.js';

test('a jpeg frame while showing video switches to the canvas, once', () => {
  const m = new MediaMode();
  m.start(true, 100);
  assert.equal(m.onJpegFrame(100), 'jpeg');
  assert.equal(m.onJpegFrame(100), null);
  assert.equal(m.mode, 'jpeg');
});

test('video resumes only when decoded frames advance after the switch', () => {
  const m = new MediaMode();
  m.start(true, 100);
  m.onJpegFrame(120);
  assert.equal(m.onVideoPoll(120), null);
  assert.equal(m.onVideoPoll(120), null);
  assert.equal(m.onVideoPoll(125), 'h264');
  assert.equal(m.mode, 'h264');
  assert.equal(m.onVideoPoll(200), null);
});

test('a jpeg-only session never switches and ignores video polls', () => {
  const m = new MediaMode();
  m.start(false);
  assert.equal(m.onJpegFrame(0), null);
  assert.equal(m.onVideoPoll(500), null);
  assert.equal(m.mode, 'jpeg');
});

test('can go H.264, JPEG, H.264, JPEG again', () => {
  const m = new MediaMode();
  m.start(true, 0);
  assert.equal(m.onJpegFrame(10), 'jpeg');
  assert.equal(m.onVideoPoll(11), 'h264');
  assert.equal(m.onJpegFrame(11), 'jpeg');
  assert.equal(m.onVideoPoll(11), null);
  assert.equal(m.onVideoPoll(40), 'h264');
});

test('reset returns to none and ignores events', () => {
  const m = new MediaMode();
  m.start(true, 0);
  m.reset();
  assert.equal(m.onJpegFrame(0), null);
  assert.equal(m.onVideoPoll(10), null);
});
