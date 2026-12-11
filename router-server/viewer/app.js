// PixelWizard Connect browser viewer: page wiring. All text that came from the peer is written
// with textContent; nothing here uses innerHTML, eval or inline handlers (the CSP forbids them).
import { ViewerConnection, isValidCode, normalizeCode } from './session.js';
import { JpegScreen } from './media.js';
import { LocalTimeline, Kind, Severity, formatOffset } from './timeline.js';
import { describeEnding, describeFailure, WAITING_FOR_HOST } from './messages.js';
import { loadAiOrigins } from './config.js';
import { MediaMode } from './media-mode.js';

const mediaMode = new MediaMode(); // H.264 <-> JPEG switches decided by the host's quality ladder (P7.1)

function decodedVideoFrames() {
  const q = els.video.getVideoPlaybackQuality?.();
  return q ? q.totalVideoFrames : (els.video.webkitDecodedFrameCount ?? 0);
}

function showPicture(isVideo) {
  ctx.usingVideo = isVideo;
  els.video.hidden = !isVideo;
  els.canvas.hidden = isVideo;
  reportState();
}

const $ = (id) => document.getElementById(id);

const els = {
  body: document.body,
  pill: $('status-pill'),
  pillText: $('status-pill-text'),
  timer: $('session-timer'),
  timerText: $('timer-text'),
  disconnect: $('disconnect'),
  live: $('live-region'),
  connect: $('screen-connect'),
  form: $('connect-form'),
  code: $('code-input'),
  codeError: $('code-error'),
  progress: $('screen-progress'),
  progressTitle: $('progress-title'),
  progressDetail: $('progress-detail'),
  progressSteps: $('progress-steps'),
  spinner: $('progress-spinner'),
  cancel: $('progress-cancel'),
  retry: $('progress-retry'),
  liveScreen: $('screen-live'),
  stage: $('stage'),
  canvas: $('screen'),
  video: $('video'),
  bannerArea: $('banner-area'),
  timelineList: $('timeline-list'),
  timelineEmpty: $('timeline-empty'),
  errorsOnly: $('errors-only'),
};

/** Everything the workbench (annotations, freeze, bookmarks) needs from the page. */
export const ctx = {
  els,
  conn: null,
  timeline: null,
  screen: null,
  lastSequence: null, // newest StreamFrame sequence number seen (JPEG FrameRef)
  lastRtp: null,      // newest RTP timestamp from the video element (H.264 FrameRef)
  usingVideo: false,
  aiOrigins: [],      // operator-allowed AI origins from /viewer/config.json (empty: AI is not configured)
  announce,
  hooks: [],          // functions called as hook(eventName, payload)
};

function emitHooks(name, payload) {
  for (const h of ctx.hooks) { try { h(name, payload); } catch (e) { console.error(e); } }
}

function announce(text) {
  els.live.textContent = '';
  // A change of content is what screen readers announce; the empty-then-set step makes repeats fire.
  setTimeout(() => { els.live.textContent = text; }, 30);
}

function setPill(kind, text) {
  els.pill.className = `pill pill-${kind}`;
  els.pillText.textContent = text;
}

function showScreen(name) {
  els.connect.hidden = name !== 'connect';
  els.progress.hidden = name !== 'progress';
  els.liveScreen.hidden = name !== 'live';
  els.disconnect.hidden = name === 'connect';
}

// ── Timeline pane ────────────────────────────────────────────────────────────

const KIND_LABELS = { lifecycle: 'Session', error: 'Error', annotation: 'Drawing', freeze: 'Freeze', bookmark: 'Bookmark', marker: 'Marker', ai: 'AI' };

function renderTimelineEntry(entry) {
  const li = document.createElement('li');
  li.className = `kind-${entry.kind} sev-${entry.severity}`;
  li.dataset.id = String(entry.id);
  li.dataset.severity = entry.severity;
  const time = document.createElement('span');
  time.className = 't-time';
  time.textContent = formatOffset(entry.offsetMs);
  time.title = new Date(entry.at).toLocaleTimeString();
  const body = document.createElement('span');
  const kind = document.createElement('span');
  kind.className = 't-kind';
  kind.textContent = `${KIND_LABELS[entry.kind] ?? entry.kind}${entry.severity === Severity.Error ? ', error' : entry.severity === Severity.Warning ? ', warning' : ''}`;
  const text = document.createElement('span');
  text.className = 't-text';
  text.textContent = ` ${entry.text}`;
  const wrap = document.createElement('div');
  wrap.append(kind, document.createElement('br'), text);
  body.append(wrap);
  li.append(time, body);
  li.hidden = els.errorsOnly.checked && entry.severity !== Severity.Error;
  return li;
}

function resetTimeline() {
  els.timelineList.textContent = '';
  els.timelineEmpty.hidden = false;
  ctx.timeline = new LocalTimeline();
  ctx.timeline.onAppend((entry) => {
    const stick = els.timelineList.scrollTop + els.timelineList.clientHeight >= els.timelineList.scrollHeight - 8;
    els.timelineList.append(renderTimelineEntry(entry));
    els.timelineEmpty.hidden = true;
    if (stick) els.timelineList.scrollTop = els.timelineList.scrollHeight;
    if (entry.severity !== Severity.Info) announce(entry.text); // Warning and Error announce; Info does not
  });
}

els.errorsOnly.addEventListener('change', () => {
  for (const li of els.timelineList.children) li.hidden = els.errorsOnly.checked && li.dataset.severity !== Severity.Error;
});

// ── Progress / ended cards ───────────────────────────────────────────────────

const STEP_ORDER = ['signaling', 'negotiating', 'handshaking', 'waiting'];
const PHASE_TEXT = {
  signaling: ['Connecting', 'Reaching the router…'],
  negotiating: ['Connecting', 'Setting up a connection to the host…'],
  handshaking: ['Connecting', 'Saying hello to the host…'],
  waiting: [WAITING_FOR_HOST, 'The person you are helping sees a request on their screen. Nothing is shown until they allow it.'],
};

function showProgress(phase) {
  showScreen('progress');
  els.progress.classList.remove('is-error');
  els.spinner.hidden = false;
  els.progressSteps.hidden = false;
  els.cancel.hidden = false;
  els.retry.hidden = true;
  const [title, detail] = PHASE_TEXT[phase] ?? PHASE_TEXT.signaling;
  els.progressTitle.textContent = title;
  els.progressDetail.textContent = detail;
  const at = STEP_ORDER.indexOf(phase);
  [...els.progressSteps.children].forEach((li, i) => {
    li.className = i < at ? 'done' : i === at ? 'current' : '';
    if (i === at) li.setAttribute('aria-current', 'step'); else li.removeAttribute('aria-current');
  });
  setPill('busy', phase === 'waiting' ? 'Waiting for the host' : 'Connecting');
  announce(`${title} ${detail}`);
}

function showTerminal({ title, detail }, isError) {
  showScreen('progress');
  els.progress.classList.toggle('is-error', isError);
  els.spinner.hidden = true;
  els.progressSteps.hidden = true;
  els.cancel.hidden = true;
  els.retry.hidden = false;
  els.progressTitle.textContent = title;
  els.progressDetail.textContent = detail;
  els.progressTitle.focus();
  setPill('bad', isError ? 'Could not connect' : 'Disconnected');
  announce(`${title} ${detail}`);
}

// ── Session lifecycle ────────────────────────────────────────────────────────

let timerHandle = null;
let timerStart = 0;

function startTimer() {
  stopTimer();
  timerStart = Date.now();
  els.timer.hidden = false;
  const tick = () => {
    els.timerText.textContent = formatOffset(Date.now() - timerStart);
    if (mediaMode.onVideoPoll(decodedVideoFrames()) === 'h264') showPicture(true); // the host returned to H.264
  };
  tick();
  timerHandle = setInterval(tick, 1000);
}

function stopTimer() {
  clearInterval(timerHandle);
  timerHandle = null;
}

function teardownMedia() {
  els.video.srcObject = null;
  els.video.hidden = true;
  els.canvas.hidden = true;
  els.canvas.width = 0;
  els.canvas.height = 0;
  ctx.usingVideo = false;
  mediaMode.reset();
  ctx.lastSequence = null;
  ctx.lastRtp = null;
  stopTimer();
  els.timer.hidden = true;
  els.body.dataset.frames = '0';
}

function reportState() {
  els.body.dataset.phase = ctx.conn?.phase ?? 'idle';
  els.body.dataset.mediaChannel = ctx.conn?.mediaChannelOpen ? 'open' : 'closed';
  els.body.dataset.media = ctx.usingVideo ? 'h264' : ctx.screen && ctx.screen.frames > 0 ? 'jpeg' : 'none';
}

function startSession(code) {
  endSession(false);
  resetTimeline();
  teardownMedia();
  const conn = new ViewerConnection({ aiEnabled: ctx.aiOrigins.length > 0 });
  ctx.conn = conn;
  emitHooks('session', conn);
  const screen = new JpegScreen(els.canvas, {
    onFrame: (info) => {
      if (conn !== ctx.conn) return;
      if (info.sequence !== null) ctx.lastSequence = info.sequence;
      els.body.dataset.frames = String(screen.frames);
      mediaStarted(conn, false);
      emitHooks('frame', info);
    },
    onError: (msg) => ctx.timeline.add(Kind.Error, Severity.Error, `A picture from the host could not be shown (${msg})`),
  });
  ctx.screen = screen;

  conn.on('phase', (phase) => {
    if (conn !== ctx.conn) return;
    if (phase !== 'live') showProgress(phase);
    reportState();
  });
  conn.on('log', (kind, text) => {
    if (conn !== ctx.conn) return;
    ctx.timeline.add(kind === 'error' ? Kind.Error : Kind.Lifecycle, kind === 'error' ? Severity.Error : kind === 'warning' ? Severity.Warning : Severity.Info, text);
  });
  conn.on('track', (track, stream) => {
    if (conn !== ctx.conn) return;
    attachVideo(conn, track, stream);
  });
  conn.on('jpeg', (frame) => {
    if (conn !== ctx.conn) return;
    // The host moved from H.264 to media-jpeg mid-session: show the canvas (it sends a full frame first).
    if (ctx.usingVideo && mediaMode.onJpegFrame(decodedVideoFrames()) === 'jpeg') showPicture(false);
    if (!ctx.usingVideo) screen.push(frame);
  });
  conn.on('hostHello', (hello) => { if (conn === ctx.conn) emitHooks('hostHello', hello); });
  conn.on('collab', (type, data) => { if (conn === ctx.conn) emitHooks('collab', { type, data }); });
  conn.on('ai', (type, data) => { if (conn === ctx.conn) emitHooks('ai', { type, data }); });
  conn.on('failed', (reason, detail) => {
    if (conn !== ctx.conn) return;
    const text = describeFailure(reason);
    ctx.timeline.add(Kind.Error, Severity.Error, text.title);
    if (detail) console.warn('viewer: connection failed', reason, detail);
    finish(conn);
    showTerminal(text, true);
  });
  conn.on('ended', (reason) => {
    if (conn !== ctx.conn) return;
    const text = describeEnding(reason);
    ctx.timeline.add(Kind.Lifecycle, Severity.Warning, text.title);
    finish(conn);
    showTerminal(text, reason === 'host-denied');
  });

  ctx.timeline.add(Kind.Lifecycle, Severity.Info, 'Joining the session');
  conn.join(code);
}

function finish(conn) {
  emitHooks('ended', null);
  stopTimer();
  reportState();
  ctx.usingVideo = false;
}

function mediaStarted(conn, isVideo) {
  if (conn.mediaStarted) return;
  mediaMode.start(isVideo, isVideo ? decodedVideoFrames() : 0);
  ctx.usingVideo = isVideo;
  els.video.hidden = !isVideo;
  els.canvas.hidden = isVideo;
  conn.markMediaStarted();
  ctx.timeline.add(Kind.Lifecycle, Severity.Info, 'Approved by the host; the picture started');
  showScreen('live');
  setPill('live', 'Live');
  startTimer();
  announce('Connected. You are now seeing the host’s screen.');
  els.stage.focus({ preventScroll: true });
  reportState();
  emitHooks('live', { isVideo });
}

function attachVideo(conn, track, stream) {
  const v = els.video;
  v.srcObject = stream ?? new MediaStream([track]);
  const started = () => {
    if (conn !== ctx.conn || v.videoWidth === 0 || conn.mediaStarted) return;
    mediaStarted(conn, true);
    watchVideoFrames(conn);
  };
  v.addEventListener('loadeddata', started);
  v.addEventListener('resize', started);
  v.addEventListener('playing', started);
  v.play?.().catch(() => { /* muted autoplay is allowed; a block shows as no picture, handled by the host-side timeout */ });
}

function watchVideoFrames(conn) {
  const v = els.video;
  if (typeof v.requestVideoFrameCallback !== 'function') return;
  const step = (_now, meta) => {
    if (conn !== ctx.conn) return;
    if (meta && Number.isInteger(meta.rtpTimestamp)) ctx.lastRtp = meta.rtpTimestamp >>> 0;
    els.body.dataset.frames = String(meta?.presentedFrames ?? 0);
    v.requestVideoFrameCallback(step);
  };
  v.requestVideoFrameCallback(step);
}

function endSession(announceIt) {
  const conn = ctx.conn;
  ctx.conn = null;
  if (conn) {
    emitHooks('ended', null);
    conn.close();
  }
  teardownMedia();
  if (announceIt) announce('Disconnected.');
}

function backToConnect() {
  endSession(false);
  els.codeError.textContent = '';
  showScreen('connect');
  setPill('idle', 'Not connected');
  reportState();
  els.code.focus();
}

els.form.addEventListener('submit', (ev) => {
  ev.preventDefault();
  const code = normalizeCode(els.code.value);
  if (!isValidCode(code)) {
    els.codeError.textContent = code.length === 0
      ? 'Enter the six-character code.'
      : 'That is not a valid code. It has six characters: letters A to Z and numbers 2 to 9.';
    els.code.setAttribute('aria-invalid', 'true');
    els.code.focus();
    return;
  }
  els.code.removeAttribute('aria-invalid');
  els.codeError.textContent = '';
  els.code.value = ''; // the code is kept in memory only, never left in the page
  configReady.then(() => startSession(code));
});

els.code.addEventListener('input', () => {
  els.code.removeAttribute('aria-invalid');
  els.codeError.textContent = '';
});

els.cancel.addEventListener('click', backToConnect);
els.retry.addEventListener('click', backToConnect);
els.disconnect.addEventListener('click', () => {
  backToConnect();
  announce('Disconnected.');
});

window.addEventListener('pagehide', () => { ctx.conn?.close(); });

// The operator-allowed AI origins. A session waits for this (it fails closed to "none") so the Hello is right.
const configReady = loadAiOrigins().then((origins) => {
  ctx.aiOrigins = origins;
  emitHooks('config', origins);
});

resetTimeline();
showScreen('connect');
reportState();
els.code.focus();

// The workbench (annotation toolbar, freeze, bookmarks) registers itself on ctx.hooks.
