// The operator's viewer configuration, learned from the same-origin /viewer/config.json (no inline script).
// The page trusts nothing in it blindly: every origin is validated again with the same rules the router
// applies, so a bad or tampered answer can only make the AI feature narrower, never wider.

const LOOPBACK = new Set(['localhost', '127.0.0.1', '[::1]']);

/** scheme://host[:port] only; https, or http for loopback. Returns the normalized origin or null. */
export function validAiOrigin(value) {
  if (typeof value !== 'string' || value === '' || /[\u0000- \u007f-￿"'`;,*\\<>|^{}]/.test(value)) return null;
  let u;
  try { u = new URL(value); } catch { return null; }
  if (u.protocol !== 'https:' && u.protocol !== 'http:') return null;
  if (u.username || u.password || u.search || u.hash || (u.pathname !== '/' && u.pathname !== '') || value.endsWith('/') || value.includes('?') || value.includes('#')) return null;
  if (u.protocol === 'http:' && !LOOPBACK.has(u.hostname)) return null;
  return u.origin;
}

/** The deduplicated, valid origins from a parsed config document. Anything else yields an empty list. */
export function parseAiOrigins(doc) {
  const list = doc && Array.isArray(doc.aiOrigins) ? doc.aiOrigins : [];
  const out = [];
  for (const entry of list) {
    const origin = validAiOrigin(entry);
    if (origin && !out.includes(origin)) out.push(origin);
  }
  return out;
}

/** Fetch the config. Any failure means "AI not configured" (an empty list). */
export async function loadAiOrigins(fetchImpl = globalThis.fetch, url = './config.json') {
  try {
    const res = await fetchImpl(url, { credentials: 'omit', cache: 'no-store' });
    if (!res.ok) return [];
    return parseAiOrigins(await res.json());
  } catch {
    return [];
  }
}
