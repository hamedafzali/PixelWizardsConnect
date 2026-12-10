// Pure geometry for mapping between pointer positions, the displayed frame and the 0..1
// coordinates annotations use on the wire. Kept free of the DOM so it can be unit tested.

/**
 * Where a w x h picture lands inside a box when it is scaled to fit without cropping
 * (object-fit: contain), centred. Returns pixels relative to the box.
 */
export function containRect(boxW, boxH, contentW, contentH) {
  if (!(boxW > 0 && boxH > 0 && contentW > 0 && contentH > 0)) return { x: 0, y: 0, w: 0, h: 0 };
  const scale = Math.min(boxW / contentW, boxH / contentH);
  const w = contentW * scale;
  const h = contentH * scale;
  return { x: (boxW - w) / 2, y: (boxH - h) / 2, w, h };
}

const clamp01 = (v) => Math.min(1, Math.max(0, v));

/** Pointer position (relative to the same box as `rect`) to 0..1 of the frame, clamped to the frame. */
export function toNormalized(px, py, rect) {
  if (!(rect.w > 0 && rect.h > 0)) return null;
  return { x: clamp01((px - rect.x) / rect.w), y: clamp01((py - rect.y) / rect.h) };
}

/** True when the pointer is over the displayed frame, not the letterbox bars. */
export function insideRect(px, py, rect) {
  return px >= rect.x && py >= rect.y && px <= rect.x + rect.w && py <= rect.y + rect.h;
}

/** 0..1 to pixels in the overlay's own coordinate space (the overlay is sized to the frame). */
export function fromNormalized(p, w, h) {
  return { x: p.x * w, y: p.y * h };
}

/** Round a normalized value through float32, which is what travels on the wire. */
export function toFloat32(v) {
  return Math.fround(v);
}
