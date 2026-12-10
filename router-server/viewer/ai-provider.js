// OpenAI-compatible chat completions from the browser: POST {endpoint}/chat/completions via fetch.
// Text in, text out. The destination origin must be in the operator's allow-list, checked before every call.
// The API key lives only in this object's memory and is sent only as a bearer header: never stored,
// logged, put on the timeline or included in an error message. No imports.

export const DEFAULT_TIMEOUT_MS = 60_000;
export const MAX_RESPONSE_CHARS = 64 * 1024;
export const MAX_ANSWER_CHARS = 16 * 1024;

export const Failure = Object.freeze({
  Configuration: 'configuration', NotAllowed: 'not-allowed', Network: 'network', HttpStatus: 'http-status',
  Timeout: 'timeout', Cancelled: 'cancelled', Malformed: 'malformed', Empty: 'empty', TooLarge: 'too-large',
});

export class AiProviderError extends Error {
  constructor(failure, message, status = 0) {
    super(message);
    this.name = 'AiProviderError';
    this.failure = failure;
    this.status = status;
  }
}

/** The origin (scheme://host[:port]) of an http(s) URL, or null. Lower-case, default port dropped. */
export function originOf(url) {
  try {
    const u = new URL(url);
    if (u.protocol !== 'https:' && u.protocol !== 'http:') return null;
    if (u.username || u.password) return null;
    return u.origin;
  } catch {
    return null;
  }
}

export function isLoopbackHost(hostname) {
  const h = String(hostname).toLowerCase().replace(/^\[|\]$/g, '');
  return h === 'localhost' || h.endsWith('.localhost') || h === '::1' || /^127(\.\d{1,3}){3}$/.test(h);
}

/** Strip control characters and cap the length of text the model returns. Markup is never interpreted. */
export function cleanAnswer(text, max = MAX_ANSWER_CHARS) {
  let out = '';
  for (const ch of String(text)) {
    if (ch === '\n') out += ch;
    else if (ch === '\t') out += ' ';
    else if (!/[\u0000-\u001f\u007f-\u009f]/.test(ch)) out += ch;
    if (out.length >= max) break;
  }
  return out.trim();
}

export class OpenAiCompatibleProvider {
  /**
   * @param {{endpoint:string, model:string, apiKey?:string, allowedOrigins:string[], timeoutMs?:number, fetchImpl?:Function}} o
   * `endpoint` includes any version path, for example https://llm.example.org/v1 or http://localhost:11434/v1.
   */
  constructor({ endpoint, model, apiKey = '', allowedOrigins, timeoutMs = DEFAULT_TIMEOUT_MS, fetchImpl = globalThis.fetch }) {
    const url = typeof endpoint === 'string' ? endpoint.trim().replace(/\/+$/, '') : '';
    const origin = originOf(url);
    if (!origin) throw new AiProviderError(Failure.Configuration, 'The AI endpoint must be an http or https URL.');
    if (typeof model !== 'string' || model.trim() === '') throw new AiProviderError(Failure.Configuration, 'The AI model name is required.');
    this._allowed = Array.isArray(allowedOrigins) ? allowedOrigins.slice() : [];
    if (!this._allowed.includes(origin)) throw new AiProviderError(Failure.NotAllowed, 'This server does not allow that AI endpoint.');
    const parsed = new URL(url);
    this.loopback = isLoopbackHost(parsed.hostname);
    if (apiKey && parsed.protocol === 'http:' && !this.loopback) {
      throw new AiProviderError(Failure.Configuration, 'Refusing to send an API key over plain http to a non-local host.');
    }
    this._url = `${url}/chat/completions`;
    this._origin = origin;
    this.model = model.trim();
    this.host = parsed.host;
    this.kind = this.loopback ? 1 : 2; // AiProviderKind.Local = 1, Cloud = 2
    this._key = apiKey || '';
    this._timeoutMs = timeoutMs;
    this._fetch = fetchImpl;
  }

  get origin() { return this._origin; }
  get hasKey() { return this._key !== ''; }

  /** The name shown to the other person in the consent request (at most 64 characters). */
  get displayName() {
    const raw = this.loopback ? `${this.model} on this computer` : this.host;
    return [...raw.replace(/[\u0000-\u001f\u007f-\u009f]/g, ' ').trim()].slice(0, 64).join('') || 'AI model';
  }

  /** @returns {Promise<{text:string, model:string}>} */
  async complete(prompt, signal) {
    // Re-checked on every call, not only at construction.
    if (originOf(this._url) !== this._origin || !this._allowed.includes(this._origin)) {
      throw new AiProviderError(Failure.NotAllowed, 'This server does not allow that AI endpoint.');
    }
    if (signal?.aborted) throw new AiProviderError(Failure.Cancelled, 'Cancelled.');
    const ctl = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => { timedOut = true; ctl.abort(); }, this._timeoutMs);
    const onAbort = () => ctl.abort();
    signal?.addEventListener('abort', onAbort, { once: true });
    try {
      const headers = { 'Content-Type': 'application/json', Accept: 'application/json' };
      if (this._key) headers.Authorization = `Bearer ${this._key}`;
      let response;
      try {
        response = await this._fetch(this._url, {
          method: 'POST',
          headers,
          body: JSON.stringify({
            model: this.model,
            messages: [{ role: 'system', content: prompt.system }, { role: 'user', content: prompt.user }],
            stream: false,
          }),
          signal: ctl.signal,
          redirect: 'error',
          credentials: 'omit',
          referrerPolicy: 'no-referrer',
        });
      } catch {
        // The browser error can carry the URL; do not forward it.
        if (timedOut) throw new AiProviderError(Failure.Timeout, 'The AI endpoint did not answer in time.');
        if (signal?.aborted || ctl.signal.aborted) throw new AiProviderError(Failure.Cancelled, 'Cancelled.');
        throw new AiProviderError(Failure.Network, 'Could not reach the AI endpoint.');
      }
      if (!response.ok) throw new AiProviderError(Failure.HttpStatus, `The AI endpoint returned HTTP ${response.status}.`, response.status);
      let raw;
      try {
        raw = await response.text();
      } catch {
        if (timedOut) throw new AiProviderError(Failure.Timeout, 'The AI endpoint did not answer in time.');
        if (signal?.aborted) throw new AiProviderError(Failure.Cancelled, 'Cancelled.');
        throw new AiProviderError(Failure.Network, 'Could not read the AI answer.');
      }
      if (raw.length > MAX_RESPONSE_CHARS) throw new AiProviderError(Failure.TooLarge, 'The AI response was larger than the allowed limit.');
      return this._parse(raw, response.status);
    } finally {
      clearTimeout(timer);
      signal?.removeEventListener('abort', onAbort);
    }
  }

  _parse(raw, status) {
    let json;
    try { json = JSON.parse(raw); } catch { throw new AiProviderError(Failure.Malformed, 'The AI endpoint returned an unreadable answer.', status); }
    const content = json?.choices?.[0]?.message?.content;
    if (typeof content !== 'string') throw new AiProviderError(Failure.Malformed, 'The AI endpoint returned an unreadable answer.', status);
    const text = cleanAnswer(content);
    if (text === '') throw new AiProviderError(Failure.Empty, 'The AI endpoint returned an empty answer.', status);
    const model = typeof json.model === 'string' && json.model.trim() !== '' ? cleanAnswer(json.model, 100).replace(/\n/g, ' ') : this.model;
    return { text, model };
  }
}
