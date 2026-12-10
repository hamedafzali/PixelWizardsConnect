import test from 'node:test';
import assert from 'node:assert/strict';
import { Kind, LocalTimeline, Severity, formatOffset } from '../timeline.js';

test('entries are appended in order with offsets from the start', () => {
  let t = 1000;
  const tl = new LocalTimeline(() => t);
  t = 1500; tl.add(Kind.Lifecycle, Severity.Info, 'one');
  t = 4000; tl.add(Kind.Error, Severity.Error, 'two');
  assert.deepEqual(tl.entries.map((e) => [e.id, e.offsetMs, e.text]), [[1, 500, 'one'], [2, 3000, 'two']]);
  assert.equal(tl.errorCount, 1);
});

test('listeners are told about each entry; text is capped', () => {
  const tl = new LocalTimeline(() => 0);
  const seen = [];
  tl.onAppend((e) => seen.push(e.text.length));
  tl.add(Kind.Annotation, Severity.Info, 'x'.repeat(1000));
  assert.deepEqual(seen, [300]);
});

test('the store is bounded', () => {
  const tl = new LocalTimeline(() => 0);
  for (let i = 0; i < 2100; i++) tl.add(Kind.Lifecycle, Severity.Info, String(i));
  assert.equal(tl.entries.length, 2000);
  assert.equal(tl.entries[0].text, '100');
});

test('formatOffset gives m:ss and h:mm:ss', () => {
  assert.equal(formatOffset(0), '0:00');
  assert.equal(formatOffset(65000), '1:05');
  assert.equal(formatOffset(3600000 + 61000), '1:01:01');
  assert.equal(formatOffset(-5), '0:00');
});
