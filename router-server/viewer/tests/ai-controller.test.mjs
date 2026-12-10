import test from 'node:test';
import assert from 'node:assert/strict';
import { AiController, REASON_NOT_CONFIGURED } from '../ai-controller.js';
import { AiProviderError, Failure } from '../ai-provider.js';
import {
  decodeAiConsentRequest, decodeAiSummaryOffer, encodeAiConsentDecision, encodeAiConsentRevoked, encodeAiContext, idToHex,
} from '../collab.js';
import { MessageType } from '../protocol.js';
import { Kind, LocalTimeline } from '../timeline.js';

function setup({ origins = ['http://localhost:11434'], negotiated = true, providerKind = 1, answer } = {}) {
  const sent = [];
  const state = { negotiated };
  const timeline = new LocalTimeline();
  const provider = {
    kind: providerKind, displayName: 'llama3 on this computer', model: 'llama3',
    complete: async (prompt) => answer?.(prompt) ?? { text: '{"suggestions":[{"title":"Check disk","body":"Look at free space","command":"df -h"}]}', model: 'llama3' },
  };
  const ctl = new AiController({
    send: (type, bytes) => { if (!state.negotiated) return false; sent.push({ type, bytes }); return true; },
    timeline, allowedOrigins: origins, isNegotiated: () => state.negotiated, makeProvider: () => provider,
  });
  return { ctl, sent, state, timeline, provider };
}
const settings = { endpoint: 'http://localhost:11434/v1', model: 'llama3', apiKey: '' };
const decision = (granted) => encodeAiConsentDecision({ granted, scopesGranted: granted ? 1 : 0 });
const context = (text, seq = 1) => encodeAiContext({ scope: 1, seq, redactionCount: 0, text });
const grant = (c) => { c.enable(settings); c.handleMessage(MessageType.AiConsentDecision, decision(true)); };

test('off by default; not configured means disabled and nothing is sent', () => {
  const { ctl, sent } = setup({ origins: [] });
  assert.equal(ctl.available, false);
  assert.equal(ctl.stateLine, 'Off');
  const r = ctl.enable(settings);
  assert.equal(r.ok, false);
  assert.equal(r.message, REASON_NOT_CONFIGURED);
  assert.equal(sent.length, 0);
});

test('enable only requests consent: 110 with the Timeline scope, kind and a short name', () => {
  const { ctl, sent } = setup();
  assert.equal(ctl.enable(settings).ok, true);
  assert.equal(sent.length, 1);
  assert.equal(sent[0].type, MessageType.AiConsentRequest);
  const req = decodeAiConsentRequest(sent[0].bytes);
  assert.deepEqual(req, { scopes: 1, providerKind: 1, name: 'llama3 on this computer' });
  assert.equal(ctl.stateLine, "Waiting for the other person's permission");
  assert.equal(ctl.enable(settings).ok, false, 'one open request');
  assert.equal(sent.length, 1);
});

test('cannot enable when the session is not negotiated; a failed send leaves it Off', () => {
  const a = setup({ negotiated: false });
  assert.equal(a.ctl.enable(settings).ok, false);
  const b = setup();
  b.ctl._send = () => false;
  assert.equal(b.ctl.enable(settings).ok, false);
  assert.equal(b.ctl.consent.snapshot.phase, 'off');
});

test('invalid settings (provider construction error) are reported without a request', () => {
  const { ctl, sent } = setup();
  ctl._makeProvider = () => { throw new AiProviderError(Failure.NotAllowed, 'This server does not allow that AI endpoint.'); };
  const r = ctl.enable(settings);
  assert.equal(r.ok, false);
  assert.equal(r.message, 'This server does not allow that AI endpoint.');
  assert.equal(sent.length, 0);
});

test('only the host grants: 111 grants, a decline shows Declined, an unsolicited 111 is ignored with a warning', () => {
  const a = setup();
  a.ctl.handleMessage(MessageType.AiConsentDecision, decision(true));
  assert.equal(a.ctl.consent.isGranted, false);
  assert.equal(a.timeline.entries.at(-1).severity, 'warning');
  a.ctl.enable(settings);
  a.ctl.handleMessage(MessageType.AiConsentDecision, decision(true));
  assert.equal(a.ctl.stateLine, 'Allowed: "a redacted list of what happens in this session"');
  const b = setup();
  b.ctl.enable(settings);
  b.ctl.handleMessage(MessageType.AiConsentDecision, decision(false));
  assert.equal(b.ctl.stateLine, 'Declined');
});

test('a malformed AI message is ignored with a warning and changes nothing', () => {
  const { ctl, timeline } = setup();
  ctl.enable(settings);
  ctl.handleMessage(MessageType.AiConsentDecision, Uint8Array.of(1));
  ctl.handleMessage(MessageType.AiContext, Uint8Array.of(9, 9, 9));
  assert.equal(ctl.consent.snapshot.phase, 'requested');
  assert.equal(timeline.entries.filter((e) => e.severity === 'warning').length, 2);
});

test('context before a grant is discarded without its text; after a grant it is buffered', () => {
  const { ctl, timeline } = setup();
  ctl.handleMessage(MessageType.AiContext, context('LEAKY-TEXT'));
  assert.equal(ctl.copilot.bufferedItems, 0);
  assert.ok(!JSON.stringify(timeline.entries).includes('LEAKY-TEXT'));
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('fact one'));
  assert.equal(ctl.copilot.bufferedItems, 1);
});

test('suggest produces read-only AI items and sends nothing to the host', async () => {
  const { ctl, sent, timeline } = setup();
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('disk 98% full'));
  const before = sent.length;
  const r = await ctl.suggest('be brief');
  assert.equal(r.status, 'ok');
  assert.equal(ctl.items.length, 1);
  assert.deepEqual({ ...ctl.items[0], id: 0, at: 0 }, { id: 0, at: 0, shared: false, kind: 'suggestion', title: 'Check disk', body: 'Look at free space', command: 'df -h' });
  assert.equal(sent.length, before);
  const inv = timeline.entries.filter((e) => e.kind === Kind.Ai && e.aiEvent === 'invocation');
  assert.equal(inv.length, 1);
  assert.ok(!JSON.stringify(timeline.entries).includes('disk 98% full'));
  assert.ok(!JSON.stringify(timeline.entries).includes('Look at free space'));
});

test('failures show a plain message and add no item', async () => {
  const { ctl } = setup({ answer: () => { throw new AiProviderError(Failure.Network, 'x'); } });
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('x'));
  assert.equal((await ctl.suggest()).status, 'error');
  assert.equal(ctl.message, 'The AI request failed.');
  assert.equal(ctl.items.length, 0);
});

test('the host revoking turns it off, keeps shown items and names who stopped it', async () => {
  const { ctl } = setup();
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('x'));
  await ctl.suggest();
  ctl.handleMessage(MessageType.AiConsentRevoked, encodeAiConsentRevoked());
  assert.equal(ctl.stateLine, 'Turned off by the other person');
  assert.equal(ctl.stoppedBy, 'host');
  assert.equal(ctl.items.length, 1);
  assert.equal(ctl.copilot.bufferedItems, 0);
  assert.equal((await ctl.suggest()).status, 'no-consent');
});

test('turning it off yourself sends 112 and shows Off', () => {
  const { ctl, sent } = setup();
  grant(ctl);
  ctl.turnOff();
  assert.deepEqual(sent.map((m) => m.type), [110, 112]);
  assert.equal(ctl.stateLine, 'Off');
  assert.equal(ctl.stoppedBy, 'you');
  ctl.turnOff();
  assert.equal(sent.length, 2, 'nothing more to revoke');
});

test('Share summary: only a summary item, only while connected, sent as 114, once, and never automatically', async () => {
  const { ctl, sent, state } = setup({ answer: () => ({ text: 'The disk was full.', model: 'm' }) });
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('x'));
  await ctl.summarise();
  assert.equal(ctl.items[0].kind, 'summary');
  assert.equal(sent.filter((m) => m.type === MessageType.AiSummaryOffer).length, 0, 'never automatic');
  const id = ctl.items[0].id;
  state.negotiated = false;
  assert.equal(ctl.shareSummary(id), false);
  state.negotiated = true;
  assert.equal(ctl.shareSummary(id), true);
  assert.equal(ctl.shareSummary(id), false, 'only once');
  const offer = sent.find((m) => m.type === MessageType.AiSummaryOffer);
  const decoded = decodeAiSummaryOffer(offer.bytes);
  assert.equal(decoded.text, 'The disk was full.');
  assert.equal(idToHex(decoded.id).length, 32);
  assert.equal(ctl.shareSummary(99), false);
});

test('a suggestion cannot be shared', async () => {
  const { ctl, sent } = setup();
  grant(ctl);
  ctl.handleMessage(MessageType.AiContext, context('x'));
  await ctl.suggest();
  assert.equal(ctl.shareSummary(ctl.items[0].id), false);
  assert.equal(sent.some((m) => m.type === MessageType.AiSummaryOffer), false);
});

test('after the session ends a summary still works from the retained context; after a revoke it does not', async () => {
  const a = setup({ answer: () => ({ text: 'Done.', model: 'm' }) });
  grant(a.ctl);
  a.ctl.handleMessage(MessageType.AiContext, context('fact'));
  a.ctl.sessionEnded();
  assert.equal(a.ctl.stateLine, 'Off');
  assert.equal((await a.ctl.summarise()).status, 'ok');
  assert.equal(a.ctl.items.length, 1);
  a.state.negotiated = false;
  assert.equal(a.ctl.shareSummary(a.ctl.items[0].id), false, 'cannot share once disconnected');

  const b = setup({ answer: () => ({ text: 'Done.', model: 'm' }) });
  grant(b.ctl);
  b.ctl.handleMessage(MessageType.AiContext, context('fact'));
  b.ctl.turnOff();
  b.ctl.sessionEnded();
  assert.equal((await b.ctl.summarise()).status, 'no-consent');
});

test('changes notify listeners', () => {
  const { ctl } = setup();
  let n = 0;
  ctl.onChange(() => { n++; });
  ctl.enable(settings);
  assert.ok(n >= 1);
});
