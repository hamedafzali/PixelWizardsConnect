// The viewer's own, in-memory record of what happened in this session (DESIGN-SYSTEM 6b.5).
// Append-only; never holds the session code or media. Entries are plain data and the UI renders
// them with textContent only.

export const Kind = Object.freeze({
  Lifecycle: 'lifecycle',
  Error: 'error',
  Annotation: 'annotation',
  Freeze: 'freeze',
  Bookmark: 'bookmark',
  Marker: 'marker',
  Ai: 'ai',
});

export const Severity = Object.freeze({ Info: 'info', Warning: 'warning', Error: 'error' });

const MAX_ENTRIES = 2000;

export class LocalTimeline {
  constructor(now = () => Date.now()) {
    this._now = now;
    this._start = now();
    this.entries = [];
    this._listeners = [];
    this._seq = 0;
  }

  onAppend(fn) { this._listeners.push(fn); }

  /** Offset of "now" from the first entry's clock, in ms. */
  add(kind, severity, text, extra = {}) {
    const entry = {
      id: ++this._seq,
      at: this._now(),
      offsetMs: this._now() - this._start,
      kind,
      severity,
      text: String(text).slice(0, 300),
      ...extra,
    };
    this.entries.push(entry);
    if (this.entries.length > MAX_ENTRIES) this.entries.shift();
    for (const fn of this._listeners) fn(entry);
    return entry;
  }

  get errorCount() {
    return this.entries.filter((e) => e.severity === Severity.Error).length;
  }
}

/** m:ss, or h:mm:ss past an hour. */
export function formatOffset(ms) {
  const total = Math.max(0, Math.floor(ms / 1000));
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  const ss = String(s).padStart(2, '0');
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${ss}` : `${m}:${ss}`;
}
