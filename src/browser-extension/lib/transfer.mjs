// Fetches the pieces of a stream: several at a time, retried with growing pauses, handed on in order.

import { checkReach } from './url.mjs';

const WHOLE_CHUNK = 4 * 1024 * 1024;
const STALL_MS = 30000;
const FATAL_STATUS = new Set([400, 401, 403, 404, 410, 451]); // asking many times won't change these

export class HttpError extends Error {
  constructor(status) {
    super(status === 401 || status === 403 ? `the site refused access (HTTP ${status})` : `the site answered HTTP ${status}`);
    this.status = status;
  }
}

function pause(ms, signal) {
  return new Promise((resolve, reject) => {
    signal.throwIfAborted();
    const stop = () => { clearTimeout(timer); reject(signal.reason); };
    const timer = setTimeout(() => { signal.removeEventListener('abort', stop); resolve(); }, ms);
    signal.addEventListener('abort', stop, { once: true });
  });
}

export async function decryptAes128(data, key, iv) {
  if (key.length !== 16) throw new Error('the encryption key is not valid');
  const imported = await crypto.subtle.importKey('raw', key, 'AES-CBC', false, ['decrypt']);
  return new Uint8Array(await crypto.subtle.decrypt({ name: 'AES-CBC', iv }, imported, data));
}

export class Transfer {
  /**
   * onStuck(error, item): called when a piece keeps failing; resolves to 'retry' or 'skip'.
   * onProgress(): called when bytes, doneParts or missing change.
   */
  constructor({ signal, fetchImpl = (...a) => fetch(...a), concurrency = 6, attempts = 5, backoffMs = 600,
    wholeChunk = WHOLE_CHUNK, onStuck = async (error) => { throw error; }, onProgress = () => {} }) {
    Object.assign(this, { signal, fetchImpl, concurrency, attempts, backoffMs, wholeChunk, onStuck, onProgress });
    this.active = 0;
    this.waiting = [];
    this.keys = new Map();
    this.bytes = 0;       // received from the network
    this.doneParts = 0;
    this.doneSeconds = 0;
    this.missing = 0;     // parts the user chose to skip
  }

  async #slot(work) {
    // The slot is handed straight to the next in line, so the limit can't be overshot.
    if (this.active >= this.concurrency) await new Promise((resolve) => this.waiting.push(resolve));
    else this.active++;
    try {
      this.signal.throwIfAborted();
      return await work();
    } finally {
      if (this.waiting.length) this.waiting.shift()();
      else this.active--;
    }
  }

  /** Counts parts from the beginning again, for when all of them are loaded a second time. */
  restart() {
    this.doneParts = this.doneSeconds = this.missing = 0;
    this.onProgress();
  }

  #count(bytes) {
    this.bytes += bytes;
    this.onProgress();
  }

  /** One request. onResponse checks the headers; the body is cut off when nothing arrives for a while. */
  async #request(url, range, read) {
    const stall = new AbortController();
    const signal = AbortSignal.any([this.signal, stall.signal]);
    let timer;
    const alive = () => {
      clearTimeout(timer);
      timer = setTimeout(() => stall.abort(new Error('the site stopped sending data')), STALL_MS);
    };
    alive();
    try {
      const headers = range ? { Range: `bytes=${range.offset}-${range.offset + range.length - 1}` } : {};
      const response = await this.fetchImpl(url, { signal, headers, credentials: 'include', cache: 'no-store' });
      if (response.redirected) checkReach(response.url, url);
      if (!response.ok) {
        response.body?.cancel().catch(() => {});
        throw new HttpError(response.status);
      }
      return await read(response, alive);
    } finally {
      clearTimeout(timer);
    }
  }

  async #readAll(response, alive) {
    const parts = [];
    let length = 0;
    try {
      for (const reader = response.body.getReader(); ;) {
        const { value, done } = await reader.read();
        if (done) break;
        alive();
        parts.push(value);
        length += value.length;
        this.#count(value.length);
      }
    } catch (error) {
      this.bytes -= length; // a retry fetches these again
      throw error;
    }
    const out = new Uint8Array(length);
    let at = 0;
    for (const part of parts) { out.set(part, at); at += part.length; }
    return out;
  }

  /** Runs work until it succeeds, the user skips it, or the transfer is cancelled. */
  async #persist(item, work) {
    for (;;) {
      let error;
      for (let attempt = 0; attempt < this.attempts; attempt++) {
        if (attempt) await pause(this.backoffMs * 2 ** (attempt - 1) * (0.75 + Math.random() / 2), this.signal);
        try {
          return await this.#slot(work);
        } catch (e) {
          this.signal.throwIfAborted();
          error = e;
          if (FATAL_STATUS.has(e.status) && attempt >= 1) break;
        }
      }
      if (await this.onStuck(error, item) === 'skip') return null;
      this.signal.throwIfAborted();
    }
  }

  async #key(url) {
    if (!this.keys.has(url)) {
      const loading = this.#request(url, null, (r, alive) => this.#readAll(r, alive));
      this.keys.set(url, loading);
      loading.catch(() => this.keys.delete(url));
    }
    return this.keys.get(url);
  }

  async #piece(item) {
    const data = await this.#persist(item, async () => {
      const { range } = item;
      let bytes = await this.#request(item.url, range, async (response, alive) => {
        const all = await this.#readAll(response, alive);
        // Some servers ignore Range and send the whole file.
        return range && response.status === 200 ? all.subarray(range.offset, range.offset + range.length) : all;
      });
      if (range && bytes.length !== range.length) throw new Error('the site sent an incomplete part');
      if (item.key) bytes = await decryptAes128(bytes, await this.#key(item.key.url), item.iv);
      return bytes;
    });
    if (data) {
      this.doneParts++;
      this.doneSeconds += item.duration || 0;
    } else this.missing++;
    this.onProgress();
    return data;
  }

  /** Loads ahead by at most `concurrency` pieces and yields the results in order. */
  async *#ordered(count, load) {
    const pending = [];
    for (let next = 0; next < count || pending.length;) {
      while (next < count && pending.length < this.concurrency) {
        const piece = load(next++);
        piece.catch(() => {}); // reported when its turn comes
        pending.push(piece);
      }
      yield await pending.shift();
    }
  }

  /** A single file of any size: in ranges when the site allows it, else as one stream. */
  async *#whole(item) {
    const size = this.wholeChunk;
    let total = 0;
    let stream = null;
    const first = await this.#persist({ ...item, required: true }, () =>
      this.#request(item.url, { offset: 0, length: size }, async (response, alive) => {
        const match = /\/(\d+)\s*$/.exec(response.headers.get('content-range') || '');
        if (response.status === 206 && match) {
          total = Number(match[1]);
          return this.#readAll(response, alive);
        }
        await response.body?.cancel();
        stream = true;
        return new Uint8Array(0);
      }));
    if (!stream) {
      yield first;
      const count = Math.max(0, Math.ceil(total / size) - 1);
      yield* this.#ordered(count, (i) => {
        const offset = (i + 1) * size;
        const range = { offset, length: Math.min(size, total - offset) };
        return this.#persist({ ...item, required: true }, async () => {
          const bytes = await this.#request(item.url, range, (r, alive) => {
            if (r.status !== 206) throw new Error('the site stopped allowing partial downloads');
            return this.#readAll(r, alive);
          });
          if (bytes.length !== range.length) throw new Error('the site sent an incomplete part');
          return bytes;
        });
      });
      return;
    }

    const response = await this.#persist({ ...item, required: true }, async () => {
      const r = await this.fetchImpl(item.url, { signal: this.signal, credentials: 'include', cache: 'no-store' });
      if (!r.ok) throw new HttpError(r.status);
      return r;
    });
    for (const reader = response.body.getReader(); ;) {
      const { value, done } = await reader.read();
      if (done) return;
      this.#count(value.length);
      yield value;
    }
  }

  /** The pieces of one track, in order: { data, group }. Skipped pieces are left out. */
  async *chunks(items) {
    for (let at = 0; at < items.length;) {
      const item = items[at];
      if (item.whole) {
        for await (const data of this.#whole(item)) yield { data, group: item.group || 0 };
        this.doneParts++;
        this.doneSeconds += item.duration || 0;
        this.onProgress();
        at++;
        continue;
      }
      let end = at;
      while (end < items.length && !items[end].whole) end++;
      const run = items.slice(at, end);
      let i = 0;
      for await (const data of this.#ordered(run.length, (n) => this.#piece(run[n]))) {
        const { group = 0 } = run[i++];
        if (data) yield { data, group };
      }
      at = end;
    }
  }
}
