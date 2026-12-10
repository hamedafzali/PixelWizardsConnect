// Architecture rules for the browser AI helper (ADR-002 B5): it can only read text it was given, ask a
// language model for text, and show or copy that text. It cannot reach any input or clipboard-read path.
// These tests read the source of the AI modules and fail when one of them steps outside the rules.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { MessageType } from '../protocol.js';
import {
  encoderRefs, importSpecifiers, importedNames, messageTypeRefs, scanAiModules, sentMessageTypes,
} from './ai-scan.mjs';

const viewerDir = new URL('../', import.meta.url);
const read = (name) => readFileSync(new URL(name, viewerDir), 'utf8');

const AI_MODULES = ['ai-consent.js', 'ai-prompts.js', 'ai-provider.js', 'copilot.js', 'ai-controller.js', 'ai-panel.js'];
const sources = Object.fromEntries(AI_MODULES.map((n) => [n, read(n)]));

const RULES = {
  // protocol / collab / framing / timeline, plus the AI modules themselves (added by the scanner)
  allowedImports: ['./protocol.js', './collab.js', './framing.js', './timeline.js'],
  // The panel needs the page context (DOM glue). It is scanned for everything else like the rest.
  extraImports: { 'ai-panel.js': ['./app.js'] },
  allowedEncoders: ['encodeAiConsentRequest', 'encodeAiConsentRevoked', 'encodeAiSummaryOffer'],
  allowedMessageTypes: ['AiConsentRequest', 'AiConsentDecision', 'AiConsentRevoked', 'AiContext', 'AiSummaryOffer'],
  clipboardWriteIn: ['ai-panel.js'],
  fetchIn: ['ai-provider.js'],
};

test('the AI modules import only the allow-list (protocol, collab, framing, timeline and each other)', () => {
  assert.deepEqual(scanAiModules(sources, RULES), []);
  for (const [name, src] of Object.entries(sources)) {
    for (const spec of importSpecifiers(src)) {
      assert.ok(spec.startsWith('./'), `${name}: ${spec} is not a relative module`);
    }
  }
  // the inputs and the page-wide modules are not reachable from the logic modules
  for (const name of AI_MODULES.filter((n) => n !== 'ai-panel.js')) {
    assert.ok(!importSpecifiers(sources[name]).includes('./app.js'), `${name} must not import app.js`);
    assert.ok(!importSpecifiers(sources[name]).includes('./session.js'), `${name} must not import session.js`);
    assert.ok(!importSpecifiers(sources[name]).includes('./workbench.js'), `${name} must not import workbench.js`);
  }
});

test('the only message types the AI modules can encode or send are 110, 112 and 114', () => {
  const encoders = new Set();
  const sent = new Set();
  for (const src of Object.values(sources)) {
    for (const e of encoderRefs(src)) encoders.add(e);
    for (const t of sentMessageTypes(src)) sent.add(t);
    // nothing may be imported from the protocol modules that encodes something else
    for (const spec of ['./collab.js', './protocol.js', './framing.js']) {
      for (const n of importedNames(src, spec)) {
        if (n.startsWith('encode')) assert.ok(RULES.allowedEncoders.includes(n), `imports encoder ${n}`);
      }
    }
  }
  assert.deepEqual([...encoders].sort(), ['encodeAiConsentRequest', 'encodeAiConsentRevoked', 'encodeAiSummaryOffer']);
  assert.deepEqual([...sent].sort(), ['AiConsentRequest', 'AiConsentRevoked', 'AiSummaryOffer']);
  assert.deepEqual([...sent].map((t) => MessageType[t]).sort((a, b) => a - b), [110, 112, 114]);
  // and the session-level guard enforces the same three
  const session = read('session.js');
  assert.match(session, /sendAi\(type, data\) \{\s*if \(type !== MessageType\.AiConsentRequest && type !== MessageType\.AiConsentRevoked && type !== MessageType\.AiSummaryOffer\) return false;/);
  for (const t of Object.values(sources).flatMap(messageTypeRefs)) assert.ok(RULES.allowedMessageTypes.includes(t), t);
});

test('the browser MessageType table has no input or clipboard types', () => {
  const names = Object.keys(MessageType);
  for (const name of names) {
    assert.ok(!/input|mouse|key|click|clipboard|paste|scroll|wheel|type(?!s)|file|exec|command|shell|touch|gesture/i.test(name), `suspicious message type ${name}`);
  }
  // The whole table is pinned: adding a type is a deliberate act that must also update this list.
  assert.deepEqual(names.sort(), [
    'AiConsentDecision', 'AiConsentRequest', 'AiConsentRevoked', 'AiContext', 'AiSummaryOffer', 'AnnotationOp', 'BookmarkOp',
    'Disconnect', 'FreezeFrame', 'FullScreen', 'Handshake', 'HandshakeFailed', 'HandshakeOk', 'Hello', 'HelloAck', 'HelloRejected',
    'Ping', 'Pong', 'ScreenDelta', 'ScreenSize', 'StreamFrame', 'TimelineMarker',
  ]);
  // Remote-input and clipboard values from the C# table must stay out of the browser's table.
  const values = Object.values(MessageType);
  assert.equal(new Set(values).size, values.length);
});

test('the AI panel can copy text but never read the clipboard or touch other storage', () => {
  const panel = sources['ai-panel.js'];
  assert.ok(panel.includes('navigator.clipboard.writeText'));
  assert.ok(!/clipboard\.(read|readText)/.test(panel));
  for (const [name, src] of Object.entries(sources)) {
    assert.ok(!/localStorage|sessionStorage|indexedDB|document\.cookie/.test(src), `${name} persists something`);
    assert.ok(!/innerHTML|outerHTML|insertAdjacentHTML/.test(src), `${name} writes markup`);
  }
});

test('the panel offers exactly one item action plus the explicit summary share', () => {
  const panel = sources['ai-panel.js'];
  // every label given to an item button (the `copy` and `share` buttons built in item())
  const labels = [...panel.matchAll(/\b(?:copy|share)\.textContent = (?:it\.shared \? '([^']*)' : )?'([^']+)'/g)].flatMap((m) => [m[1], m[2]]).filter(Boolean);
  assert.equal([...panel.matchAll(/createElement\('button'\)/g)].length, 2, 'an item can have only these two buttons');
  for (const forbidden of [/\brun\b/i, /\bapply\b/i, /\btype\b/i, /send to host/i, /\bexecute\b/i]) {
    assert.ok(!labels.some((l) => forbidden.test(l)), `an item action matches ${forbidden}`);
  }
  assert.ok(labels.includes('Copy text'));
  assert.ok(labels.includes('Share summary with host'));
});

test('the scanner catches violations (fixture)', () => {
  const bad = readFileSync(new URL('./fixtures-ai/violation.js.txt', import.meta.url), 'utf8');
  const found = scanAiModules({ 'copilot.js': bad }, RULES);
  const joined = found.join('\n');
  assert.match(joined, /imports \.\/media\.js/);
  assert.match(joined, /imports \.\/session\.js/);
  assert.match(joined, /imports https:\/\/cdn\.example\.org\/x\.js/);
  assert.match(joined, /imports \.\/dyn\.js/);
  assert.match(joined, /encodeAnnotationOp/);
  assert.match(joined, /encodeMessage/);
  assert.match(joined, /MessageType\.AnnotationOp/);
  assert.match(joined, /uses sendControl/);
  assert.match(joined, /uses readText/);
  assert.match(joined, /uses innerHTML/);
  assert.match(joined, /writes the clipboard/);
  assert.match(joined, /calls fetch/);
  assert.deepEqual(sentMessageTypes(bad), ['AnnotationOp']);
  // a clean module produces nothing, so the findings above come from the fixture and not the rules
  assert.deepEqual(scanAiModules({ 'copilot.js': "import { Kind } from './timeline.js';\nexport const x = Kind;" }, RULES), []);
});

test('the scanner flags each rule on its own', () => {
  const one = (src) => scanAiModules({ 'copilot.js': src }, RULES);
  assert.equal(one("import { ctx } from './app.js';").length, 1);
  assert.equal(one("export * from './workbench.js';").length, 1);
  assert.equal(one("const m = await import('./x.js');").length, 1);
  assert.equal(one('const m = await import(name);').length, 1);
  assert.equal(one('conn.sendControl(1, x);').length, 1);
  assert.ok(one('navigator.clipboard.readText();').length >= 1);
  assert.equal(one('const t = MessageType.Pong;').length, 1);
  assert.deepEqual(one('const t = MessageType.AiContext;'), []);
});
