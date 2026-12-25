// Errors whose message is meant to be shown to the user as it is.

/** The stream is protected (Widevine, PlayReady, FairPlay, SAMPLE-AES). It is refused, never worked around. */
export class DrmError extends Error {
  constructor(system) {
    super(`This video is protected by DRM${system ? ` (${system})` : ''} and can't be downloaded.`);
    this.name = 'DrmError';
  }
}

export class LiveError extends Error {
  constructor() {
    super("This is a live stream. Browser mode can't record live video; try again when the recording is available.");
    this.name = 'LiveError';
  }
}

/** Video and audio can't be joined into one file; they can still be saved separately. */
export class MuxError extends Error {
  constructor(message) {
    super(message);
    this.name = 'MuxError';
  }
}
