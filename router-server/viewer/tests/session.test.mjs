import test from 'node:test';
import assert from 'node:assert/strict';
import { ViewerConnection, iceServersFromTurn, isValidCode, normalizeCode, signalUrl } from '../session.js';
import { Reassembler, chunkFrame, decodeMessage, encodeMessage } from '../framing.js';
import { MessageType, encodeHello } from '../protocol.js';
import { hex } from './helpers.mjs';

class FakeWebSocket {
  constructor(url) { this.url = url; this.sent = []; this.readyState = 0; FakeWebSocket.last = this; }
  send(s) { this.sent.push(JSON.parse(s)); }
  close() { this.readyState = 3; }
  open() { this.readyState = 1; this.onopen(); }
  recv(obj) { this.onmessage({ data: JSON.stringify(obj) }); }
}

class FakeChannel {
  constructor(label) { this.label = label; this.readyState = 'connecting'; this.sent = []; }
  send(b) { this.sent.push(new Uint8Array(b)); }
  close() { this.readyState = 'closed'; }
  open() { this.readyState = 'open'; this.onopen(); }
  deliver(frame) {
    for (const c of chunkFrame(frame)) this.onmessage({ data: c.buffer.slice(c.byteOffset, c.byteOffset + c.byteLength) });
  }
  messages() {
    const r = new Reassembler();
    const out = [];
    for (const c of this.sent) { const f = r.push(c); if (f) out.push(decodeMessage(f)); }
    return out;
  }
}

class FakePeerConnection {
  constructor(cfg) { this.cfg = cfg; this.candidates = []; FakePeerConnection.last = this; }
  async setRemoteDescription(d) { this.remote = d; }
  async createAnswer() { return { type: 'answer', sdp: 'ANSWER' }; }
  async setLocalDescription(d) { this.local = d; }
  async addIceCandidate(c) { this.candidates.push(c); }
  close() { this.closed = true; }
}

const flush = () => new Promise((r) => setTimeout(r, 0));
const location = { protocol: 'http:', host: 'router.test:8080' };

function newConn(aiEnabled = false) {
  const conn = new ViewerConnection({ WebSocketImpl: FakeWebSocket, PeerConnectionImpl: FakePeerConnection, location, aiEnabled });
  const events = [];
  for (const n of ['phase', 'failed', 'ended', 'hostHello', 'jpeg', 'collab', 'ai', 'log']) conn.on(n, (...a) => events.push([n, ...a]));
  return { conn, events };
}

test('normalizeCode / isValidCode', () => {
  assert.equal(normalizeCode(' k7q-2mx '), 'K7Q2MX');
  assert.equal(isValidCode('K7Q2MX'), true);
  assert.equal(isValidCode('K7Q2M0'), false);
  assert.equal(isValidCode('K7Q2M'), false);
});

test('signalUrl follows the page scheme and host', () => {
  assert.equal(signalUrl({ protocol: 'http:', host: 'a:1' }), 'ws://a:1/signal');
  assert.equal(signalUrl({ protocol: 'https:', host: 'a' }), 'wss://a/signal');
});

test('iceServersFromTurn keeps well-formed servers and drops everything else', () => {
  assert.deepEqual(
    iceServersFromTurn({ urls: ['turn:t:3478', 'javascript:x', 5], username: 'u', credential: 'c' }),
    [{ urls: ['turn:t:3478'], username: 'u', credential: 'c' }]);
  assert.deepEqual(iceServersFromTurn(null), []);
  assert.deepEqual(iceServersFromTurn({ urls: ['turn:t'], username: 1, credential: 'c' }), []);
  assert.deepEqual(iceServersFromTurn({ urls: ['http://evil'], username: 'u', credential: 'c' }), []);
});

test('full join: joined, offer, answer, channels open, Hello, HelloAck, Handshake, HandshakeOk', async () => {
  const { conn, events } = newConn();
  conn.join('K7Q2MX');
  const ws = FakeWebSocket.last;
  assert.equal(ws.url, 'ws://router.test:8080/signal');
  ws.open();
  assert.deepEqual(ws.sent[0], { v: 1, type: 'join', code: 'K7Q2MX' });

  ws.recv({ v: 1, type: 'joined', turn: { urls: ['turn:t:3478'], username: 'u', credential: 'c' } });
  await flush();
  const pc = FakePeerConnection.last;
  assert.equal(pc.cfg.iceServers[0].username, 'u');

  ws.recv({ v: 1, type: 'candidate', candidate: 'candidate:early', sdpMid: '0', sdpMLineIndex: 0 });
  ws.recv({ v: 1, type: 'offer', sdp: 'OFFER' });
  await flush(); await flush();
  assert.equal(pc.remote.sdp, 'OFFER');
  assert.deepEqual(ws.sent.at(-1), { v: 1, type: 'answer', sdp: 'ANSWER' });
  assert.equal(pc.candidates.length, 1, 'a candidate that arrived before the offer is applied after it');

  const control = new FakeChannel('control');
  const media = new FakeChannel('media-jpeg');
  pc.ondatachannel({ channel: control });
  pc.ondatachannel({ channel: media });
  control.open();
  assert.equal(control.sent.length, 0, 'no Hello until both channels are open');
  media.open();

  const hello = control.messages();
  assert.equal(hello.length, 1);
  assert.equal(hello[0].type, MessageType.Hello);
  assert.equal(hex(hello[0].data), '0201010107'); // no H.264 decoder in node

  control.deliver(encodeMessage(MessageType.HelloAck, encodeHello({ protocolVersion: 2, role: 2, codecs: 1, maxConcurrentStreams: 1, features: 7 })));
  const afterAck = control.messages();
  assert.equal(afterAck.at(-1).type, MessageType.Handshake);
  assert.equal(afterAck.at(-1).data.length, 0, 'empty secret');
  assert.equal(events.find((e) => e[0] === 'hostHello')[1].features, 7);

  control.deliver(encodeMessage(MessageType.HandshakeOk, new Uint8Array(0)));
  assert.equal(conn.phase, 'waiting');
  assert.equal(conn.mediaChannelOpen, true);

  conn.markMediaStarted();
  assert.equal(conn.phase, 'live');
  conn.close();
});

async function connected(aiEnabled = false) {
  const { conn, events } = newConn(aiEnabled);
  conn.join('K7Q2MX');
  const ws = FakeWebSocket.last;
  ws.open();
  ws.recv({ v: 1, type: 'joined' });
  await flush();
  ws.recv({ v: 1, type: 'offer', sdp: 'OFFER' });
  await flush(); await flush();
  const control = new FakeChannel('control');
  const media = new FakeChannel('media-jpeg');
  FakePeerConnection.last.ondatachannel({ channel: control });
  FakePeerConnection.last.ondatachannel({ channel: media });
  control.open(); media.open();
  return { conn, events, ws, control, media };
}

test('media frames reach the jpeg event; unknown message types are skipped; collab payloads are forwarded', async () => {
  const { conn, events, media, control } = await connected();
  media.deliver(encodeMessage(MessageType.FullScreen, Uint8Array.of(0xff, 0xd8)));
  media.deliver(encodeMessage(250, Uint8Array.of(1)));
  control.deliver(encodeMessage(MessageType.FreezeFrame, new Uint8Array(8)));
  assert.equal(events.filter((e) => e[0] === 'jpeg').length, 1);
  assert.equal(events.find((e) => e[0] === 'collab')[1], MessageType.FreezeFrame);
  assert.equal(conn.phase, 'handshaking');
  conn.close();
});

test('Ping is answered with Pong', async () => {
  const { conn, control } = await connected();
  control.deliver(encodeMessage(MessageType.Ping, Uint8Array.of(1, 2, 3)));
  assert.equal(control.messages().at(-1).type, MessageType.Pong);
  conn.close();
});

test('a signaling error code fails the join with that code', async () => {
  const { conn, events } = newConn();
  conn.join('K7Q2MX');
  FakeWebSocket.last.open();
  FakeWebSocket.last.recv({ v: 1, type: 'error', code: 'code-unknown' });
  await flush();
  assert.deepEqual(events.find((e) => e[0] === 'failed').slice(1, 2), ['code-unknown']);
  assert.equal(conn._code, '', 'the code is dropped from memory on failure');
});

test('HelloRejected fails the session as hello-rejected', async () => {
  const { events, control } = await connected();
  const msg = new TextEncoder().encode('too old');
  const body = new Uint8Array(5 + msg.length);
  body[0] = 1; body[1] = msg.length; body.set(msg, 5);
  control.deliver(encodeMessage(MessageType.HelloRejected, body));
  assert.equal(events.find((e) => e[0] === 'failed')[1], 'hello-rejected');
});

test('Disconnect before media means denied; after media means the host ended', async () => {
  let s = await connected();
  s.control.deliver(encodeMessage(MessageType.Disconnect, new Uint8Array(0)));
  assert.equal(s.events.find((e) => e[0] === 'ended')[1], 'host-denied');

  s = await connected();
  s.conn.markMediaStarted();
  s.control.deliver(encodeMessage(MessageType.Disconnect, new Uint8Array(0)));
  assert.equal(s.events.find((e) => e[0] === 'ended')[1], 'host-ended');
});

test('an oversized frame on a channel fails with protocol and closes', async () => {
  const { conn, events, media } = await connected();
  const big = new Uint8Array(1 + 16384).fill(1); // header "more"
  const lane = conn._channels.get('media-jpeg');
  lane.assembler = new Reassembler(20000);
  media.onmessage({ data: big.buffer.slice(0) });
  media.onmessage({ data: big.buffer.slice(0) });
  assert.equal(events.find((e) => e[0] === 'failed')[1], 'protocol');
  assert.equal(media.readyState, 'closed');
});

test('close() sends bye, closes channels and forgets the code', async () => {
  const { conn, ws, control } = await connected();
  conn.close();
  assert.deepEqual(ws.sent.at(-1), { v: 1, type: 'bye' });
  assert.equal(control.readyState, 'closed');
  assert.equal(conn._code, '');
});

// --- Phase 6: timeline markers and gated AI messages ---

const aiTypes = [MessageType.AiConsentDecision, MessageType.AiConsentRevoked, MessageType.AiContext];

async function aiSession({ viewerAi, hostFeatures, approved }) {
  const s = await connected(viewerAi);
  s.control.deliver(encodeMessage(MessageType.HelloAck, encodeHello({ protocolVersion: 2, role: 2, codecs: 1, maxConcurrentStreams: 1, features: hostFeatures })));
  if (approved) s.conn.markMediaStarted();
  return s;
}

test('the Hello advertises AiCopilot only when an AI origin is configured', async () => {
  const off = await connected(false);
  assert.equal(hex(off.control.messages()[0].data), '0201010107');
  off.conn.close();
  const on = await connected(true);
  assert.equal(hex(on.control.messages()[0].data), '020101010f');
  on.conn.close();
});

test('TimelineMarker (101) is forwarded as collab', async () => {
  const { conn, events, control } = await connected();
  control.deliver(encodeMessage(MessageType.TimelineMarker, new Uint8Array(26)));
  assert.equal(events.find((e) => e[0] === 'collab')[1], MessageType.TimelineMarker);
  conn.close();
});

test('AI messages from the host reach the ai event only after approval with both Hellos advertising AiCopilot', async () => {
  for (const [name, opts, expected] of [
    ['approved and both advertise', { viewerAi: true, hostFeatures: 15, approved: true }, true],
    ['not approved yet', { viewerAi: true, hostFeatures: 15, approved: false }, false],
    ['host did not advertise', { viewerAi: true, hostFeatures: 7, approved: true }, false],
    ['viewer did not advertise', { viewerAi: false, hostFeatures: 15, approved: true }, false],
  ]) {
    const { conn, events, control } = await aiSession(opts);
    for (const t of aiTypes) control.deliver(encodeMessage(t, new Uint8Array(2)));
    assert.equal(events.filter((e) => e[0] === 'ai').length, expected ? aiTypes.length : 0, name);
    assert.equal(conn.aiNegotiated, expected, name);
    conn.close();
  }
});

test('viewer-to-host AI types arriving from the host are dropped with a warning and the connection stays up', async () => {
  const { conn, events, control } = await aiSession({ viewerAi: true, hostFeatures: 15, approved: true });
  control.deliver(encodeMessage(MessageType.AiConsentRequest, new Uint8Array(4)));
  control.deliver(encodeMessage(MessageType.AiSummaryOffer, new Uint8Array(4)));
  assert.equal(events.filter((e) => e[0] === 'ai').length, 0);
  assert.equal(events.filter((e) => e[0] === 'log' && e[1] === 'warning').length, 2);
  assert.notEqual(conn.phase, 'failed');
  conn.close();
});

test('sendAi sends only 110, 112 and 114, and only when negotiated', async () => {
  const ok = await aiSession({ viewerAi: true, hostFeatures: 15, approved: true });
  const before = ok.control.messages().length;
  assert.equal(ok.conn.sendAi(MessageType.AiConsentRequest, Uint8Array.of(1, 1, 0, 0)), true);
  assert.equal(ok.conn.sendAi(MessageType.AiConsentRevoked, new Uint8Array(0)), true);
  assert.equal(ok.conn.sendAi(MessageType.AiSummaryOffer, new Uint8Array(20)), true);
  assert.equal(ok.conn.sendAi(MessageType.AiConsentDecision, new Uint8Array(2)), false);
  assert.equal(ok.conn.sendAi(MessageType.AiContext, new Uint8Array(8)), false);
  assert.equal(ok.conn.sendAi(MessageType.Pong, new Uint8Array(0)), false);
  assert.deepEqual(ok.control.messages().slice(before).map((m) => m.type), [110, 112, 114]);
  ok.conn.close();
  const off = await aiSession({ viewerAi: true, hostFeatures: 7, approved: true });
  assert.equal(off.conn.sendAi(MessageType.AiConsentRequest, Uint8Array.of(1, 1, 0, 0)), false);
  off.conn.close();
});
