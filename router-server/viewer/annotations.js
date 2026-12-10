// Pure state for annotations and bookmarks: ownership rules, caps, hit testing and FrameRef choice.
// No DOM, so it is unit tested. Remote ops are applied with the sender's role, which is the role of
// the peer on the other end of the channel (the host), never the authorRole claimed in the payload.
import { AnnotationOpKind, AuthorRole, BookmarkOpKind, Shape, idToHex } from './collab.js';
import { RefKind } from './protocol.js';

export const MAX_ANNOTATIONS = 500;
export const MAX_BOOKMARKS = 200;
export const LASER_LIFETIME_MS = 2000;
export const MAX_STROKE_POINTS = 1000;

/**
 * Items are plain objects: {key, id, authorRole, frameRef, shape, colorIndex, widthPx, flags, points, text, expiresAt?}.
 * The host may update or remove anything (it moderates the shared canvas); a peer otherwise only
 * touches its own items. Either peer may clear everything.
 */
export class AnnotationStore {
  constructor() {
    this.items = new Map();
  }

  get size() { return this.items.size; }
  list() { return [...this.items.values()]; }
  get(key) { return this.items.get(key); }
  clear() { const had = this.items.size > 0; this.items.clear(); return had; }

  /** Insert an item this side created. */
  addLocal(op, now = Date.now()) {
    const item = toItem(op, now);
    if (!this.items.has(item.key) && this.items.size >= MAX_ANNOTATIONS) return null;
    this.items.set(item.key, item);
    return item;
  }

  removeLocal(id) {
    return this.items.delete(idToHex(id));
  }

  /** The newest non-ephemeral item the given role created, for Undo. */
  lastOwn(role) {
    let found = null;
    for (const it of this.items.values()) if (it.authorRole === role && it.shape !== Shape.Laser && !(it.flags & 2)) found = it;
    return found;
  }

  /** Drop expired ephemeral items. Returns true when something went. */
  prune(now) {
    let changed = false;
    for (const [k, it] of this.items) if (it.expiresAt !== undefined && it.expiresAt <= now) { this.items.delete(k); changed = true; }
    return changed;
  }

  /**
   * Apply a decoded AnnotationOp received from the peer whose role is senderRole.
   * @returns {{changed:boolean, item?:object, why?:string}}
   */
  apply(op, senderRole, now = Date.now()) {
    if (op.op === AnnotationOpKind.ClearAll) return { changed: this.clear() };
    const key = idToHex(op.id);
    const existing = this.items.get(key);
    const privileged = senderRole === AuthorRole.Host;
    if (op.op === AnnotationOpKind.Remove) {
      if (!existing) return { changed: false, why: 'unknown' };
      if (!privileged && existing.authorRole !== senderRole) return { changed: false, why: 'not-owner' };
      this.items.delete(key);
      return { changed: true, item: existing };
    }
    if (op.op === AnnotationOpKind.Add) {
      if (existing && !privileged && existing.authorRole !== senderRole) return { changed: false, why: 'not-owner' };
      if (!existing && this.items.size >= MAX_ANNOTATIONS) return { changed: false, why: 'full' };
      const item = toItem({ ...op, authorRole: existing ? existing.authorRole : senderRole }, now);
      this.items.set(key, item);
      return { changed: true, item };
    }
    if (op.op === AnnotationOpKind.Update) {
      if (!existing) return { changed: false, why: 'unknown' };
      if (!privileged && existing.authorRole !== senderRole) return { changed: false, why: 'not-owner' };
      const item = toItem({ ...op, authorRole: existing.authorRole }, now);
      this.items.set(key, item);
      return { changed: true, item };
    }
    return { changed: false, why: 'unknown-op' };
  }
}

function toItem(op, now) {
  const ephemeral = op.shape === Shape.Laser || (op.flags & 2) !== 0;
  const item = {
    key: idToHex(op.id), id: op.id, authorRole: op.authorRole, frameRef: op.frameRef, shape: op.shape,
    colorIndex: op.colorIndex, widthPx: op.widthPx, flags: op.flags ?? 0, points: op.points, text: op.text ?? '',
  };
  if (ephemeral) item.expiresAt = now + LASER_LIFETIME_MS;
  return item;
}

/** Bookmarks: the same ownership idea, except the host may not edit the viewer's. */
export class BookmarkStore {
  constructor() { this.items = new Map(); }
  get size() { return this.items.size; }
  list() { return [...this.items.values()]; }
  get(key) { return this.items.get(key); }
  clear() { this.items.clear(); }

  addLocal(b) {
    if (this.items.size >= MAX_BOOKMARKS) return null;
    const item = { ...b, key: idToHex(b.id) };
    this.items.set(item.key, item);
    return item;
  }

  removeLocal(id) { return this.items.delete(idToHex(id)); }

  apply(op, senderRole) {
    const key = idToHex(op.id);
    const existing = this.items.get(key);
    if (op.op === BookmarkOpKind.Remove) {
      if (!existing) return { changed: false, why: 'unknown' };
      if (existing.authorRole !== senderRole) return { changed: false, why: 'not-owner' };
      this.items.delete(key);
      return { changed: true, item: existing };
    }
    if (op.op === BookmarkOpKind.Add) {
      if (existing) return { changed: false, why: 'duplicate' };
      if (this.items.size >= MAX_BOOKMARKS) return { changed: false, why: 'full' };
      const item = { ...op, authorRole: senderRole, key };
      this.items.set(key, item);
      return { changed: true, item };
    }
    if (op.op === BookmarkOpKind.Update) {
      if (!existing) return { changed: false, why: 'unknown' };
      if (existing.authorRole !== senderRole) return { changed: false, why: 'not-owner' };
      Object.assign(existing, { label: op.label, note: op.note });
      return { changed: true, item: existing };
    }
    return { changed: false, why: 'unknown-op' };
  }
}

/** The FrameRef for "what the person is looking at now". Falls back to the last known value, then 0. */
export function currentFrameRef({ usingVideo, lastRtp, lastSequence }) {
  return usingVideo
    ? { streamId: 0, refKind: RefKind.RtpTimestamp, value: (lastRtp ?? 0) >>> 0 }
    : { streamId: 0, refKind: RefKind.StreamFrameSequence, value: (lastSequence ?? 0) >>> 0 };
}

/** Drop points closer than minDist to the previous kept one; keep at most max by even sampling, always the last. */
export function simplifyPoints(points, minDist = 0.003, max = MAX_STROKE_POINTS) {
  const out = [];
  for (const p of points) {
    const last = out[out.length - 1];
    if (!last || Math.hypot(p.x - last.x, p.y - last.y) >= minDist) out.push(p);
  }
  const tail = points[points.length - 1];
  if (out.length && tail && out[out.length - 1] !== tail) out.push(tail);
  if (out.length <= max) return out;
  const sampled = [];
  const step = (out.length - 1) / (max - 1);
  for (let i = 0; i < max; i++) sampled.push(out[Math.round(i * step)]);
  return sampled;
}

function distToSegment(px, py, a, b) {
  const dx = b.x - a.x, dy = b.y - a.y;
  const len2 = dx * dx + dy * dy;
  const t = len2 === 0 ? 0 : Math.max(0, Math.min(1, ((px - a.x) * dx + (py - a.y) * dy) / len2));
  return Math.hypot(px - (a.x + t * dx), py - (a.y + t * dy));
}

/** Is (x, y), normalized, within tol of the item? Text is hit inside its approximate box. */
export function hitTest(item, x, y, tol = 0.015) {
  const pts = item.points;
  if (pts.length === 0) return false;
  switch (item.shape) {
    case Shape.Text: {
      const w = Math.max(0.02, [...item.text].length * 0.011);
      return x >= pts[0].x - tol && x <= pts[0].x + w + tol && y >= pts[0].y - 0.03 - tol && y <= pts[0].y + tol;
    }
    case Shape.Rectangle: {
      if (pts.length < 2) return false;
      const x0 = Math.min(pts[0].x, pts[1].x), x1 = Math.max(pts[0].x, pts[1].x);
      const y0 = Math.min(pts[0].y, pts[1].y), y1 = Math.max(pts[0].y, pts[1].y);
      const corners = [{ x: x0, y: y0 }, { x: x1, y: y0 }, { x: x1, y: y1 }, { x: x0, y: y1 }];
      return corners.some((c, i) => distToSegment(x, y, c, corners[(i + 1) % 4]) <= tol);
    }
    case Shape.Ellipse: {
      if (pts.length < 2) return false;
      const cx = (pts[0].x + pts[1].x) / 2, cy = (pts[0].y + pts[1].y) / 2;
      const rx = Math.abs(pts[1].x - pts[0].x) / 2, ry = Math.abs(pts[1].y - pts[0].y) / 2;
      if (rx === 0 || ry === 0) return false;
      const d = Math.hypot((x - cx) / rx, (y - cy) / ry);
      return Math.abs(d - 1) * Math.min(rx, ry) <= tol;
    }
    default: { // stroke, arrow, laser
      if (pts.length === 1) return Math.hypot(x - pts[0].x, y - pts[0].y) <= tol;
      for (let i = 1; i < pts.length; i++) if (distToSegment(x, y, pts[i - 1], pts[i]) <= tol) return true;
      return false;
    }
  }
}

/** The topmost (newest) item at the point, or null. */
export function pick(store, x, y, tol) {
  const items = store.list();
  for (let i = items.length - 1; i >= 0; i--) if (hitTest(items[i], x, y, tol)) return items[i];
  return null;
}
