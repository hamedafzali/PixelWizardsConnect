// A small static scanner for the architecture rules of the browser AI modules (ADR-002 B5, DESIGN-SYSTEM 6b.6).
// It reads source text only. The rules are deliberately blunt so that a violation is hard to write by accident.

/** Every module specifier a source file can pull in: static imports, re-exports and dynamic import(). */
export function importSpecifiers(source) {
  const out = [];
  for (const m of source.matchAll(/^\s*(?:import|export)\s+(?:[^'";]*?\s+from\s+)?['"]([^'"]+)['"]/gm)) out.push(m[1]);
  for (const m of source.matchAll(/\bimport\s*\(\s*['"`]([^'"`]+)['"`]/g)) out.push(m[1]);
  if (/\bimport\s*\(\s*[^'"`\s]/.test(source)) out.push('<computed dynamic import>');
  if (/\brequire\s*\(/.test(source)) out.push('<require>');
  return out;
}

/** The names imported with `import { a, b as c } from '...'` from the given specifier. */
export function importedNames(source, specifier) {
  const names = [];
  const re = /import\s*\{([^}]*)\}\s*from\s*['"]([^'"]+)['"]/g;
  for (const m of source.matchAll(re)) {
    if (m[2] !== specifier) continue;
    for (const part of m[1].split(',')) {
      const name = part.trim().split(/\s+as\s+/)[0].trim();
      if (name) names.push(name);
    }
  }
  return names;
}

/** `MessageType.Foo` references in the source. */
export function messageTypeRefs(source) {
  return [...new Set([...source.matchAll(/\bMessageType\.([A-Za-z0-9_]+)/g)].map((m) => m[1]))];
}

/** Every `encodeXxx` identifier the source mentions. */
export function encoderRefs(source) {
  return [...new Set([...source.matchAll(/\b(encode[A-Z][A-Za-z0-9_]*)\b/g)].map((m) => m[1]))];
}

const FORBIDDEN_TOKENS = [
  'sendControl', 'encodeMessage', 'RTCDataChannel', 'WebSocket', 'XMLHttpRequest', 'sendBeacon', 'EventSource',
  'readText', 'clipboard.read', 'dispatchEvent', 'KeyboardEvent', 'MouseEvent', 'eval(', 'new Function', 'innerHTML', 'outerHTML', 'insertAdjacentHTML',
  'localStorage', 'sessionStorage', 'indexedDB', 'document.cookie',
];

/**
 * Scan a set of AI modules.
 * @param {Record<string,string>} sources file name (like 'copilot.js') to source text
 * @param {{allowedImports:string[], extraImports?:Record<string,string[]>, allowedEncoders:string[], allowedMessageTypes:string[], clipboardWriteIn?:string[], fetchIn?:string[]}} rules
 * @returns {string[]} human-readable violations; empty means clean
 */
export function scanAiModules(sources, rules) {
  const violations = [];
  const aiNames = new Set(Object.keys(sources).map((n) => `./${n}`));
  for (const [name, source] of Object.entries(sources)) {
    const allowed = new Set([...rules.allowedImports, ...aiNames, ...(rules.extraImports?.[name] ?? [])]);
    for (const spec of importSpecifiers(source)) {
      if (!allowed.has(spec)) violations.push(`${name}: imports ${spec}, which is outside the allow-list`);
    }
    for (const enc of encoderRefs(source)) {
      if (!rules.allowedEncoders.includes(enc)) violations.push(`${name}: references encoder ${enc}`);
    }
    for (const t of messageTypeRefs(source)) {
      if (!rules.allowedMessageTypes.includes(t)) violations.push(`${name}: references MessageType.${t}`);
    }
    for (const token of FORBIDDEN_TOKENS) {
      if (source.includes(token)) violations.push(`${name}: uses ${token}`);
    }
    if (source.includes('clipboard.writeText') && !(rules.clipboardWriteIn ?? []).includes(name)) violations.push(`${name}: writes the clipboard`);
    if (/\bfetch\s*\(|\bfetchImpl\b|globalThis\.fetch/.test(source) && !(rules.fetchIn ?? []).includes(name)) violations.push(`${name}: calls fetch`);
  }
  return violations;
}

/** The AI message types a module sends: the first MessageType argument of every `send(` / `sendAi(` call. */
export function sentMessageTypes(source) {
  const out = new Set();
  for (const m of source.matchAll(/\b(?:send|_send|sendAi|sendControl)\s*\(\s*(?:this\.)?MessageType\.([A-Za-z0-9_]+)/g)) out.add(m[1]);
  return [...out];
}
