// Joins a session as the answerer: /signal (docs/SIGNALING.md) -> WebRTC -> Hello/Handshake
// (docs/PROTOCOL.md). The host offers and creates the `control` and `media-jpeg` channels; this
// side keeps both open. The session code lives only in this object's memory.
import { Reassembler, chunkFrame, decodeMessage, encodeMessage, ProtocolError } from './framing.js';
import {
  Features, MessageType, PROTOCOL_VERSION, buildViewerHello, browserCanDecodeH264, decodeHello, decodeHelloRejected,
  decodeScreenDelta, decodeStreamFrame,
} from './protocol.js';

export const CONTROL_LABEL = 'control';
export const MEDIA_LABEL = 'media-jpeg';
export const MAX_SIGNAL_FRAME = 64 * 1024;
export const ESTABLISH_TIMEOUT_MS = 30000;
const MAX_ICE_SERVER_URLS = 8;
const CODE_PATTERN = /^[A-HJ-NP-Z2-9]{6}$/;

/** Normalise what a person typed: trim, upper-case, drop spaces and dashes. */
export function normalizeCode(raw) {
  return String(raw ?? '').toUpperCase().replace(/[\s-]+/g, '');
}

export function isValidCode(code) {
  return CODE_PATTERN.test(code);
}

/** Pick usable ICE servers out of the router's `turn` object; anything unexpected is dropped. */
export function iceServersFromTurn(turn) {
  if (!turn || typeof turn !== 'object') return [];
  const urls = Array.isArray(turn.urls) ? turn.urls : [];
  const ok = urls.filter((u) => typeof u === 'string' && u.length <= 256 && /^(turns?|stuns?):/i.test(u)).slice(0, MAX_ICE_SERVER_URLS);
  if (ok.length === 0 || typeof turn.username !== 'string' || typeof turn.credential !== 'string') return [];
  return [{ urls: ok, username: turn.username.slice(0, 256), credential: turn.credential.slice(0, 512) }];
}

export function signalUrl(loc = globalThis.location) {
  const scheme = loc.protocol === 'https:' ? 'wss:' : 'ws:';
  return `${scheme}//${loc.host}/signal`;
}

/**
 * Events (via on(name, fn)):
 *  phase(name)       signaling | negotiating | handshaking | waiting | live
 *  track(track)      a video track arrived (H.264 path)
 *  jpeg(frame)       {kind:'full', image} | {kind:'delta', x,y,width,height,image} | {kind:'stream', ...frame}
 *  collab(type,data) AnnotationOp / FreezeFrame / BookmarkOp / TimelineMarker payload bytes (decoded by the caller)
 *  ai(type,data)     AiConsentDecision / AiConsentRevoked / AiContext payload bytes; only after the host approved the
 *                    session and only when both Hellos advertise AiCopilot (decoded by the caller)
 *  hostHello(hello)  the host's HelloAck, with its Features
 *  failed(reason, detail)  terminal; reason is one of the strings in messages.js
 *  ended(reason)     the host ended or denied a session that had been established
 *  log(kind, text)   timeline-worthy notes
 */
export class ViewerConnection {
  /** `aiEnabled`: advertise AiCopilot in the Hello. True only when the operator configured an AI origin. */
  constructor({ WebSocketImpl = globalThis.WebSocket, PeerConnectionImpl = globalThis.RTCPeerConnection, location = globalThis.location, aiEnabled = false } = {}) {
    this._aiEnabled = aiEnabled === true;
    this._WebSocket = WebSocketImpl;
    this._PeerConnection = PeerConnectionImpl;
    this._location = location;
    this._handlers = new Map();
    this._channels = new Map(); // label -> { dc, assembler }
    this._pendingCandidates = [];
    this._chain = Promise.resolve();
    this._closed = false;
    this._code = null;
    this.phase = 'idle';
    this.hostHello = null;
    this.h264Offered = false;
    this._gotHandshakeOk = false;
    this._mediaStarted = false;
    this._helloSent = false;
    this._establishTimer = null;
  }

  on(name, fn) {
    if (!this._handlers.has(name)) this._handlers.set(name, []);
    this._handlers.get(name).push(fn);
    return this;
  }

  _emit(name, ...args) {
    for (const fn of this._handlers.get(name) ?? []) {
      try { fn(...args); } catch (e) { console.error('viewer handler failed', e); }
    }
  }

  _setPhase(p) {
    this.phase = p;
    this._emit('phase', p);
  }

  /** Start joining. `code` must already be normalised and valid. */
  join(code) {
    if (this._code !== null) throw new Error('join() already called');
    this._code = code;
    this._setPhase('signaling');
    let ws;
    try {
      ws = new this._WebSocket(signalUrl(this._location));
    } catch (e) {
      this._fail('signal-unreachable', String(e));
      return;
    }
    this._ws = ws;
    ws.onopen = () => this._sendSignal({ type: 'join', code: this._code });
    ws.onmessage = (ev) => this._onSignalFrame(ev.data);
    ws.onerror = () => { /* onclose follows and carries the outcome */ };
    ws.onclose = () => {
      if (this._closed) return;
      if (this.phase === 'signaling') { this._fail('signal-unreachable'); return; }
      if (this.phase === 'negotiating') this._fail('peer-left');
      // Once the data channels are up, the signaling socket is no longer needed.
    };
  }

  _sendSignal(obj) {
    if (this._ws?.readyState !== 1) return;
    this._ws.send(JSON.stringify({ v: 1, ...obj }));
  }

  _onSignalFrame(data) {
    if (typeof data !== 'string' || data.length > MAX_SIGNAL_FRAME) { this._fail('protocol', 'bad signaling frame'); return; }
    let msg;
    try { msg = JSON.parse(data); } catch { this._fail('protocol', 'signaling frame is not JSON'); return; }
    if (msg === null || typeof msg !== 'object' || typeof msg.type !== 'string') { this._fail('protocol', 'signaling frame has no type'); return; }
    // Offer/candidate handling is async and must stay in arrival order.
    this._chain = this._chain.then(() => this._onSignal(msg)).catch((e) => this._fail('negotiation-failed', String(e?.message ?? e)));
  }

  async _onSignal(msg) {
    if (this._closed) return;
    switch (msg.type) {
      case 'joined':
        this._setPhase('negotiating');
        this._createPeerConnection(iceServersFromTurn(msg.turn));
        this._establishTimer = setTimeout(() => this._fail('ice-failed', 'timed out'), ESTABLISH_TIMEOUT_MS);
        break;
      case 'offer': {
        if (!this._pc || typeof msg.sdp !== 'string' || msg.sdp.length > MAX_SIGNAL_FRAME) throw new ProtocolError('bad offer');
        await this._pc.setRemoteDescription({ type: 'offer', sdp: msg.sdp });
        this._remoteSet = true;
        for (const c of this._pendingCandidates.splice(0)) await this._addCandidate(c);
        const answer = await this._pc.createAnswer();
        await this._pc.setLocalDescription(answer);
        this._sendSignal({ type: 'answer', sdp: answer.sdp });
        break;
      }
      case 'candidate':
        if (typeof msg.candidate !== 'string' || msg.candidate.length > 2048) break;
        if (!this._remoteSet) this._pendingCandidates.push(msg);
        else await this._addCandidate(msg);
        break;
      case 'end-of-candidates':
        break;
      case 'bye':
      case 'peer-left':
        if (this.phase === 'negotiating') this._fail('peer-left');
        break;
      case 'error':
        this._fail(typeof msg.code === 'string' ? msg.code : 'bad-message');
        break;
      default:
        break; // unknown types are ignored, like the router does
    }
  }

  async _addCandidate(c) {
    try {
      await this._pc.addIceCandidate({
        candidate: c.candidate,
        sdpMid: typeof c.sdpMid === 'string' ? c.sdpMid : null,
        sdpMLineIndex: Number.isInteger(c.sdpMLineIndex) ? c.sdpMLineIndex : null,
      });
    } catch (e) {
      this._emit('log', 'warning', 'A network candidate from the host was not usable.');
    }
  }

  _createPeerConnection(iceServers) {
    const pc = new this._PeerConnection({ iceServers });
    this._pc = pc;
    pc.onicecandidate = (ev) => {
      if (ev.candidate) {
        this._sendSignal({
          type: 'candidate',
          candidate: ev.candidate.candidate,
          sdpMid: ev.candidate.sdpMid ?? null,
          sdpMLineIndex: ev.candidate.sdpMLineIndex ?? null,
        });
      } else {
        this._sendSignal({ type: 'end-of-candidates' });
      }
    };
    pc.oniceconnectionstatechange = () => {
      if (pc.iceConnectionState === 'failed') this._fail('ice-failed');
    };
    pc.ontrack = (ev) => {
      if (ev.track?.kind === 'video') this._emit('track', ev.track, ev.streams?.[0] ?? null);
    };
    pc.ondatachannel = (ev) => this._onDataChannel(ev.channel);
  }

  _onDataChannel(dc) {
    if (dc.label !== CONTROL_LABEL && dc.label !== MEDIA_LABEL) return; // not ours; leave it alone
    dc.binaryType = 'arraybuffer';
    const lane = { dc, assembler: new Reassembler() };
    this._channels.set(dc.label, lane);
    dc.onopen = () => this._maybeConnected();
    dc.onclose = () => this._onChannelClosed(dc.label);
    dc.onerror = () => { /* close follows */ };
    dc.onmessage = (ev) => this._onChannelData(dc.label, lane, ev.data);
    if (dc.readyState === 'open') this._maybeConnected();
  }

  _maybeConnected() {
    const control = this._channels.get(CONTROL_LABEL);
    const media = this._channels.get(MEDIA_LABEL);
    if (this._helloSent || control?.dc.readyState !== 'open' || media?.dc.readyState !== 'open') return;
    this._helloSent = true;
    clearTimeout(this._establishTimer);
    this._setPhase('handshaking');
    this.h264Offered = browserCanDecodeH264();
    this._sendControl(MessageType.Hello, buildViewerHello({ h264: this.h264Offered, ai: this._aiEnabled }));
    this._emit('log', 'lifecycle', 'Connected to the host');
  }

  _onChannelClosed(label) {
    if (this._closed) return;
    if (this.phase === 'waiting') this._end('host-denied');
    else if (this.phase === 'live') this._end('host-disconnected');
    else if (this.phase === 'handshaking') this._fail(this.hostHello ? 'host-denied' : 'host-unanswered', label);
    else this._fail('ice-failed', `${label} channel closed`);
  }

  _onChannelData(label, lane, data) {
    if (!(data instanceof ArrayBuffer)) return;
    let frame;
    try {
      frame = lane.assembler.push(new Uint8Array(data));
    } catch (e) {
      this._fail('protocol', e.message);
      return;
    }
    if (frame === null) return;
    let msg;
    try {
      msg = decodeMessage(frame);
    } catch (e) {
      this._fail('protocol', e.message);
      return;
    }
    try {
      this._dispatch(label, msg);
    } catch (e) {
      // A malformed payload inside a well-framed message: skip it, keep the session.
      this._emit('log', 'error', `Ignored a malformed message (type ${msg.type})`);
    }
  }

  _dispatch(label, msg) {
    const { type, data } = msg;
    switch (type) {
      case MessageType.HelloAck: {
        const hello = decodeHello(data);
        if (hello.protocolVersion !== PROTOCOL_VERSION) { this._fail('hello-rejected', 'version'); return; }
        this.hostHello = hello;
        this._sendControl(MessageType.Handshake, new Uint8Array(0)); // relay sessions use an empty secret
        this._emit('hostHello', hello);
        break;
      }
      case MessageType.HelloRejected: {
        const rej = decodeHelloRejected(data);
        this._fail('hello-rejected', rej.message);
        break;
      }
      case MessageType.HandshakeOk:
        this._gotHandshakeOk = true;
        this._setPhase('waiting');
        break;
      case MessageType.HandshakeFailed:
        this._fail('handshake-failed');
        break;
      case MessageType.Disconnect:
        this._end(this._mediaStarted ? 'host-ended' : 'host-denied');
        break;
      case MessageType.Ping:
        if (data.length <= 64) this._sendControl(MessageType.Pong, data.slice());
        break;
      case MessageType.FullScreen:
        if (data.length === 0 || data.length > 32 * 1024 * 1024) break;
        this._media({ kind: 'full', image: data });
        break;
      case MessageType.ScreenDelta:
        this._media({ kind: 'delta', ...decodeScreenDelta(data) });
        break;
      case MessageType.StreamFrame:
        this._media({ kind: 'stream', ...decodeStreamFrame(data) });
        break;
      case MessageType.AnnotationOp:
      case MessageType.FreezeFrame:
      case MessageType.BookmarkOp:
      case MessageType.TimelineMarker:
        this._emit('collab', type, data);
        break;
      case MessageType.AiConsentDecision:
      case MessageType.AiConsentRevoked:
      case MessageType.AiContext:
        if (this.aiNegotiated) this._emit('ai', type, data);
        break; // otherwise dropped: no approval yet, or one of the Hellos did not advertise AiCopilot
      case MessageType.AiConsentRequest:
      case MessageType.AiSummaryOffer:
        // Viewer-to-host messages arriving at the viewer are malformed: drop, warn, keep the connection.
        if (this.aiNegotiated) this._emit('log', 'warning', `Dropped a message the host should not send (type ${type})`);
        break;
      default:
        break; // unknown or irrelevant types are skipped
    }
  }

  _media(frame) {
    this._emit('jpeg', frame);
  }

  /** Called by the UI when the first picture (JPEG or video) is on screen. */
  markMediaStarted() {
    if (this._mediaStarted || this._closed) return;
    this._mediaStarted = true;
    this._setPhase('live');
    this._emit('log', 'lifecycle', 'The host allowed the session; the picture started');
  }

  get mediaStarted() {
    return this._mediaStarted;
  }

  /** True once the host approved the session and both Hellos advertise AiCopilot. */
  get aiNegotiated() {
    return this._aiEnabled && this._mediaStarted && !this._closed
      && ((this.hostHello?.features ?? 0) & Features.AiCopilot) !== 0;
  }

  /** Send an AI message (110, 112 or 114 only). Refused unless AI is negotiated and the session is live. */
  sendAi(type, data) {
    if (type !== MessageType.AiConsentRequest && type !== MessageType.AiConsentRevoked && type !== MessageType.AiSummaryOffer) return false;
    if (!this.aiNegotiated) return false;
    return this._sendControl(type, data);
  }

  _sendControl(type, data) {
    return this._send(CONTROL_LABEL, encodeMessage(type, data));
  }

  /** Send one message on the control channel. Returns false when it could not be queued. */
  sendControl(type, data) {
    return this._sendControl(type, data);
  }

  _send(label, frame) {
    const lane = this._channels.get(label);
    if (!lane || lane.dc.readyState !== 'open') return false;
    try {
      for (const chunk of chunkFrame(frame)) lane.dc.send(chunk);
      return true;
    } catch {
      return false;
    }
  }

  get connected() {
    return !this._closed && this._channels.get(CONTROL_LABEL)?.dc.readyState === 'open';
  }

  get mediaChannelOpen() {
    return this._channels.get(MEDIA_LABEL)?.dc.readyState === 'open';
  }

  _fail(reason, detail) {
    if (this._closed) return;
    if (reason === 'ice-failed' && (this.phase === 'waiting' || this.phase === 'live')) { this._end('connection-lost'); return; }
    this.close();
    this._emit('failed', reason, detail);
  }

  _end(reason) {
    if (this._closed) return;
    this.close();
    this._emit('ended', reason);
  }

  /** Close everything. Safe to call more than once. */
  close() {
    if (this._closed) return;
    this._closed = true;
    clearTimeout(this._establishTimer);
    if (this._ws?.readyState === 1) this._sendSignal({ type: 'bye' });
    try { this._ws?.close(); } catch { /* already closed */ }
    for (const { dc } of this._channels.values()) { try { dc.close(); } catch { /* ignore */ } }
    try { this._pc?.close(); } catch { /* ignore */ }
    this._code = '';
  }
}
