// Draws media-jpeg frames onto a canvas, in arrival order, the way the desktop viewer does:
// FullScreen replaces the picture, ScreenDelta / StreamFrame patch a region (docs/PROTOCOL.md).
// JPEG decoding is asynchronous, so frames go through one promise chain to keep their order.

const MAX_SIDE = 16384;
const MAX_PIXELS = 64 * 1024 * 1024;
const MAX_QUEUE = 120;

export class JpegScreen {
  /**
   * @param {HTMLCanvasElement} canvas
   * @param {{onFrame?: (info:{sequence:number|null, width:number, height:number}) => void, onError?: (msg:string) => void}} hooks
   */
  constructor(canvas, hooks = {}) {
    this.canvas = canvas;
    this.ctx = canvas.getContext('2d');
    this.hooks = hooks;
    this._chain = Promise.resolve();
    this._pending = 0;
    this._needFull = false;
    this.lastSequence = null;
    this.frames = 0;
  }

  get width() { return this.canvas.width; }
  get height() { return this.canvas.height; }

  /** Queue one frame from the session's `jpeg` event. */
  push(frame) {
    if (this._pending >= MAX_QUEUE) this._needFull = true; // we cannot keep up: wait for a full picture
    if (this._needFull && frame.kind !== 'full') return;
    this._pending++;
    this._chain = this._chain.then(() => this._apply(frame)).catch((e) => {
      this.hooks.onError?.(String(e?.message ?? e));
    }).finally(() => { this._pending--; });
  }

  async _apply(frame) {
    const blob = new Blob([frame.image], { type: 'image/jpeg' });
    const bitmap = await createImageBitmap(blob);
    try {
      const { width: bw, height: bh } = bitmap;
      if (bw < 1 || bh < 1 || bw > MAX_SIDE || bh > MAX_SIDE || bw * bh > MAX_PIXELS) throw new Error('image dimensions out of range');
      let x = 0, y = 0;
      if (frame.kind === 'full') {
        this._resize(bw, bh, false);
        this._needFull = false;
      } else {
        x = frame.x; y = frame.y;
        // The region fields are the host's claim; the decoded pixels decide how much we draw.
        await this._grow(x + frame.width, y + frame.height);
      }
      const dw = frame.kind === 'full' ? bw : frame.width;
      const dh = frame.kind === 'full' ? bh : frame.height;
      this.ctx.drawImage(bitmap, x, y, dw, dh);
      this.frames++;
      if (frame.kind === 'stream') this.lastSequence = frame.sequence >>> 0;
      this.hooks.onFrame?.({ sequence: frame.kind === 'stream' ? this.lastSequence : null, width: this.canvas.width, height: this.canvas.height });
    } finally {
      bitmap.close?.();
    }
  }

  _resize(w, h) {
    if (this.canvas.width !== w || this.canvas.height !== h) {
      this.canvas.width = w;
      this.canvas.height = h;
    }
  }

  async _grow(w, h) {
    if (w > MAX_SIDE || h > MAX_SIDE || w * h > MAX_PIXELS) throw new Error('region out of range');
    if (this.canvas.width >= w && this.canvas.height >= h) return;
    const old = this.canvas.width > 0 && this.canvas.height > 0 ? await createImageBitmap(this.canvas) : null;
    this.canvas.width = Math.max(this.canvas.width, w);
    this.canvas.height = Math.max(this.canvas.height, h);
    if (old) {
      this.ctx.drawImage(old, 0, 0);
      old.close?.();
    }
  }
}
