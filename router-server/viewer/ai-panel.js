// The AI helper panel (DESIGN-SYSTEM 6b.6). Off by default. Everything that came from the model or the
// host is written with textContent. The only action on an AI item is "Copy text"; a summary can also be
// shared with the host when the person chooses. There is no run, apply, type or send-to-host-as-input action.
import { ctx } from './app.js';
import { AiController, REASON_HOST_UNSUPPORTED, REASON_NOT_CONFIGURED } from './ai-controller.js';
import { Features, MessageType } from './protocol.js';
import { Phase } from './ai-consent.js';
import { formatOffset } from './timeline.js';

const $ = (id) => document.getElementById(id);
const el = {
  disabled: $('ai-disabled'), body: $('ai-body'), state: $('ai-state'), destination: $('ai-destination'),
  form: $('ai-form'), endpoint: $('ai-endpoint'), model: $('ai-model'), key: $('ai-key'),
  enable: $('ai-enable'), off: $('ai-off'), work: $('ai-work'), note: $('ai-note'),
  suggest: $('ai-suggest'), summarise: $('ai-summarise'), call: $('ai-call'), callText: $('ai-call-text'), cancel: $('ai-cancel'),
  message: $('ai-message'), list: $('ai-list'),
};

let controller = null;
let hostSupports = false;
let rendered = '';

function allowedOrigins() { return ctx.aiOrigins ?? []; }

function newController() {
  const conn = ctx.conn;
  el.key.value = ''; // the key belongs to one session and is never kept
  el.note.value = '';
  controller = new AiController({
    send: (type, bytes) => conn?.sendAi(type, bytes) ?? false,
    timeline: ctx.timeline,
    allowedOrigins: allowedOrigins(),
    isNegotiated: () => conn === ctx.conn && !!conn?.aiNegotiated,
  });
  controller.onChange(render);
  if (!el.endpoint.value && allowedOrigins().length > 0) el.endpoint.value = `${allowedOrigins()[0]}/v1`;
  hostSupports = false;
  render();
}

function disabledReason() {
  if (allowedOrigins().length === 0) return REASON_NOT_CONFIGURED;
  if (ctx.conn?.hostHello && !hostSupports) return REASON_HOST_UNSUPPORTED;
  return '';
}

function item(it) {
  const li = document.createElement('li');
  li.className = `ai-item ai-${it.kind}`;
  const art = document.createElement('article');
  art.setAttribute('aria-label', `AI-generated ${it.kind}: ${it.title}`);
  const tag = document.createElement('span');
  tag.className = 'ai-tag';
  tag.textContent = 'AI-generated';
  const when = document.createElement('span');
  when.className = 'ai-when';
  when.textContent = ` ${formatOffset(it.at - (ctx.liveSince ?? it.at))}`;
  const title = document.createElement('h3');
  title.className = 'ai-title';
  title.textContent = it.title;
  const body = document.createElement('p');
  body.className = 'ai-text';
  body.textContent = it.body;
  art.append(tag, when, title, body);
  if (it.command) {
    const label = document.createElement('span');
    label.className = 'visually-hidden';
    label.textContent = 'Command text, read only. It is not run for you.';
    const pre = document.createElement('pre');
    pre.className = 'ai-command';
    pre.tabIndex = 0;
    const code = document.createElement('code');
    code.textContent = it.command;
    pre.append(label, code);
    art.append(pre);
  }
  const actions = document.createElement('div');
  actions.className = 'ai-actions';
  const copy = document.createElement('button');
  copy.type = 'button';
  copy.className = 'btn';
  copy.textContent = 'Copy text';
  copy.addEventListener('click', () => copyText(it, copy));
  actions.append(copy);
  if (it.kind === 'summary') {
    const share = document.createElement('button');
    share.type = 'button';
    share.className = 'btn';
    share.textContent = it.shared ? 'Shared with host' : 'Share summary with host';
    share.disabled = it.shared || !controller.connected;
    share.addEventListener('click', () => { if (controller.shareSummary(it.id)) ctx.announce('Summary shared with the host.'); });
    actions.append(share);
  }
  art.append(actions);
  li.append(art);
  return li;
}

async function copyText(it, button) {
  const text = [it.title, it.body, it.command].filter(Boolean).join('\n');
  try {
    await navigator.clipboard.writeText(text);
    button.textContent = 'Copied';
    ctx.announce('Copied.');
  } catch {
    button.textContent = 'Copy failed';
    ctx.announce('Could not copy. Select the text and copy it yourself.');
  }
  setTimeout(() => { button.textContent = 'Copy text'; }, 2000);
}

function render() {
  const c = controller;
  const reason = c ? disabledReason() : REASON_NOT_CONFIGURED;
  el.disabled.hidden = reason === '';
  el.disabled.textContent = reason;
  el.body.hidden = allowedOrigins().length === 0;
  if (!c) return;
  const phase = c.consent.snapshot.phase;
  el.state.textContent = c.stateLine;
  el.destination.textContent = c.provider
    ? `Destination: ${c.provider.displayName} (${c.provider.kind === 1 ? 'on this computer' : 'over the internet'}), ${c.provider.origin}`
    : 'Nothing is sent anywhere until the other person allows it.';
  const live = c.canEnable && reason === '';
  el.enable.disabled = !live;
  el.enable.hidden = phase !== Phase.Off;
  el.endpoint.disabled = el.model.disabled = el.key.disabled = phase !== Phase.Off;
  el.off.hidden = phase === Phase.Off;
  el.work.hidden = phase !== Phase.Granted;
  const busy = c.copilot.isBusy;
  el.suggest.disabled = busy;
  el.summarise.disabled = busy;
  el.call.hidden = !busy;
  el.callText.textContent = c.provider ? `Waiting for ${c.provider.displayName}` : 'The AI is working';
  el.message.hidden = c.message === '';
  el.message.textContent = c.message;
  // After the grant ended, "Summarise" is still offered while there is retained context.
  if (phase === Phase.Off && c.copilot.canSummarise) { el.work.hidden = false; el.suggest.disabled = true; }
  const sig = JSON.stringify(c.items.map((i) => [i.id, i.shared, c.connected]));
  if (sig !== rendered) {
    rendered = sig;
    el.list.textContent = '';
    for (const it of c.items) el.list.append(item(it));
  }
}

el.form.addEventListener('submit', (ev) => {
  ev.preventDefault();
  if (!controller) return;
  const r = controller.enable({ endpoint: el.endpoint.value, model: el.model.value, apiKey: el.key.value });
  if (r.ok) ctx.announce("Asked the other person for permission. Nothing is shared until they allow it.");
});
el.off.addEventListener('click', () => { controller?.turnOff(); ctx.announce('AI helper turned off.'); });
el.suggest.addEventListener('click', () => { controller?.suggest(el.note.value); });
el.summarise.addEventListener('click', () => { controller?.summarise(); });
el.cancel.addEventListener('click', () => { controller?.cancel(); });

ctx.hooks.push((name, payload) => {
  if (name === 'session' || name === 'config') newController();
  else if (name === 'hostHello') { hostSupports = (payload.features & Features.AiCopilot) !== 0; render(); }
  else if (name === 'live') { ctx.liveSince = Date.now(); render(); }
  else if (name === 'ai') controller?.handleMessage(payload.type, payload.data);
  else if (name === 'ended') { controller?.sessionEnded(); el.key.value = ''; }
});

// Only these three types can ever leave this panel (see tests/ai-architecture.test.mjs).
export const SENDABLE = Object.freeze([MessageType.AiConsentRequest, MessageType.AiConsentRevoked, MessageType.AiSummaryOffer]);

newController();
