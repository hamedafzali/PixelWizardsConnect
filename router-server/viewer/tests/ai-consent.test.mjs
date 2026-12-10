import test from 'node:test';
import assert from 'node:assert/strict';
import { AiConsent, EndReason, Phase, isValidRequest } from '../ai-consent.js';

const req = { scopes: 1, providerKind: 1, name: 'llama on this computer' };

test('starts Off and allows nothing', () => {
  const c = new AiConsent();
  assert.equal(c.snapshot.phase, Phase.Off);
  assert.equal(c.allows(1), false);
  assert.equal(c.grantSignal.aborted, true);
});

test('request validation mirrors AiConsentRequest.IsValid', () => {
  assert.equal(isValidRequest(req), true);
  assert.equal(isValidRequest({ ...req, scopes: 0 }), false);
  assert.equal(isValidRequest({ ...req, scopes: 4 }), false);
  assert.equal(isValidRequest({ ...req, providerKind: 3 }), false);
  assert.equal(isValidRequest({ ...req, name: '  ' }), false);
  assert.equal(isValidRequest({ ...req, name: 'a'.repeat(65) }), false);
  assert.equal(isValidRequest({ ...req, name: 'a'.repeat(64) }), true);
  assert.equal(isValidRequest({ ...req, name: 'a\nb' }), false);
  assert.equal(new AiConsent().tryRequest({ ...req, scopes: 0 }), false);
});

test('only one open request; the host decision grants Timeline', () => {
  const c = new AiConsent();
  assert.equal(c.tryRequest(req), true);
  assert.equal(c.snapshot.phase, Phase.Requested);
  assert.equal(c.tryRequest(req), false);
  assert.equal(c.allows(1), false); // requested is not granted
  assert.equal(c.tryDecide(true, 1), true);
  assert.equal(c.isGranted, true);
  assert.equal(c.allows(1), true);
  assert.equal(c.allows(2), false);
  assert.equal(c.allows(0), false);
  assert.equal(c.grantSignal.aborted, false);
});

test('a decision outside the open request or the grantable scopes changes nothing', () => {
  const c = new AiConsent();
  assert.equal(c.tryDecide(true, 1), false); // nothing requested
  c.tryRequest({ ...req, scopes: 3 });
  assert.equal(c.tryDecide(true, 0), false);
  assert.equal(c.tryDecide(true, 2), false); // ScreenText is never grantable in Phase 6
  assert.equal(c.tryDecide(true, 3), false);
  assert.equal(c.tryDecide(false, 1), false);
  assert.equal(c.snapshot.phase, Phase.Requested);
  const d = new AiConsent();
  d.tryRequest(req);
  assert.equal(d.tryDecide(true, 2), false); // not requested
  assert.equal(d.snapshot.phase, Phase.Requested);
});

test('denial returns to Off with reason Denied', () => {
  const c = new AiConsent();
  c.tryRequest(req);
  assert.equal(c.tryDecide(false, 0), true);
  assert.deepEqual([c.snapshot.phase, c.snapshot.endReason, c.snapshot.previousPhase], [Phase.Off, EndReason.Denied, Phase.Requested]);
});

test('revoke aborts the grant signal and reports Revoked; a second revoke is a no-op', () => {
  const c = new AiConsent();
  c.tryRequest(req); c.tryDecide(true, 1);
  const sig = c.grantSignal;
  assert.equal(c.revoke(), true);
  assert.equal(sig.aborted, true);
  assert.deepEqual([c.snapshot.phase, c.snapshot.endReason, c.snapshot.previousPhase], [Phase.Off, EndReason.Revoked, Phase.Granted]);
  assert.equal(c.revoke(), false);
});

test('a new request while granted ends the grant as Superseded', () => {
  const c = new AiConsent();
  c.tryRequest(req); c.tryDecide(true, 1);
  const sig = c.grantSignal;
  assert.equal(c.tryRequest({ ...req, name: 'other' }), true);
  assert.equal(sig.aborted, true);
  assert.deepEqual([c.snapshot.phase, c.snapshot.endReason, c.snapshot.previousPhase], [Phase.Requested, EndReason.Superseded, Phase.Granted]);
  assert.equal(c.allows(1), false);
});

test('reset reports SessionEnded and aborts, and is a no-op when Off', () => {
  const c = new AiConsent();
  assert.equal(c.reset(), false);
  c.tryRequest(req); c.tryDecide(true, 1);
  const sig = c.grantSignal;
  assert.equal(c.reset(), true);
  assert.equal(sig.aborted, true);
  assert.equal(c.snapshot.endReason, EndReason.SessionEnded);
  assert.equal(c.snapshot.previousPhase, Phase.Granted);
  c.tryRequest(req);
  assert.equal(c.reset(), true); // an open request also ends
  assert.equal(c.snapshot.previousPhase, Phase.Requested);
});

test('every transition raises onChange with a new generation', () => {
  const c = new AiConsent();
  const seen = [];
  c.onChange((s) => seen.push([s.phase, s.generation]));
  c.tryRequest(req); c.tryDecide(true, 1); c.revoke();
  assert.deepEqual(seen, [['requested', 1], ['granted', 2], ['off', 3]]);
});
