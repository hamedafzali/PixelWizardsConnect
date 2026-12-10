import test from 'node:test';
import assert from 'node:assert/strict';
import { AiConsent } from '../ai-consent.js';
import { Copilot, MAX_BUFFER_CHARS, Status } from '../copilot.js';
import { AiProviderError, Failure } from '../ai-provider.js';
import { Kind, LocalTimeline } from '../timeline.js';

const REQ = { scopes: 1, providerKind: 1, name: 'm on this computer' };

function setup(completeImpl) {
  const consent = new AiConsent();
  const timeline = new LocalTimeline();
  let t = 1000;
  const copilot = new Copilot({ consent, timeline, now: () => (t += 5) });
  const calls = [];
  const provider = {
    model: 'm', displayName: 'm on this computer',
    complete: async (prompt, signal) => { calls.push(prompt); return completeImpl ? completeImpl(prompt, signal) : { text: '{"suggestions":[{"title":"T","body":"B"}]}', model: 'm-1' }; },
  };
  return { consent, timeline, copilot, provider, calls };
}
const grant = (c) => { c.tryRequest(REQ); c.tryDecide(true, 1); };
const item = (text, seq = 1) => ({ scope: 1, seq, redactionCount: 0, text });

test('context is discarded without consent, with a warning that carries no text', () => {
  const { copilot, timeline } = setup();
  assert.equal(copilot.ingest(item('SECRET-CONTEXT')), false);
  assert.equal(copilot.bufferedItems, 0);
  const e = timeline.entries.at(-1);
  assert.equal(e.kind, Kind.Ai);
  assert.equal(e.severity, 'warning');
  assert.ok(!JSON.stringify(e).includes('SECRET-CONTEXT'));
});

test('context is accepted only for the granted scope', () => {
  const { consent, copilot } = setup();
  grant(consent);
  assert.equal(copilot.ingest({ scope: 2, seq: 1, redactionCount: 0, text: 'screen' }), false);
  assert.equal(copilot.ingest(item('ok')), true);
  assert.equal(copilot.ingest(item('')), false);
  assert.equal(copilot.bufferedItems, 1);
});

test('the buffer is capped at 64 KiB, dropping the oldest', () => {
  const { consent, copilot } = setup();
  grant(consent);
  copilot.ingest(item('a'.repeat(40000), 1));
  copilot.ingest(item('b'.repeat(40000), 2));
  assert.ok(copilot.bufferedChars <= MAX_BUFFER_CHARS);
  assert.equal(copilot.bufferedItems, 1);
  copilot.ingest(item('c'.repeat(MAX_BUFFER_CHARS + 500), 3));
  assert.equal(copilot.bufferedChars, MAX_BUFFER_CHARS);
});

test('suggest: refused without consent or with nothing to send; ok records an audit entry without text', async () => {
  const { consent, copilot, provider, timeline, calls } = setup();
  assert.equal((await copilot.suggest(provider)).status, Status.NoConsent);
  grant(consent);
  assert.equal((await copilot.suggest(provider)).status, Status.NothingToSend);
  assert.equal(calls.length, 0);
  copilot.ingest(item('disk almost full at C:'));
  const r = await copilot.suggest(provider, 'be brief');
  assert.equal(r.status, Status.Ok);
  assert.deepEqual(r.suggestions, [{ title: 'T', body: 'B', command: null }]);
  const e = timeline.entries.at(-1);
  assert.equal(e.kind, Kind.Ai);
  assert.equal(e.purpose, 'suggest');
  assert.equal(e.status, 'ok');
  assert.equal(e.model, 'm-1');
  assert.equal(e.provider, 'm on this computer');
  assert.ok(e.charsSent > 100 && e.durationMs >= 0);
  const all = JSON.stringify(timeline.entries);
  assert.ok(!all.includes('disk almost full') && !all.includes('be brief') && !all.includes('"title":"T"'));
});

test('an expert note alone is enough to ask for suggestions', async () => {
  const { consent, copilot, provider } = setup();
  grant(consent);
  assert.equal((await copilot.suggest(provider, 'printer offline')).status, Status.Ok);
});

test('revoke while a call is in flight aborts it and discards the answer', async () => {
  let release;
  const { consent, copilot, provider, timeline } = setup((p, signal) => new Promise((res, rej) => {
    signal.addEventListener('abort', () => rej(new AiProviderError(Failure.Cancelled, 'c')));
    release = () => res({ text: 'late', model: 'm' });
  }));
  grant(consent);
  copilot.ingest(item('x'));
  const started = [];
  copilot.onStarted((p) => started.push(p));
  const pending = copilot.suggest(provider);
  await new Promise((r) => setTimeout(r, 0));
  assert.equal(copilot.isBusy, true);
  consent.revoke();
  const r = await pending;
  assert.equal(r.status, Status.Cancelled);
  assert.deepEqual(r.suggestions, []);
  assert.equal(copilot.isBusy, false);
  assert.equal(timeline.entries.at(-1).status, 'cancelled');
  assert.deepEqual(started, ['suggest']);
  assert.equal(typeof release, 'function');
});

test('a provider that ignores the abort still has its late answer discarded', async () => {
  const { consent, copilot, provider } = setup(async () => { await new Promise((r) => setTimeout(r, 10)); return { text: 'late', model: 'm' }; });
  grant(consent);
  copilot.ingest(item('x'));
  const pending = copilot.suggest(provider);
  consent.revoke();
  assert.equal((await pending).status, Status.Cancelled);
});

test('cancel(), timeout, error and busy statuses', async () => {
  let mode = 'hang';
  const { consent, copilot, provider } = setup((p, signal) => new Promise((res, rej) => {
    if (mode === 'timeout') rej(new AiProviderError(Failure.Timeout, 't'));
    else if (mode === 'error') rej(new Error('boom'));
    else signal.addEventListener('abort', () => rej(new AiProviderError(Failure.Cancelled, 'c')));
  }));
  grant(consent);
  copilot.ingest(item('x'));
  const first = copilot.suggest(provider);
  await new Promise((r) => setTimeout(r, 0));
  assert.equal((await copilot.suggest(provider)).status, Status.Busy);
  copilot.cancel();
  assert.equal((await first).status, Status.Cancelled);
  mode = 'timeout';
  assert.equal((await copilot.suggest(provider)).status, Status.Timeout);
  mode = 'error';
  assert.equal((await copilot.suggest(provider)).status, Status.Error);
});

test('summary after the session ended uses the retained context; revoke, deny and supersede clear it', async () => {
  const run = async (end) => {
    const { consent, copilot, provider, calls } = setup(async () => ({ text: 'Summary text', model: 'm' }));
    grant(consent);
    copilot.ingest(item('retained fact'));
    end(consent);
    const r = await copilot.summarise(provider);
    return { r, calls, copilot };
  };
  const ended = await run((c) => c.reset());
  assert.equal(ended.r.status, Status.Ok);
  assert.equal(ended.r.summary, 'Summary text');
  assert.ok(ended.calls[0].user.includes('retained fact'));
  assert.equal(ended.copilot.canSummarise, true);

  const revoked = await run((c) => c.revoke());
  assert.equal(revoked.r.status, Status.NoConsent);
  assert.equal(revoked.copilot.canSummarise, false);
  assert.equal(revoked.calls.length, 0);

  const superseded = await run((c) => { c.tryRequest(REQ); });
  assert.equal(superseded.r.status, Status.NoConsent);
  assert.equal(superseded.calls.length, 0);
});

test('a denied request clears retained context, and a new grant starts fresh', async () => {
  const { consent, copilot, provider } = setup(async () => ({ text: 'S', model: 'm' }));
  grant(consent);
  copilot.ingest(item('old'));
  consent.reset();
  assert.equal(copilot.canSummarise, true);
  consent.tryRequest(REQ);
  consent.tryDecide(false, 0);
  assert.equal(copilot.canSummarise, false);
  assert.equal((await copilot.summarise(provider)).status, Status.NoConsent);
  grant(consent);
  assert.equal(copilot.bufferedItems, 0);
  assert.equal((await copilot.summarise(provider)).status, Status.NothingToSend);
});
