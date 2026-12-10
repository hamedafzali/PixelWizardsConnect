// Pro Workbench: annotations, shared freeze-frame and bookmarks on top of the live picture.
// View, annotate, freeze and bookmark only. There is deliberately no remote input from the browser.
// Peer text is only ever written with textContent.
import { ctx } from './app.js';
import {
  AnnotationStore, BookmarkStore, LASER_LIFETIME_MS, currentFrameRef, pick, simplifyPoints,
} from './annotations.js';
import {
  AnnotationOpKind, AuthorRole, BookmarkOpKind, MAX_LABEL_CHARS, MAX_NOTE_CHARS, Shape, charCount,
  decodeAnnotationOp, decodeBookmarkOp, decodeFreezeFrame, decodeTimelineMarker, encodeAnnotationOp, encodeBookmarkOp, encodeFreezeFrame,
  encodeTimelineMarker, idToHex, newId,
} from './collab.js';
import { MessageType, Features } from './protocol.js';
import { nowTicks } from './framing.js';
import { containRect, toFloat32, toNormalized } from './geometry.js';
import { Kind, Severity, formatOffset } from './timeline.js';
import { NO_DRAWING_SUPPORT } from './messages.js';

const $ = (id) => document.getElementById(id);
const stage = $('stage');
const overlay = $('overlay');
const snapshot = $('snapshot');
const textInput = $('text-input');
const toolbar = $('toolbar');
const note = $('tools-note');
const bannerArea = $('banner-area');
const toolButtons = [...toolbar.querySelectorAll('[data-tool]')];
const swatches = [...toolbar.querySelectorAll('[data-color]')];
const widthSelect = $('width-select');
const btn = {
  undo: $('btn-undo'), del: $('btn-delete'), clear: $('btn-clear'), freeze: $('btn-freeze'), bookmark: $('btn-bookmark'),
};
const bmList = $('bookmark-list');
const bmEmpty = $('bookmarks-empty');

const TOOL_SHAPES = { stroke: Shape.Stroke, arrow: Shape.Arrow, rect: Shape.Rectangle, ellipse: Shape.Ellipse, text: Shape.Text, laser: Shape.Laser };
const TOOL_KEYS = { p: 'stroke', a: 'arrow', r: 'rect', e: 'ellipse', t: 'text', l: 'laser' };
const SHAPE_NAMES = { [Shape.Stroke]: 'drawing', [Shape.Arrow]: 'arrow', [Shape.Rectangle]: 'rectangle', [Shape.Ellipse]: 'ellipse', [Shape.Text]: 'text note', [Shape.Laser]: 'laser pointer' };
const FALLBACK_PALETTE = ['#F97316', '#06B6D4', '#D946EF', '#EAB308', '#84CC16', '#FFFFFF'];
const MAX_THUMBS = 30;
const dpr = () => Math.max(1, Math.min(3, globalThis.devicePixelRatio || 1));

const annotations = new AnnotationStore();
const bookmarks = new BookmarkStore();
const state = {
  tool: null,        // null = select
  color: 0,
  features: 0,
  selected: null,    // annotation key
  drawing: null,     // in-progress shape
  view: null,        // null | {kind:'freeze', by, frameRef} | {kind:'review', key, frameRef}
  liveAt: 0,
  clearArmed: null,
  bmCounter: 0,
};
let palette = FALLBACK_PALETTE;
let renderQueued = false;
let lastSignature = '';

// ── Small helpers ────────────────────────────────────────────────────────────

function readPalette() {
  const cs = getComputedStyle(document.documentElement);
  palette = FALLBACK_PALETTE.map((fb, i) => cs.getPropertyValue(`--ann-${i}`).trim() || fb);
}

function log(kind, severity, text) { ctx.timeline?.add(kind, severity, text); }

function send(type, bytes, what) {
  if (!ctx.conn || !ctx.conn.sendControl(type, bytes)) log(Kind.Error, Severity.Warning, `Could not send ${what} to the host`);
}

function liveFrameRef() {
  return state.view ? state.view.frameRef : currentFrameRef(ctx);
}

function contentSize() {
  if (state.view) return { w: snapshot.width, h: snapshot.height };
  if (ctx.usingVideo) return { w: ctx.els.video.videoWidth, h: ctx.els.video.videoHeight };
  return { w: ctx.els.canvas.width, h: ctx.els.canvas.height };
}

const annotOK = () => (state.features & Features.Annotations) !== 0;
const freezeOK = () => (state.features & Features.FreezeFrame) !== 0;
const bookmarkOK = () => (state.features & Features.Bookmarks) !== 0;

// ── Layout and rendering ─────────────────────────────────────────────────────

function layout() {
  const { w, h } = contentSize();
  const r = containRect(stage.clientWidth, stage.clientHeight, w, h);
  overlay.hidden = r.w === 0;
  overlay.style.left = `${r.x}px`;
  overlay.style.top = `${r.y}px`;
  overlay.style.width = `${r.w}px`;
  overlay.style.height = `${r.h}px`;
  const d = dpr();
  const pw = Math.round(r.w * d), ph = Math.round(r.h * d);
  if (overlay.width !== pw) overlay.width = pw;
  if (overlay.height !== ph) overlay.height = ph;
  return r;
}

function scheduleRender() {
  if (renderQueued) return;
  renderQueued = true;
  requestAnimationFrame(render);
}

function sameFrame(a, b) {
  return a.streamId === b.streamId && a.refKind === b.refKind && a.value === b.value;
}

function render() {
  renderQueued = false;
  const r = layout();
  const g = overlay.getContext('2d');
  g.setTransform(1, 0, 0, 1, 0, 0);
  g.clearRect(0, 0, overlay.width, overlay.height);
  if (r.w === 0) return;
  const d = dpr();
  g.setTransform(d, 0, 0, d, 0, 0);
  for (const item of annotations.list()) {
    if (state.view?.kind === 'review' && !sameFrame(item.frameRef, state.view.frameRef)) continue;
    drawItem(g, item, r.w, r.h, item.key === state.selected);
  }
  if (state.drawing) drawItem(g, previewItem(), r.w, r.h, false);
}

function previewItem() {
  const dr = state.drawing;
  return { shape: TOOL_SHAPES[dr.tool], colorIndex: state.color, widthPx: Number(widthSelect.value), points: dr.points, text: '' };
}

function haloed(g, width, color, draw) {
  g.lineCap = 'round'; g.lineJoin = 'round';
  g.strokeStyle = 'rgba(2, 6, 23, 0.75)'; g.lineWidth = width + 3; draw();
  g.strokeStyle = color; g.lineWidth = width; draw();
}

function drawItem(g, item, W, H, selected) {
  const color = palette[item.colorIndex] ?? palette[0];
  const pts = item.points.map((p) => ({ x: p.x * W, y: p.y * H }));
  if (pts.length === 0) return;
  const width = Math.max(1, item.widthPx);
  switch (item.shape) {
    case Shape.Text: {
      g.font = `600 ${Math.round(14 + width * 1.5)}px system-ui, sans-serif`;
      g.textBaseline = 'alphabetic';
      g.lineWidth = 4; g.strokeStyle = 'rgba(2, 6, 23, 0.85)'; g.strokeText(item.text, pts[0].x, pts[0].y);
      g.fillStyle = color; g.fillText(item.text, pts[0].x, pts[0].y);
      break;
    }
    case Shape.Rectangle:
      if (pts.length >= 2) haloed(g, width, color, () => { g.beginPath(); g.rect(Math.min(pts[0].x, pts[1].x), Math.min(pts[0].y, pts[1].y), Math.abs(pts[1].x - pts[0].x), Math.abs(pts[1].y - pts[0].y)); g.stroke(); });
      break;
    case Shape.Ellipse:
      if (pts.length >= 2) haloed(g, width, color, () => { g.beginPath(); g.ellipse((pts[0].x + pts[1].x) / 2, (pts[0].y + pts[1].y) / 2, Math.max(1, Math.abs(pts[1].x - pts[0].x) / 2), Math.max(1, Math.abs(pts[1].y - pts[0].y) / 2), 0, 0, Math.PI * 2); g.stroke(); });
      break;
    case Shape.Arrow:
      if (pts.length >= 2) {
        const [a, b] = [pts[0], pts[pts.length - 1]];
        const ang = Math.atan2(b.y - a.y, b.x - a.x);
        const head = 10 + width * 2;
        haloed(g, width, color, () => {
          g.beginPath(); g.moveTo(a.x, a.y); g.lineTo(b.x, b.y);
          g.moveTo(b.x - head * Math.cos(ang - 0.45), b.y - head * Math.sin(ang - 0.45)); g.lineTo(b.x, b.y);
          g.lineTo(b.x - head * Math.cos(ang + 0.45), b.y - head * Math.sin(ang + 0.45));
          g.stroke();
        });
      }
      break;
    case Shape.Laser: {
      const tip = pts[pts.length - 1];
      if (pts.length > 1) haloed(g, Math.max(2, width / 2), color, () => { g.beginPath(); g.moveTo(pts[0].x, pts[0].y); for (const p of pts) g.lineTo(p.x, p.y); g.stroke(); });
      g.beginPath(); g.arc(tip.x, tip.y, 6 + width, 0, Math.PI * 2); g.fillStyle = color; g.fill();
      g.lineWidth = 2; g.strokeStyle = 'rgba(2, 6, 23, 0.85)'; g.stroke();
      break;
    }
    default: // stroke
      haloed(g, width, color, () => {
        g.beginPath(); g.moveTo(pts[0].x, pts[0].y);
        if (pts.length === 1) g.lineTo(pts[0].x + 0.01, pts[0].y);
        for (const p of pts) g.lineTo(p.x, p.y);
        g.stroke();
      });
  }
  if (selected) {
    let x0 = Infinity, y0 = Infinity, x1 = -Infinity, y1 = -Infinity;
    for (const p of pts) { x0 = Math.min(x0, p.x); y0 = Math.min(y0, p.y); x1 = Math.max(x1, p.x); y1 = Math.max(y1, p.y); }
    if (item.shape === Shape.Text) { x1 = x0 + Math.max(24, [...item.text].length * 9); y0 -= 20; }
    g.setLineDash([6, 4]); g.lineWidth = 2; g.strokeStyle = '#FFFFFF';
    g.strokeRect(x0 - 6, y0 - 6, x1 - x0 + 12, y1 - y0 + 12);
    g.strokeStyle = '#020617'; g.lineDashOffset = 5;
    g.strokeRect(x0 - 6, y0 - 6, x1 - x0 + 12, y1 - y0 + 12);
    g.setLineDash([]); g.lineDashOffset = 0;
  }
}

// ── Controls ─────────────────────────────────────────────────────────────────

function setTool(tool) {
  state.tool = tool;
  for (const b of toolButtons) b.setAttribute('aria-pressed', String(b.dataset.tool === tool));
  stage.dataset.tool = tool ?? 'none';
  if (tool !== null) state.selected = null;
  cancelDrawing();
  hideTextInput();
  refreshControls();
  scheduleRender();
  ctx.announce(tool ? `${toolLabel(tool)} tool on` : 'Select mode');
}

function toolLabel(tool) {
  return toolButtons.find((b) => b.dataset.tool === tool)?.firstChild?.textContent.trim() ?? tool;
}

function setColor(i) {
  state.color = i;
  for (const s of swatches) s.setAttribute('aria-pressed', String(Number(s.dataset.color) === i));
}

function refreshControls() {
  const a = annotOK();
  for (const b of toolButtons) b.disabled = !a;
  for (const s of swatches) s.disabled = !a;
  widthSelect.disabled = !a;
  const sel = state.selected ? annotations.get(state.selected) : null;
  btn.undo.disabled = !a || annotations.lastOwn(AuthorRole.Viewer) === null;
  btn.del.disabled = !a || !sel || sel.authorRole !== AuthorRole.Viewer;
  btn.clear.disabled = !a || annotations.size === 0;
  btn.freeze.disabled = !freezeOK();
  btn.freeze.setAttribute('aria-pressed', String(state.view?.kind === 'freeze'));
  btn.bookmark.disabled = !bookmarkOK();
  $('bookmark-add').disabled = !bookmarkOK();
  $('marker-add').disabled = !bookmarkOK();
  let text = '';
  if (state.features === 0) text = NO_DRAWING_SUPPORT;
  else if (!a) text = NO_DRAWING_SUPPORT;
  else if (!freezeOK()) text = "The host's app doesn't support freezing the picture yet";
  else if (!bookmarkOK()) text = "The host's app doesn't support bookmarks yet";
  note.hidden = text === '';
  note.textContent = text;
}

function armClear() {
  if (state.clearArmed) {
    clearTimeout(state.clearArmed);
    state.clearArmed = null;
    btn.clear.textContent = 'Clear all';
    send(MessageType.AnnotationOp, encodeAnnotationOp({ op: AnnotationOpKind.ClearAll }), 'the clear');
    annotations.clear();
    state.selected = null;
    log(Kind.Annotation, Severity.Info, 'You cleared all drawings');
    ctx.announce('All drawings cleared.');
    refreshControls(); scheduleRender();
    return;
  }
  btn.clear.textContent = 'Press again to clear all';
  ctx.announce('Press Clear all again to remove every drawing, yours and the host’s.');
  state.clearArmed = setTimeout(() => { state.clearArmed = null; btn.clear.textContent = 'Clear all'; }, 4000);
}

// ── Drawing ──────────────────────────────────────────────────────────────────

function pointFromEvent(ev) {
  const r = overlay.getBoundingClientRect();
  return toNormalized(ev.clientX - r.left, ev.clientY - r.top, { x: 0, y: 0, w: r.width, h: r.height });
}

function buildOp(op, base) {
  return {
    op, id: base.id, authorRole: AuthorRole.Viewer, frameRef: base.frameRef ?? liveFrameRef(), shape: base.shape,
    colorIndex: base.colorIndex ?? state.color, widthPx: base.widthPx ?? Number(widthSelect.value),
    flags: base.flags ?? 0, points: base.points.map((p) => ({ x: toFloat32(p.x), y: toFloat32(p.y) })), text: base.text ?? '',
  };
}

function commitAnnotation(base) {
  const op = buildOp(AnnotationOpKind.Add, base);
  const item = annotations.addLocal(op);
  if (!item) { ctx.announce('There are too many drawings. Clear some first.'); return; }
  send(MessageType.AnnotationOp, encodeAnnotationOp(op), 'the drawing');
  log(Kind.Annotation, Severity.Info, `You added a ${SHAPE_NAMES[op.shape]}`);
  refreshControls(); scheduleRender();
}

function cancelDrawing() {
  if (state.drawing?.tool === 'laser') endLaser();
  state.drawing = null;
}

function endLaser() {
  const dr = state.drawing;
  if (!dr || dr.tool !== 'laser') return;
  send(MessageType.AnnotationOp, encodeAnnotationOp({ op: AnnotationOpKind.Remove, id: dr.id }), 'the laser pointer');
  annotations.removeLocal(dr.id);
}

overlay.addEventListener('pointerdown', (ev) => {
  if (ev.button !== 0 || !annotOK()) return;
  const p = pointFromEvent(ev);
  if (!p) return;
  hideTextInput();
  if (state.tool === null) {
    const hit = pick(annotations, p.x, p.y, 0.015);
    state.selected = hit ? hit.key : null;
    refreshControls(); scheduleRender();
    if (hit) ctx.announce(`Selected a ${SHAPE_NAMES[hit.shape]} by ${hit.authorRole === AuthorRole.Host ? 'the host' : 'you'}.`);
    return;
  }
  if (state.tool === 'text') { openTextInput(p, ev); return; }
  overlay.setPointerCapture?.(ev.pointerId);
  const dr = { tool: state.tool, id: newId(), points: [p], lastSend: 0 };
  state.drawing = dr;
  if (state.tool === 'laser') {
    const base = { id: dr.id, shape: Shape.Laser, points: dr.points, flags: 2, widthPx: 4 };
    const op = buildOp(AnnotationOpKind.Add, base);
    annotations.addLocal(op);
    send(MessageType.AnnotationOp, encodeAnnotationOp(op), 'the laser pointer');
  }
  scheduleRender();
});

overlay.addEventListener('pointermove', (ev) => {
  const dr = state.drawing;
  if (!dr) return;
  const p = pointFromEvent(ev);
  if (!p) return;
  if (dr.tool === 'stroke') {
    if (dr.points.length < 4000) dr.points.push(p);
  } else if (dr.tool === 'laser') {
    dr.points.push(p);
    if (dr.points.length > 12) dr.points.shift();
    const now = performance.now();
    if (now - dr.lastSend >= 50) {
      dr.lastSend = now;
      const op = buildOp(AnnotationOpKind.Update, { id: dr.id, shape: Shape.Laser, points: dr.points, flags: 2, widthPx: 4 });
      annotations.addLocal(op);
      send(MessageType.AnnotationOp, encodeAnnotationOp(op), 'the laser pointer');
    }
  } else {
    dr.points[1] = p;
  }
  scheduleRender();
});

function finishDrawing() {
  const dr = state.drawing;
  if (!dr) return;
  state.drawing = null;
  if (dr.tool === 'laser') {
    send(MessageType.AnnotationOp, encodeAnnotationOp({ op: AnnotationOpKind.Remove, id: dr.id }), 'the laser pointer');
    annotations.removeLocal(dr.id);
    scheduleRender();
    return;
  }
  let pts = dr.points;
  if (dr.tool === 'stroke') {
    pts = simplifyPoints(pts);
    if (pts.length === 1) pts = [pts[0], pts[0]];
  } else {
    if (pts.length < 2 || Math.hypot(pts[1].x - pts[0].x, pts[1].y - pts[0].y) < 0.004) { scheduleRender(); return; }
    pts = [pts[0], pts[1]];
  }
  commitAnnotation({ id: dr.id, shape: TOOL_SHAPES[dr.tool], points: pts });
}

overlay.addEventListener('pointerup', finishDrawing);
overlay.addEventListener('pointercancel', () => { cancelDrawing(); scheduleRender(); });

// ── Text tool ────────────────────────────────────────────────────────────────

let textAnchor = null;

function openTextInput(p, ev) {
  textAnchor = p;
  const sr = stage.getBoundingClientRect();
  textInput.hidden = false;
  textInput.value = '';
  textInput.style.left = `${Math.max(0, Math.min(ev.clientX - sr.left, sr.width - 260))}px`;
  textInput.style.top = `${Math.max(0, Math.min(ev.clientY - sr.top, sr.height - 44))}px`;
  textInput.focus();
}

function hideTextInput() {
  textAnchor = null;
  if (!textInput.hidden) { textInput.hidden = true; textInput.value = ''; }
}

function commitText() {
  const text = textInput.value.trim();
  const anchor = textAnchor;
  hideTextInput();
  if (!text || !anchor || charCount(text) > 120) return;
  commitAnnotation({ id: newId(), shape: Shape.Text, points: [anchor], text });
  stage.focus({ preventScroll: true });
}

textInput.addEventListener('keydown', (ev) => {
  if (ev.key === 'Enter') { ev.preventDefault(); commitText(); }
  else if (ev.key === 'Escape') { ev.preventDefault(); hideTextInput(); stage.focus({ preventScroll: true }); }
});

// ── Undo / delete ────────────────────────────────────────────────────────────

function undoOwn() {
  const item = annotations.lastOwn(AuthorRole.Viewer);
  if (!item) return;
  send(MessageType.AnnotationOp, encodeAnnotationOp({ op: AnnotationOpKind.Remove, id: item.id }), 'the undo');
  annotations.removeLocal(item.id);
  if (state.selected === item.key) state.selected = null;
  log(Kind.Annotation, Severity.Info, `You undid a ${SHAPE_NAMES[item.shape]}`);
  ctx.announce('Undid your last drawing.');
  refreshControls(); scheduleRender();
}

function deleteSelected() {
  const item = state.selected ? annotations.get(state.selected) : null;
  if (!item) return;
  if (item.authorRole !== AuthorRole.Viewer) { ctx.announce('You can only delete your own drawings.'); return; }
  send(MessageType.AnnotationOp, encodeAnnotationOp({ op: AnnotationOpKind.Remove, id: item.id }), 'the deletion');
  annotations.removeLocal(item.id);
  state.selected = null;
  log(Kind.Annotation, Severity.Info, `You deleted a ${SHAPE_NAMES[item.shape]}`);
  ctx.announce('Deleted the selected drawing.');
  refreshControls(); scheduleRender();
}

// ── Freeze and review ────────────────────────────────────────────────────────

function takeSnapshot() {
  const src = ctx.usingVideo ? ctx.els.video : ctx.els.canvas;
  const w = ctx.usingVideo ? src.videoWidth : src.width;
  const h = ctx.usingVideo ? src.videoHeight : src.height;
  if (!(w > 0 && h > 0)) return false;
  snapshot.width = w; snapshot.height = h;
  snapshot.getContext('2d').drawImage(src, 0, 0, w, h);
  return true;
}

function showView(view, bannerText, actionLabel, action) {
  state.view = view;
  snapshot.hidden = false;
  bannerArea.textContent = '';
  const b = document.createElement('div');
  b.className = 'banner';
  b.setAttribute('role', 'group');
  const span = document.createElement('span');
  span.textContent = bannerText;
  const button = document.createElement('button');
  button.type = 'button'; button.className = 'btn';
  button.textContent = actionLabel;
  button.addEventListener('click', action);
  b.append(span, button);
  bannerArea.append(b);
  ctx.announce(bannerText);
  refreshControls(); scheduleRender();
}

function exitView() {
  if (!state.view) return;
  state.view = null;
  snapshot.hidden = true;
  bannerArea.textContent = '';
  refreshControls(); scheduleRender();
}

function setFreezeLocal(on, by, frameRef) {
  if (!on) {
    if (state.view?.kind === 'freeze') { exitView(); ctx.announce('The picture is live again.'); }
    return;
  }
  if (state.view?.kind === 'review') exitView();
  if (state.view?.kind !== 'freeze' && !takeSnapshot()) return;
  const who = by === AuthorRole.Viewer ? 'you' : 'the host';
  showView({ kind: 'freeze', by, frameRef }, `The picture is frozen by ${who}. It stays frozen for both of you until it is unfrozen.`, 'Unfreeze', toggleFreeze);
}

function toggleFreeze() {
  if (!freezeOK()) return;
  if (state.view?.kind === 'freeze') {
    send(MessageType.FreezeFrame, encodeFreezeFrame({ state: 0, initiatorRole: AuthorRole.Viewer }), 'the unfreeze');
    setFreezeLocal(false);
    log(Kind.Freeze, Severity.Info, 'You unfroze the picture');
    return;
  }
  if (state.view?.kind === 'review') exitView();
  const frameRef = currentFrameRef(ctx);
  if (!takeSnapshot()) return;
  send(MessageType.FreezeFrame, encodeFreezeFrame({ state: 1, frameRef, initiatorRole: AuthorRole.Viewer }), 'the freeze');
  setFreezeLocal(true, AuthorRole.Viewer, frameRef);
  log(Kind.Freeze, Severity.Info, 'You froze the picture');
}

// ── Bookmarks ────────────────────────────────────────────────────────────────

function makeThumb() {
  const src = ctx.usingVideo ? ctx.els.video : ctx.els.canvas;
  const w = ctx.usingVideo ? src.videoWidth : src.width;
  const h = ctx.usingVideo ? src.videoHeight : src.height;
  if (!(w > 0 && h > 0)) return null;
  const s = Math.min(1, 800 / Math.max(w, h));
  const c = document.createElement('canvas');
  c.width = Math.max(1, Math.round(w * s)); c.height = Math.max(1, Math.round(h * s));
  c.getContext('2d').drawImage(src, 0, 0, c.width, c.height);
  return c;
}

function addBookmark() {
  if (!bookmarkOK()) return;
  state.bmCounter += 1;
  const frameRef = state.view ? state.view.frameRef : currentFrameRef(ctx);
  const item = bookmarks.addLocal({
    id: newId(), frameRef, authorRole: AuthorRole.Viewer, utcTicks: nowTicks(),
    label: `Bookmark ${state.bmCounter}`, note: '', at: Date.now(), thumb: state.view ? null : makeThumb(),
  });
  if (!item) { ctx.announce('There are too many bookmarks.'); return; }
  const dropFrom = bookmarks.list().filter((b) => b.thumb);
  for (const old of dropFrom.slice(0, Math.max(0, dropFrom.length - MAX_THUMBS))) old.thumb = null;
  send(MessageType.BookmarkOp, encodeBookmarkOp({ op: BookmarkOpKind.Add, ...item }), 'the bookmark');
  log(Kind.Bookmark, Severity.Info, `Bookmark: ${item.label}`);
  ctx.announce(`Added ${item.label}. Edit its label and note in the Bookmarks tab.`);
  selectTab('bookmarks');
  renderBookmarks();
  const input = bmList.querySelector(`li[data-key="${item.key}"] .bm-label`);
  if (input) { input.focus(); input.select(); }
}

// A timeline marker is a short label on the shared timeline (101). It needs the Bookmarks feature on both sides.
const seenMarkers = new Set();

function addMarker(text) {
  const label = text.trim();
  if (!bookmarkOK() || label === '' || charCount(label) > MAX_LABEL_CHARS) return false;
  const id = newId();
  seenMarkers.add(idToHex(id));
  send(MessageType.TimelineMarker, encodeTimelineMarker({ id, utcTicks: nowTicks(), text: label }), 'the marker');
  log(Kind.Marker, Severity.Info, `Marker: ${label}`);
  ctx.announce('Marker added.');
  return true;
}

$('marker-form').addEventListener('submit', (ev) => {
  ev.preventDefault();
  const input = $('marker-text');
  if (addMarker(input.value)) input.value = '';
});

function offsetText(b) {
  return formatOffset(Math.max(0, b.at - state.liveAt));
}

function renderBookmarks() {
  bmList.textContent = '';
  const items = bookmarks.list();
  bmEmpty.hidden = items.length > 0;
  for (const b of items) bmList.append(bookmarkRow(b));
}

function counter(text, max) {
  const c = document.createElement('div');
  c.className = 'bm-count';
  const n = charCount(text);
  c.textContent = `${n} / ${max}`;
  c.classList.toggle('over', n > max);
  c.setAttribute('aria-hidden', 'true');
  return c;
}

function bookmarkRow(b) {
  const li = document.createElement('li');
  li.dataset.key = b.key;
  const own = b.authorRole === AuthorRole.Viewer;
  const meta = document.createElement('div');
  meta.className = 'bm-meta';
  const t = document.createElement('span');
  t.textContent = `${offsetText(b)} · ${own ? 'You' : 'The host'}`;
  meta.append(t);
  li.append(meta);
  if (own) {
    const label = document.createElement('input');
    label.type = 'text'; label.className = 'bm-field bm-label'; label.maxLength = 160; label.value = b.label;
    label.setAttribute('aria-label', 'Bookmark label');
    const lc = counter(b.label, MAX_LABEL_CHARS);
    const noteBox = document.createElement('textarea');
    noteBox.className = 'bm-field bm-note'; noteBox.maxLength = 4000; noteBox.value = b.note;
    noteBox.setAttribute('aria-label', 'Bookmark note');
    const nc = counter(b.note, MAX_NOTE_CHARS);
    let timer = null;
    const flush = () => {
      clearTimeout(timer);
      if (charCount(b.label) > MAX_LABEL_CHARS || charCount(b.note) > MAX_NOTE_CHARS) return;
      send(MessageType.BookmarkOp, encodeBookmarkOp({ op: BookmarkOpKind.Update, ...b }), 'the bookmark change');
    };
    const onInput = () => {
      b.label = label.value; b.note = noteBox.value;
      lc.textContent = `${charCount(b.label)} / ${MAX_LABEL_CHARS}`; lc.classList.toggle('over', charCount(b.label) > MAX_LABEL_CHARS);
      nc.textContent = `${charCount(b.note)} / ${MAX_NOTE_CHARS}`; nc.classList.toggle('over', charCount(b.note) > MAX_NOTE_CHARS);
      clearTimeout(timer); timer = setTimeout(flush, 600);
    };
    label.addEventListener('input', onInput); noteBox.addEventListener('input', onInput);
    label.addEventListener('change', flush); noteBox.addEventListener('change', flush);
    label.addEventListener('keydown', (ev) => { if (ev.key === 'Enter') { ev.preventDefault(); flush(); stage.focus({ preventScroll: true }); } });
    li.append(label, lc, noteBox, nc);
  } else {
    const l = document.createElement('div'); l.className = 'bm-label-text'; l.textContent = b.label;
    const n = document.createElement('div'); n.className = 'bm-note-text'; n.textContent = b.note;
    li.append(l, n);
  }
  const actions = document.createElement('div');
  actions.className = 'bm-actions';
  const jump = document.createElement('button');
  jump.type = 'button'; jump.className = 'btn'; jump.textContent = 'Jump to it';
  jump.disabled = !b.thumb;
  if (!b.thumb) jump.title = 'The picture for this bookmark was not kept';
  jump.addEventListener('click', () => reviewBookmark(b));
  actions.append(jump);
  if (own) {
    const del = document.createElement('button');
    del.type = 'button'; del.className = 'btn'; del.textContent = 'Delete';
    del.addEventListener('click', () => {
      send(MessageType.BookmarkOp, encodeBookmarkOp({ op: BookmarkOpKind.Remove, id: b.id }), 'the bookmark deletion');
      bookmarks.removeLocal(b.id);
      log(Kind.Bookmark, Severity.Info, `You deleted bookmark: ${b.label}`);
      renderBookmarks();
    });
    actions.append(del);
  }
  li.append(actions);
  return li;
}

function reviewBookmark(b) {
  if (!b.thumb) return;
  if (state.view) exitView();
  snapshot.width = b.thumb.width; snapshot.height = b.thumb.height;
  snapshot.getContext('2d').drawImage(b.thumb, 0, 0);
  showView({ kind: 'review', key: b.key, frameRef: b.frameRef }, `Looking at the bookmark "${b.label}". The screen is still live underneath.`, 'Back to live', () => { exitView(); ctx.announce('Back to the live picture.'); });
}

// ── Tabs ─────────────────────────────────────────────────────────────────────

const tabs = { timeline: [$('tab-timeline'), $('pane-timeline')], bookmarks: [$('tab-bookmarks'), $('pane-bookmarks')], ai: [$('tab-ai'), $('pane-ai')] };

function selectTab(name) {
  for (const [k, [tab, pane]] of Object.entries(tabs)) {
    const on = k === name;
    tab.setAttribute('aria-selected', String(on));
    tab.tabIndex = on ? 0 : -1;
    pane.hidden = !on;
  }
}

for (const [k, [tab]] of Object.entries(tabs)) {
  tab.addEventListener('click', () => selectTab(k));
  tab.addEventListener('keydown', (ev) => {
    if (ev.key !== 'ArrowRight' && ev.key !== 'ArrowLeft') return;
    ev.preventDefault();
    const names = Object.keys(tabs);
    const other = names[(names.indexOf(k) + (ev.key === 'ArrowRight' ? 1 : names.length - 1)) % names.length];
    selectTab(other);
    tabs[other][0].focus();
  });
}

// ── Messages from the host ───────────────────────────────────────────────────

function onCollab({ type, data }) {
  try {
    if (type === MessageType.AnnotationOp) {
      const op = decodeAnnotationOp(data);
      const r = annotations.apply(op, AuthorRole.Host);
      if (!r.changed) return;
      if (op.op === AnnotationOpKind.ClearAll) { state.selected = null; log(Kind.Annotation, Severity.Info, 'The host cleared all drawings'); ctx.announce('The host cleared all drawings.'); }
      else if (op.op === AnnotationOpKind.Remove) { if (state.selected === r.item.key) state.selected = null; log(Kind.Annotation, Severity.Info, `The host removed a ${SHAPE_NAMES[r.item.shape]}`); }
      else if (op.op === AnnotationOpKind.Add && r.item.shape !== Shape.Laser) log(Kind.Annotation, Severity.Info, `The host added a ${SHAPE_NAMES[r.item.shape]}`);
      refreshControls(); scheduleRender();
    } else if (type === MessageType.FreezeFrame) {
      const f = decodeFreezeFrame(data);
      if (f.state === 1) { setFreezeLocal(true, f.initiatorRole, f.frameRef); log(Kind.Freeze, Severity.Info, f.initiatorRole === AuthorRole.Host ? 'The host froze the picture' : 'The picture was frozen'); }
      else { setFreezeLocal(false); log(Kind.Freeze, Severity.Info, 'The picture was unfrozen'); }
    } else if (type === MessageType.TimelineMarker) {
      const m = decodeTimelineMarker(data);
      const key = idToHex(m.id);
      if (seenMarkers.has(key)) return; // the same marker id is logged once, whoever sent it
      seenMarkers.add(key);
      log(Kind.Marker, Severity.Info, `The host marked: ${m.text}`);
    } else if (type === MessageType.BookmarkOp) {
      const op = decodeBookmarkOp(data);
      const r = bookmarks.apply(op, AuthorRole.Host);
      if (!r.changed) return;
      if (op.op === BookmarkOpKind.Add) { r.item.at = Date.now(); r.item.thumb = null; log(Kind.Bookmark, Severity.Info, `The host bookmarked: ${r.item.label}`); }
      renderBookmarks();
    }
  } catch {
    log(Kind.Error, Severity.Warning, 'Ignored a message from the host that could not be understood');
  }
}

// ── Keyboard ─────────────────────────────────────────────────────────────────

function typingTarget(t) {
  if (!(t instanceof Element)) return false;
  return t.closest('input, textarea, select, [contenteditable=""], [contenteditable="true"]') !== null;
}

document.addEventListener('keydown', (ev) => {
  if (ctx.els.liveScreen.hidden || ev.defaultPrevented) return;
  if (typingTarget(ev.target)) return;
  if (ev.ctrlKey || ev.altKey || ev.metaKey) return;
  const key = ev.key.length === 1 ? ev.key.toLowerCase() : ev.key;
  if (key === 'Escape') {
    if (state.drawing) { cancelDrawing(); scheduleRender(); }
    else if (state.view?.kind === 'review') exitView();
    else if (state.tool !== null) setTool(null);
    else if (state.selected) { state.selected = null; refreshControls(); scheduleRender(); }
    return;
  }
  if ((key === 'Delete' || key === 'Backspace') && state.selected) { ev.preventDefault(); deleteSelected(); return; }
  if (TOOL_KEYS[key]) { if (annotOK()) { ev.preventDefault(); setTool(state.tool === TOOL_KEYS[key] ? null : TOOL_KEYS[key]); } return; }
  if (key === 'f') { ev.preventDefault(); toggleFreeze(); return; }
  if (key === 'b') { ev.preventDefault(); addBookmark(); return; }
  if (key >= '1' && key <= '6' && annotOK()) { setColor(Number(key) - 1); }
});

// Roving tabindex across the toolbar's buttons (ARIA toolbar pattern).
const rovers = () => [...toolbar.querySelectorAll('button')].filter((b) => !b.disabled);

function syncRoving(active) {
  for (const b of toolbar.querySelectorAll('button')) b.tabIndex = b === active ? 0 : -1;
}

toolbar.addEventListener('focusin', (ev) => { if (ev.target instanceof HTMLButtonElement) syncRoving(ev.target); });
toolbar.addEventListener('keydown', (ev) => {
  if (!(ev.target instanceof HTMLButtonElement)) return;
  const list = rovers();
  const i = list.indexOf(ev.target);
  let next = -1;
  if (ev.key === 'ArrowRight') next = (i + 1) % list.length;
  else if (ev.key === 'ArrowLeft') next = (i - 1 + list.length) % list.length;
  else if (ev.key === 'Home') next = 0;
  else if (ev.key === 'End') next = list.length - 1;
  if (next >= 0) { ev.preventDefault(); list[next].focus(); }
});

for (const b of toolButtons) b.addEventListener('click', () => setTool(state.tool === b.dataset.tool ? null : b.dataset.tool));
for (const s of swatches) s.addEventListener('click', () => setColor(Number(s.dataset.color)));
btn.undo.addEventListener('click', undoOwn);
btn.del.addEventListener('click', deleteSelected);
btn.clear.addEventListener('click', armClear);
btn.freeze.addEventListener('click', toggleFreeze);
btn.bookmark.addEventListener('click', addBookmark);
$('bookmark-add').addEventListener('click', addBookmark);

// ── Session hooks ────────────────────────────────────────────────────────────

function reset() {
  annotations.clear(); bookmarks.clear(); seenMarkers.clear();
  state.features = 0; state.selected = null; state.tool = null; state.bmCounter = 0;
  clearTimeout(state.clearArmed); state.clearArmed = null; btn.clear.textContent = 'Clear all';
  state.drawing = null;
  hideTextInput();
  exitView();
  for (const b of toolButtons) b.setAttribute('aria-pressed', 'false');
  stage.dataset.tool = 'none';
  setColor(0);
  renderBookmarks();
  selectTab('timeline');
  refreshControls(); scheduleRender();
}

ctx.hooks.push((name, payload) => {
  if (name === 'hostHello') { state.features = payload.features; refreshControls(); }
  else if (name === 'live') { state.liveAt = Date.now(); refreshControls(); scheduleRender(); syncRoving(toolbar.querySelector('button:not(:disabled)')); }
  else if (name === 'collab') onCollab(payload);
  else if (name === 'ended') reset();
  else if (name === 'frame') {
    const sig = `${ctx.els.canvas.width}x${ctx.els.canvas.height}`;
    if (sig !== lastSignature) { lastSignature = sig; scheduleRender(); }
  }
});

new ResizeObserver(() => scheduleRender()).observe(stage);
ctx.els.video.addEventListener('resize', scheduleRender);
setInterval(() => { if (annotations.prune(Date.now())) { refreshControls(); scheduleRender(); } }, Math.min(500, LASER_LIFETIME_MS / 4));

readPalette();
matchMedia('(prefers-color-scheme: dark)').addEventListener?.('change', readPalette);
stage.dataset.tool = 'none';
syncRoving(toolButtons[0]);
refreshControls();
