// The per-session AI consent state machine, mirroring src/PixelWizard.Core/Ai/AiConsent.cs.
// Off by default. Off -> Requested -> Granted or Off. One open request at a time. Only the host's
// decision (111) grants; either side's revoke (112) or a session start/end returns to Off. Every exit
// from Granted aborts `grantSignal`, so in-flight AI work stops at once. Nothing is remembered.
import { AiScopes } from './collab.js';

export const Phase = Object.freeze({ Off: 'off', Requested: 'requested', Granted: 'granted' });
export const EndReason = Object.freeze({ None: 'none', Denied: 'denied', Revoked: 'revoked', Superseded: 'superseded', SessionEnded: 'sessionEnded' });

/** Phase 6 grants Timeline only. */
export const GRANTABLE_SCOPES = AiScopes.Timeline;
const KNOWN_SCOPES = AiScopes.Timeline | AiScopes.ScreenText;
export const MAX_PROVIDER_NAME_CHARS = 64;

export function isValidRequest(r) {
  return !!r && Number.isInteger(r.scopes) && r.scopes !== 0 && (r.scopes & ~KNOWN_SCOPES) === 0
    && (r.providerKind === 1 || r.providerKind === 2)
    && typeof r.name === 'string' && r.name.trim().length > 0 && [...r.name].length <= MAX_PROVIDER_NAME_CHARS
    && !/[\u0000-\u001f\u007f-\u009f]/.test(r.name);
}

function abortedSignal() {
  const c = new AbortController();
  c.abort();
  return c;
}

export class AiConsent {
  constructor() {
    this._phase = Phase.Off;
    this._request = null;
    this._granted = AiScopes.None;
    this._generation = 0;
    this._endReason = EndReason.None;
    this._previous = Phase.Off;
    this._grantCtl = abortedSignal();
    this._listeners = [];
  }

  onChange(fn) { this._listeners.push(fn); }

  get snapshot() {
    return Object.freeze({
      phase: this._phase, request: this._request, grantedScopes: this._granted, generation: this._generation,
      endReason: this._endReason, previousPhase: this._previous,
    });
  }

  get isGranted() { return this._phase === Phase.Granted; }

  /** Aborted whenever the current grant ends (already aborted when nothing is granted). */
  get grantSignal() { return this._grantCtl.signal; }

  /** True only while granted and every bit of `scope` was granted. None is never allowed. */
  allows(scope) {
    return this._phase === Phase.Granted && scope !== AiScopes.None && (scope & ~this._granted) === 0;
  }

  /** Returns false (and changes nothing) for an invalid request or while another request is open. */
  tryRequest(request) {
    if (!isValidRequest(request)) return false;
    if (this._phase === Phase.Requested) return false;
    const wasGranted = this._phase === Phase.Granted;
    this._endGrant();
    this._begin(wasGranted ? EndReason.Superseded : EndReason.None);
    this._phase = Phase.Requested;
    this._request = { scopes: request.scopes, providerKind: request.providerKind, name: request.name };
    this._granted = AiScopes.None;
    this._advance();
    return true;
  }

  /** Applies the host's decision. Anything not matching the open request is rejected and changes nothing. */
  tryDecide(granted, scopes) {
    if (this._phase !== Phase.Requested || !this._request) return false;
    if (granted) {
      if (scopes === AiScopes.None || (scopes & ~this._request.scopes) !== 0 || (scopes & ~GRANTABLE_SCOPES) !== 0) return false;
      this._begin(EndReason.None);
      this._phase = Phase.Granted;
      this._granted = scopes;
      this._grantCtl = new AbortController();
    } else {
      if (scopes !== AiScopes.None) return false;
      this._begin(EndReason.Denied);
      this._phase = Phase.Off;
      this._request = null;
      this._granted = AiScopes.None;
    }
    this._advance();
    return true;
  }

  /** Either side withdraws. Returns false if already Off. */
  revoke() { return this._toOff(EndReason.Revoked); }

  /** Session start or end. */
  reset() { return this._toOff(EndReason.SessionEnded); }

  _toOff(reason) {
    if (this._phase === Phase.Off) return false;
    this._endGrant();
    this._begin(reason);
    this._phase = Phase.Off;
    this._request = null;
    this._granted = AiScopes.None;
    this._advance();
    return true;
  }

  _endGrant() {
    if (!this._grantCtl.signal.aborted) this._grantCtl.abort();
    this._grantCtl = abortedSignal();
  }

  _begin(reason) {
    this._previous = this._phase;
    this._endReason = reason;
  }

  _advance() {
    this._generation++;
    const snap = this.snapshot;
    for (const fn of this._listeners) {
      try { fn(snap); } catch (e) { console.error('consent listener failed', e); }
    }
  }
}
