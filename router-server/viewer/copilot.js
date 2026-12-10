// The viewer-side copilot orchestrator, ported from src/PixelWizard.AI/CopilotService.cs.
// Buffers the redacted context the host sent while consent allows it, asks the provider for text, and
// records every call on the local timeline as an AiInvocation entry. The entry never holds the prompt or
// the answer. The only outputs are text records; nothing here can express an action on any machine.
import { Phase, EndReason } from './ai-consent.js';
import { Failure } from './ai-provider.js';
import { Kind, Severity } from './timeline.js';
import { buildSuggestPrompt, buildSummaryPrompt, cleanSummary, parseSuggestions } from './ai-prompts.js';

export const MAX_BUFFER_CHARS = 64 * 1024;

export const Purpose = Object.freeze({ Suggest: 'suggest', Summary: 'summary' });
export const Status = Object.freeze({
  None: 'none', Ok: 'ok', NoConsent: 'no-consent', NothingToSend: 'nothing-to-send', Busy: 'busy',
  Cancelled: 'cancelled', Timeout: 'timeout', Error: 'error',
});

export class Copilot {
  /** @param {{consent: import('./ai-consent.js').AiConsent, timeline: import('./timeline.js').LocalTimeline, now?: () => number}} o */
  constructor({ consent, timeline, now = () => Date.now() }) {
    this._consent = consent;
    this._timeline = timeline;
    this._now = now;
    this._buffer = [];
    this._bufferChars = 0;
    this._retained = null;
    this._busy = false;
    this._inflight = null;
    this.lastStatus = Status.None;
    this._started = [];
    this._finished = [];
    consent.onChange((snap) => this._onConsent(snap));
  }

  onStarted(fn) { this._started.push(fn); }
  onFinished(fn) { this._finished.push(fn); }
  get isBusy() { return this._busy; }
  get bufferedItems() { return this._buffer.length; }
  get bufferedChars() { return this._bufferChars; }
  get canSummarise() { return this._consent.isGranted ? this._buffer.length > 0 : this._retained !== null && this._retained.length > 0; }

  /** Cancel the call in flight, if any (the Cancel button). */
  cancel() { this._inflight?.abort(); }

  /**
   * A decoded AiContext (113). Accepted only while consent is granted for its scope; otherwise it is
   * discarded with a warning on the timeline that does NOT include the text. Returns true when buffered.
   */
  ingest(item) {
    if (!item || typeof item.text !== 'string' || item.text === '') return false;
    if (!this._consent.allows(item.scope)) {
      this._timeline.add(Kind.Ai, Severity.Warning, 'Discarded AI context that arrived without permission', { aiEvent: 'context-discarded' });
      return false;
    }
    const text = item.text.length > MAX_BUFFER_CHARS ? item.text.slice(-MAX_BUFFER_CHARS) : item.text;
    this._buffer.push({ scope: item.scope, seq: item.seq, redactionCount: item.redactionCount ?? 0, text });
    this._bufferChars += text.length;
    while (this._bufferChars > MAX_BUFFER_CHARS && this._buffer.length > 1) this._bufferChars -= this._buffer.shift().text.length;
    return true;
  }

  _onConsent(snap) {
    if (snap.phase === Phase.Granted) {
      this._retained = null; // a fresh grant starts a fresh session's worth of context
      return;
    }
    if (snap.previousPhase === Phase.Granted && snap.endReason === EndReason.SessionEnded) this._retained = this._buffer.slice();
    else if (snap.endReason !== EndReason.SessionEnded) this._retained = null;
    this._buffer = [];
    this._bufferChars = 0;
    this._inflight?.abort();
  }

  /** @returns {Promise<{status:string, suggestions:Array}>} */
  async suggest(provider, expertNote = '') {
    if (!this._consent.isGranted) return { status: this._refuse(Status.NoConsent), suggestions: [] };
    const items = this._buffer.slice();
    if (items.length === 0 && String(expertNote).trim() === '') return { status: this._refuse(Status.NothingToSend), suggestions: [] };
    const prompt = buildSuggestPrompt(items, expertNote);
    const { status, completion } = await this._run(Purpose.Suggest, provider, prompt, items, true);
    return { status, suggestions: completion ? parseSuggestions(completion.text) : [] };
  }

  /** @returns {Promise<{status:string, summary:string|null}>} */
  async summarise(provider) {
    const granted = this._consent.isGranted;
    const items = granted ? this._buffer.slice() : (this._retained ?? []).slice();
    if (items.length === 0) return { status: this._refuse(granted ? Status.NothingToSend : Status.NoConsent), summary: null };
    const prompt = buildSummaryPrompt(items);
    const { status, completion } = await this._run(Purpose.Summary, provider, prompt, items, granted);
    if (!completion) return { status, summary: null };
    const text = cleanSummary(completion.text);
    return { status, summary: text === '' ? null : text };
  }

  _refuse(status) {
    this.lastStatus = status;
    return status;
  }

  async _run(purpose, provider, prompt, items, grantBound) {
    if (this._busy) {
      this.lastStatus = Status.Busy;
      return { status: Status.Busy, completion: null };
    }
    this._busy = true;
    const ctl = new AbortController();
    this._inflight = ctl;
    const grantSignal = grantBound ? this._consent.grantSignal : null;
    const onGrantEnd = () => ctl.abort();
    grantSignal?.addEventListener('abort', onGrantEnd, { once: true });
    const started = this._now();
    let status = Status.Error;
    let completion = null;
    let model = provider?.model ?? '';
    for (const fn of this._started) fn(purpose);
    try {
      const result = await provider.complete(prompt, ctl.signal);
      if (ctl.signal.aborted) status = Status.Cancelled; // revoked or cancelled while answering: discard
      else {
        completion = result;
        status = Status.Ok;
        if (result.model) model = result.model;
      }
    } catch (e) {
      status = e?.failure === Failure.Timeout ? Status.Timeout : e?.failure === Failure.Cancelled || ctl.signal.aborted ? Status.Cancelled : Status.Error;
    } finally {
      grantSignal?.removeEventListener('abort', onGrantEnd);
      if (this._inflight === ctl) this._inflight = null;
      this._busy = false;
      this.lastStatus = status;
      this._log(purpose, provider, model, prompt, status, this._now() - started);
    }
    for (const fn of this._finished) fn(purpose, status);
    return { status, completion: status === Status.Ok ? completion : null };
  }

  /** The audit entry: purpose, provider, model, size, status, duration. Never the prompt or the answer. */
  _log(purpose, provider, model, prompt, status, durationMs) {
    const charsSent = [...prompt.system].length + [...prompt.user].length;
    const name = provider?.displayName ?? '';
    const fields = { aiEvent: 'invocation', purpose, provider: name, model, charsSent, status, durationMs: Math.max(0, Math.round(durationMs)) };
    const sev = status === Status.Ok || status === Status.Cancelled ? Severity.Info : Severity.Warning;
    this._timeline.add(Kind.Ai, sev, `AI ${purpose}: ${status} (${name}, ${model}, ${charsSent} chars sent, ${fields.durationMs} ms)`, fields);
  }
}
