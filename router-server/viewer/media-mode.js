// Which picture the viewer shows once the host can change media path mid-session (P7.1: the host's quality
// ladder drops from H.264 to media-jpeg on a bad link and comes back later, without ending the session).
// Pure decision logic so it can be tested without a browser; app.js applies the result to the canvas/video.
//
//   H.264 -> JPEG: the host stopped the video track and now sends JPEG frames. A JPEG frame while showing video
//                  means the host moved, so show the canvas.
//   JPEG -> H.264: the video element's decoded frame counter advanced since the switch, so show the video again.

export class MediaMode {
  constructor() {
    this.mode = 'none'; // 'none' | 'h264' | 'jpeg'
    this._hadVideo = false;
    this._videoFramesAtSwitch = 0;
  }

  /** The first picture of the session decides the starting mode. */
  start(isVideo, videoFrames = 0) {
    this.mode = isVideo ? 'h264' : 'jpeg';
    this._hadVideo = isVideo; // a session that began on JPEG has no video track to return to
    this._videoFramesAtSwitch = videoFrames;
    return this.mode;
  }

  /** A media-jpeg frame arrived. Returns 'jpeg' when the display must switch to the canvas, else null. */
  onJpegFrame(videoFrames = 0) {
    if (this.mode !== 'h264') return null;
    this.mode = 'jpeg';
    this._videoFramesAtSwitch = videoFrames;
    return 'jpeg';
  }

  /** Polled with the video element's decoded frame total. Returns 'h264' when video resumed, else null. */
  onVideoPoll(videoFrames) {
    if (this.mode !== 'jpeg' || !this._hadVideo) return null;
    if (!(videoFrames > this._videoFramesAtSwitch)) return null;
    this.mode = 'h264';
    return 'h264';
  }

  reset() {
    this.mode = 'none';
    this._hadVideo = false;
    this._videoFramesAtSwitch = 0;
  }
}
