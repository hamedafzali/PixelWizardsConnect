import test from 'node:test';
import assert from 'node:assert/strict';
import { loadAiOrigins, parseAiOrigins, validAiOrigin } from '../config.js';

test('valid origins are normalized; everything else is rejected', () => {
  assert.equal(validAiOrigin('https://llm.example.org'), 'https://llm.example.org');
  assert.equal(validAiOrigin('https://LLM.example.org:8443'), 'https://llm.example.org:8443');
  assert.equal(validAiOrigin('http://localhost:11434'), 'http://localhost:11434');
  assert.equal(validAiOrigin('http://127.0.0.1:11434'), 'http://127.0.0.1:11434');
  assert.equal(validAiOrigin('http://[::1]:11434'), 'http://[::1]:11434');
  for (const bad of ['', 'llm.example.org', 'http://203.0.113.7:11434', 'http://llm.example.org', 'ftp://x.example.org', 'https://*.example.org',
    'https://llm.example.org/', 'https://llm.example.org/v1', 'https://llm.example.org?x=1', 'https://u:p@llm.example.org',
    'https://llm.example.org;', "https://llm.example.org'", 'https://llm .example.org', 'https://llm.example.org\n', 42, null, undefined]) {
    assert.equal(validAiOrigin(bad), null, String(bad));
  }
});

test('parseAiOrigins tolerates junk and deduplicates', () => {
  assert.deepEqual(parseAiOrigins({ aiOrigins: ['https://a.example.org', 'https://A.example.org', 'nope', 7, 'http://localhost:1'] }), ['https://a.example.org', 'http://localhost:1']);
  assert.deepEqual(parseAiOrigins(null), []);
  assert.deepEqual(parseAiOrigins({}), []);
  assert.deepEqual(parseAiOrigins({ aiOrigins: 'https://a.example.org' }), []);
});

test('loadAiOrigins: success, non-200, bad json and network failure all fail closed', async () => {
  const ok = async (url, init) => { assert.equal(url, './config.json'); assert.equal(init.credentials, 'omit'); return { ok: true, json: async () => ({ aiOrigins: ['https://a.example.org'] }) }; };
  assert.deepEqual(await loadAiOrigins(ok), ['https://a.example.org']);
  assert.deepEqual(await loadAiOrigins(async () => ({ ok: false })), []);
  assert.deepEqual(await loadAiOrigins(async () => ({ ok: true, json: async () => { throw new SyntaxError('x'); } })), []);
  assert.deepEqual(await loadAiOrigins(async () => { throw new TypeError('offline'); }), []);
});
