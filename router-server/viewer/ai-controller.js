// Glue between the session, the consent mirror, the copilot and the provider. No DOM here.
//
// The only messages this module can send are AiConsentRequest (110), AiConsentRevoked (112) and
// AiSummaryOffer (114), and only through the injected `send`. It cannot express input, clipboard or any
// action on the host: AI answers become read-only text items, and the one thing a person can do with
// an item is copy it (in the panel) or, for a summary, choose to share it with the host.
import { AiConsent, EndReason, Phase } from './ai-consent.js';
import { AiProviderError, OpenAiCompatibleProvider } from './ai-provider.js';
import { Copilot, Status } from './copilot.js';
import {
  AiScopes, decodeAiConsentDecision, decodeAiConsentRevoked, decodeAiContext, encodeAiConsentRequest, encodeAiConsentRevoked,
  encodeAiSummaryOffer, newId,
} from './collab.js';
import { ProtocolError } from './framing.js';
import { MessageType } from './protocol.js';
import { Kind, Severity } from './timeline.js';

export const REASON_NOT_CONFIGURED = 'Disabled: not configured on this server.';
export const REASON_HOST_UNSUPPORTED = "The other person's app does not support the AI helper.";
export const REASON_NOT_CONNECTED = 'Connect to a session first. The AI helper is only available while you are connected.';

const STATUS_TEXT = {
  [Status.NoConsent]: 'The AI helper is not allowed right now.',
  [Status.NothingToSend]: 'There is nothing to send yet. Add a note or wait for session events.',
  [Status.Busy]: 'The AI helper is already working.',
  [Status.Cancelled]: 'Cancelled.',
  [Status.Timeout]: 'The AI server did not answer in time.',
  [Status.Error]: 'The AI request failed.',
};

export class AiController {
  /**
   * @param {{send:(type:number, bytes:Uint8Array)=>boolean, timeline:object, allowedOrigins:string[],
   *          isNegotiated:()=>boolean, makeProvider?:(settings:object)=>object, now?:()=>number}} o
   */
  constructor({ send, timeline, allowedOrigins, isNegotiated, makeProvider, now = () => Date.now() }) {
    this._send = send;
    this._timeline = timeline;
    this._allowed = allowedOrigins;
    this._isNegotiated = isNegotiated;
    this._makeProvider = makeProvider ?? ((s) => new OpenAiCompatibleProvider({ ...s, allowedOrigins }));
    this.consent = new AiConsent();
    this.copilot = new Copilot({ consent: this.consent, timeline, now });
    this.items = [];
    this.stoppedBy = null; // 'host' | 'you' | null: who ended the last grant
    this.message = '';     // the latest plain-language status or error for the panel
    this.provider = null;  // held in memory only; its API key never leaves it
    this._listeners = [];
    this._seq = 0;
    this.consent.onChange((snap) => this._onConsent(snap));
    this.copilot.onStarted(() => this._notify());
    this.copilot.onFinished(() => this._notify());
  }

  onChange(fn) { this._listeners.push(fn); }
  _notify() { for (const fn of this._listeners) { try { fn(); } catch (e) { console.error(e); } } }
  _log(severity, text) { this._timeline.add(Kind.Ai, severity, text); }

  get available() { return this.allowedOrigins.length > 0; }
  get allowedOrigins() { return this._allowed; }
  get canEnable() { return this._isNegotiated() && this.consent.snapshot.phase === Phase.Off; }
  get connected() { return this._isNegotiated(); }

  /** The always-visible consent state, as the exact words the panel shows. */
  get stateLine() {
    const snap = this.consent.snapshot;
    if (snap.phase === Phase.Requested) return "Waiting for the other person's permission";
    if (snap.phase === Phase.Granted) return 'Allowed: "a redacted list of what happens in this session"';
    if (snap.endReason === EndReason.Denied) return 'Declined';
    if (snap.endReason === EndReason.Revoked && this.stoppedBy === 'host') return 'Turned off by the other person';
    return 'Off';
  }

  _onConsent(snap) {
    if (snap.phase === Phase.Requested) this._log(Severity.Info, 'AI helper: asked the other person for permission');
    else if (snap.phase === Phase.Granted) { this.stoppedBy = null; this._log(Severity.Info, 'AI helper: allowed by the other person (session timeline only)'); }
    else if (snap.previousPhase !== Phase.Off) {
      if (snap.endReason === EndReason.Denied) this._log(Severity.Info, 'AI helper: the other person declined');
      else if (snap.endReason === EndReason.Revoked) this._log(Severity.Info, `AI helper: turned off by ${this.stoppedBy === 'host' ? 'the other person' : 'you'}`);
      else if (snap.endReason === EndReason.SessionEnded) this._log(Severity.Info, 'AI helper: ended with the session');
    }
    this._notify();
  }

  /** Ask for permission. Nothing is sent to the AI server and no context flows until the host allows it. */
  enable({ endpoint, model, apiKey }) {
    if (!this.available) return this._fail(REASON_NOT_CONFIGURED);
    if (!this._isNegotiated()) return this._fail(REASON_NOT_CONNECTED);
    if (this.consent.snapshot.phase !== Phase.Off) return this._fail('The AI helper is already on or waiting.');
    let provider;
    try {
      provider = this._makeProvider({ endpoint, model, apiKey });
    } catch (e) {
      return this._fail(e instanceof AiProviderError ? e.message : 'The AI settings are not valid.');
    }
    const request = { scopes: AiScopes.Timeline, providerKind: provider.kind, name: provider.displayName };
    this.provider = provider;
    this.message = '';
    if (!this.consent.tryRequest(request)) return this._fail('The AI helper could not ask for permission.');
    let sent = false;
    try { sent = this._send(MessageType.AiConsentRequest, encodeAiConsentRequest(request)); } catch { sent = false; }
    if (!sent) {
      this.stoppedBy = 'you';
      this.consent.revoke();
      return this._fail('Could not reach the other person. Nothing was shared.');
    }
    return { ok: true };
  }

  _fail(message) {
    this.message = message;
    this._notify();
    return { ok: false, message };
  }

  /** Withdraw consent from this side. */
  turnOff() {
    this.copilot.cancel();
    this.stoppedBy = 'you';
    if (this.consent.revoke()) {
      try { this._send(MessageType.AiConsentRevoked, encodeAiConsentRevoked()); } catch { /* the session may already be gone */ }
    }
  }

  /** The session (or the connection) ended: abort work, keep shown items, keep context for a summary. */
  sessionEnded() {
    this.consent.reset();
    this._notify();
  }

  /** A decoded-on-arrival message from the host (111, 112, 113), already gated by the session. */
  handleMessage(type, data) {
    try {
      if (type === MessageType.AiConsentDecision) {
        const d = decodeAiConsentDecision(data);
        if (!this.consent.tryDecide(d.granted, d.scopesGranted)) this._log(Severity.Warning, 'Ignored an AI permission answer that did not match a request');
      } else if (type === MessageType.AiConsentRevoked) {
        decodeAiConsentRevoked(data);
        this.copilot.cancel();
        this.stoppedBy = 'host';
        this.consent.revoke();
      } else if (type === MessageType.AiContext) {
        this.copilot.ingest(decodeAiContext(data));
        this._notify();
      }
    } catch (e) {
      if (!(e instanceof ProtocolError) && !(e instanceof RangeError)) throw e;
      this._log(Severity.Warning, 'Ignored an AI message that could not be understood');
    }
  }

  cancel() { this.copilot.cancel(); }

  async suggest(note = '') {
    if (!this.provider) return this._fail('Turn the AI helper on first.');
    const r = await this.copilot.suggest(this.provider, note);
    this._finish(r.status);
    for (const s of r.suggestions) this._addItem({ kind: 'suggestion', title: s.title, body: s.body, command: s.command });
    this._notify();
    return r;
  }

  async summarise() {
    if (!this.provider) return this._fail('Turn the AI helper on first.');
    const r = await this.copilot.summarise(this.provider);
    this._finish(r.status);
    if (r.summary) this._addItem({ kind: 'summary', title: 'Session summary', body: r.summary, command: null });
    this._notify();
    return r;
  }

  _finish(status) { this.message = status === Status.Ok ? '' : STATUS_TEXT[status] ?? ''; }

  _addItem(item) {
    this.items.push({ id: ++this._seq, at: Date.now(), shared: false, ...item });
  }

  /** Send a summary to the host. Only for a summary item, only while connected, only when the person asks. */
  shareSummary(itemId) {
    const item = this.items.find((i) => i.id === itemId);
    if (!item || item.kind !== 'summary' || item.shared || !this._isNegotiated()) return false;
    let sent = false;
    try { sent = this._send(MessageType.AiSummaryOffer, encodeAiSummaryOffer({ id: newId(), text: item.body })); } catch { sent = false; }
    if (!sent) { this.message = 'Could not share the summary.'; this._notify(); return false; }
    item.shared = true;
    this._log(Severity.Info, 'Summary shared with the host');
    this._notify();
    return true;
  }
}
