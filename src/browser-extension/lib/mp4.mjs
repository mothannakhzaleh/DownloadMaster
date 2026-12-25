// Fragmented MP4 (ISO BMFF) reading and joining: takes one or more fMP4 tracks that arrive as separate
// streams and writes one playable file. Nothing is re-encoded; only box headers are rewritten.
import { DrmError, MuxError } from './errors.mjs';

const view = (bytes) => new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
const typeAt = (bytes, at) => String.fromCharCode(bytes[at], bytes[at + 1], bytes[at + 2], bytes[at + 3]);

export function concatBytes(parts) {
  const out = new Uint8Array(parts.reduce((n, p) => n + p.length, 0));
  let at = 0;
  for (const part of parts) { out.set(part, at); at += part.length; }
  return out;
}

function u32(...values) {
  const out = new Uint8Array(values.length * 4);
  const v = view(out);
  values.forEach((value, i) => v.setUint32(i * 4, value));
  return out;
}

function makeBox(type, ...parts) {
  const body = concatBytes(parts);
  const head = u32(body.length + 8, 0);
  for (let i = 0; i < 4; i++) head[4 + i] = type.charCodeAt(i);
  return concatBytes([head, body]);
}

/** Header at an offset: { type, header, size }; null when more bytes are needed. size 0 = to the end. */
function headerAt(bytes, at) {
  if (at + 8 > bytes.length) return null;
  const v = view(bytes);
  const type = typeAt(bytes, at + 4);
  let size = v.getUint32(at);
  let header = 8;
  if (size === 1) {
    if (at + 16 > bytes.length) return null;
    size = Number(v.getBigUint64(at + 8));
    header = 16;
  }
  if (!/^[\x20-\x7e\xa9]{4}$/.test(type) || (size !== 0 && size < header)) {
    throw new MuxError('The video data is not a valid MP4 file.');
  }
  return { type, header, size };
}

/** Child boxes between two offsets, as { type, start, end, body } offsets into bytes. */
export function readBoxes(bytes, start = 0, end = bytes.length) {
  const boxes = [];
  while (start + 8 <= end) {
    const head = headerAt(bytes, start);
    if (!head) break;
    const boxEnd = head.size === 0 ? end : start + head.size;
    if (boxEnd > end) throw new MuxError('The video data is cut off.');
    boxes.push({ type: head.type, start, end: boxEnd, body: start + head.header });
    start = boxEnd;
  }
  return boxes;
}

const find = (bytes, parent, type) => readBoxes(bytes, parent.body, parent.end).find((b) => b.type === type);
function need(bytes, parent, type) {
  const found = find(bytes, parent, type);
  if (!found) throw new MuxError(`The video header is incomplete (${type}).`);
  return found;
}
const slice = (bytes, box) => bytes.subarray(box.start, box.end);

/** Reads a moov box. Throws DrmError when the samples are encrypted. */
export function parseInit(moov) {
  const root = { body: headerAt(moov, 0).header, end: moov.length };
  const boxes = readBoxes(moov, root.body, root.end);
  if (boxes.some((b) => b.type === 'pssh')) throw new DrmError('');

  const v = view(moov);
  const mvex = boxes.find((b) => b.type === 'mvex');
  const trex = new Map();
  for (const box of mvex ? readBoxes(moov, mvex.body, mvex.end) : []) {
    if (box.type !== 'trex') continue;
    trex.set(v.getUint32(box.body + 4), {
      bytes: slice(moov, box), duration: v.getUint32(box.body + 12), flags: v.getUint32(box.body + 20)
    });
  }

  const tracks = boxes.filter((b) => b.type === 'trak').map((trak) => {
    const tkhd = need(moov, trak, 'tkhd');
    const mdia = need(moov, trak, 'mdia');
    const mdhd = need(moov, mdia, 'mdhd');
    const hdlr = need(moov, mdia, 'hdlr');
    const stsd = need(moov, need(moov, need(moov, mdia, 'minf'), 'stbl'), 'stsd');
    if (readBoxes(moov, stsd.body + 8, stsd.end).some((e) => e.type === 'encv' || e.type === 'enca')) {
      throw new DrmError('');
    }
    const id = v.getUint32(tkhd.body + (moov[tkhd.body] === 1 ? 20 : 12));
    const timescale = v.getUint32(mdhd.body + (moov[mdhd.body] === 1 ? 20 : 12));
    if (!timescale) throw new MuxError('The video header has no time scale.');
    const handler = typeAt(moov, hdlr.body + 8);
    return {
      id, timescale, handler, trak: slice(moov, trak), trex: trex.get(id),
      // Two headers describe the same track when everything a decoder reads from them is equal.
      signature: `${handler}:${timescale}:${slice(moov, stsd).join()}`
    };
  });
  if (!tracks.length) throw new MuxError('The video header has no tracks.');

  const mvhd = boxes.find((b) => b.type === 'mvhd');
  if (!mvhd) throw new MuxError('The video header is incomplete (mvhd).');
  return {
    tracks,
    fragmented: !!mvex,
    mvhd: slice(moov, mvhd),
    movieTimescale: v.getUint32(mvhd.body + (moov[mvhd.body] === 1 ? 20 : 12)) || 1000,
    signature: tracks.map((t) => t.signature).join('|')
  };
}

/** Reads the parts of a moof the joiner needs: per track id, time, duration and patch offsets. */
export function parseFragment(moof, init) {
  const v = view(moof);
  const root = { body: headerAt(moof, 0).header, end: moof.length };
  const boxes = readBoxes(moof, root.body, root.end);
  const mfhd = boxes.find((b) => b.type === 'mfhd');

  const trafs = boxes.filter((b) => b.type === 'traf').map((traf) => {
    const children = readBoxes(moof, traf.body, traf.end);
    if (children.some((b) => b.type === 'senc')) throw new DrmError('');
    const tfhd = children.find((b) => b.type === 'tfhd');
    if (!tfhd) throw new MuxError('A video fragment is incomplete (tfhd).');
    const flags = v.getUint32(tfhd.body) & 0xffffff;
    const id = v.getUint32(tfhd.body + 4);
    const track = init.tracks.find((t) => t.id === id);
    if (!track) throw new MuxError('A video fragment belongs to an unknown track.');

    let at = tfhd.body + 8;
    const baseOffset = flags & 0x1 ? at : 0;
    if (flags & 0x1) at += 8;
    if (flags & 0x2) at += 4;
    let defaultDuration = track.trex?.duration || 0;
    if (flags & 0x8) { defaultDuration = v.getUint32(at); at += 4; }
    if (flags & 0x10) at += 4;
    const defaultFlags = flags & 0x20 ? v.getUint32(at) : track.trex?.flags || 0;

    let duration = 0;
    let firstFlags = null;
    for (const trun of children.filter((b) => b.type === 'trun')) {
      const trunFlags = v.getUint32(trun.body) & 0xffffff;
      const count = v.getUint32(trun.body + 4);
      let p = trun.body + 8 + (trunFlags & 0x1 ? 4 : 0);
      let first = trunFlags & 0x4 ? v.getUint32(p) : null;
      if (trunFlags & 0x4) p += 4;
      const stride = [0x100, 0x200, 0x400, 0x800].reduce((n, bit) => n + (trunFlags & bit ? 4 : 0), 0);
      if (p + stride * count > trun.end) throw new MuxError('A video fragment is cut off.');
      if (first === null && trunFlags & 0x400 && count) {
        first = v.getUint32(p + (trunFlags & 0x100 ? 4 : 0) + (trunFlags & 0x200 ? 4 : 0));
      }
      firstFlags ??= first ?? defaultFlags;
      if (trunFlags & 0x100) for (let i = 0; i < count; i++) duration += v.getUint32(p + i * stride);
      else duration += defaultDuration * count;
    }

    const tfdt = children.find((b) => b.type === 'tfdt');
    const wide = tfdt && moof[tfdt.body] === 1;
    return {
      track,
      idAt: tfhd.body + 4,
      baseOffsetAt: baseOffset,
      timeAt: tfdt ? tfdt.body + 4 : 0,
      wide,
      time: tfdt ? (wide ? v.getBigUint64(tfdt.body + 4) : BigInt(v.getUint32(tfdt.body + 4))) : null,
      duration,
      startsWithKeyframe: !((firstFlags || 0) & 0x10000)
    };
  });
  if (!trafs.length) throw new MuxError('A video fragment has no samples.');
  return { moof, trafs, sequenceAt: mfhd ? mfhd.body + 4 : 0 };
}

/** Units of a time scale to seconds without losing precision on 64-bit epoch-based times. */
export const toSeconds = (units, timescale) => Number((units * 1000000n) / BigInt(timescale)) / 1e6;

// ---- reading ------------------------------------------------------------------------------------

/** Bytes that arrive in pieces and are taken out in exact lengths, without joining what isn't needed. */
class ByteQueue {
  parts = [];
  length = 0;

  push(bytes) {
    if (bytes.length) { this.parts.push(bytes); this.length += bytes.length; }
  }

  peek(count) {
    if (this.parts.length && this.parts[0].length >= count) return this.parts[0].subarray(0, count);
    const out = [];
    let left = Math.min(count, this.length);
    for (const part of this.parts) {
      if (!left) break;
      out.push(part.subarray(0, left));
      left -= out[out.length - 1].length;
    }
    return concatBytes(out);
  }

  take(count) {
    const out = this.peek(count);
    let left = out.length;
    this.length -= left;
    while (left) {
      if (this.parts[0].length > left) { this.parts[0] = this.parts[0].subarray(left); break; }
      left -= this.parts.shift().length;
    }
    return out;
  }
}

/**
 * Splits a stream of byte chunks ({ data, group }) into headers and fragments. Chunk borders don't have
 * to match box borders. Yields { init, group } and { init, group, fragment, data }.
 */
export async function* readFragments(chunks) {
  const queue = new ByteQueue();
  let group = 0;
  let init = null;
  let pending = null; // moof waiting for its mdat
  let between = [];   // boxes that sit between the two and must stay there (offsets count them)

  for await (const chunk of chunks) {
    if (!queue.length) group = chunk.group || 0;
    queue.push(chunk.data);

    for (;;) {
      const head = headerAt(queue.peek(16), 0);
      if (!head) break;
      if (head.type === 'mdat' && !pending) {
        throw new MuxError(init ? 'The video has data outside its fragments.' : 'The video is not split into fragments.');
      }
      if (head.size === 0) throw new MuxError('The video has a fragment of unknown size.');
      if (queue.length < head.size) break;
      const box = queue.take(head.size);

      if (head.type === 'moov') {
        init = parseInit(box);
        if (!init.fragmented) throw new MuxError('The video is not split into fragments.');
        yield { init, group };
      } else if (head.type === 'moof') {
        if (!init) throw new MuxError('The video has no header.');
        pending = parseFragment(box, init);
        between = [];
      } else if (head.type === 'mdat') {
        yield { init, group, fragment: pending, data: concatBytes([...between, box]) };
        pending = null;
      } else if (pending) between.push(box);
      // ftyp, styp, sidx, emsg, free…: not needed, and sidx offsets would be wrong in the new file.
      group = chunk.group || 0;
    }
  }
  if (queue.length || pending) throw new MuxError('The video ends in the middle of a fragment.');
}

// ---- writing ------------------------------------------------------------------------------------

function rebuildTrak(track, id, movieScale) {
  const trak = track.trak.slice();
  const v = view(trak);
  const root = { body: headerAt(trak, 0).header, end: trak.length };
  const tkhd = need(trak, root, 'tkhd');
  v.setUint32(tkhd.body + (trak[tkhd.body] === 1 ? 20 : 12), id);

  // Edit lists count their length in the movie's time scale, which now comes from the first file.
  const edts = find(trak, root, 'edts');
  const elst = edts && find(trak, edts, 'elst');
  if (elst && movieScale !== 1) {
    const wide = trak[elst.body] === 1;
    const count = v.getUint32(elst.body + 4);
    for (let i = 0; i < count; i++) {
      const at = elst.body + 8 + i * (wide ? 20 : 12);
      if (wide) v.setBigUint64(at, BigInt(Math.round(Number(v.getBigUint64(at)) * movieScale)));
      else v.setUint32(at, Math.round(v.getUint32(at) * movieScale));
    }
  }
  return trak;
}

/** Writes one fragmented MP4 from fragments of several sources. sink: { write(bytes), patch(at, bytes) }. */
export class FragmentWriter {
  /** inits: one parsed header per source, in the order the tracks should appear. */
  constructor(sink, inits) {
    this.sink = sink;
    this.inits = inits;
    this.position = 0;
    this.sequence = 0;
    this.ids = inits.map(() => new Map());
    this.index = new Map(); // output track id → [{ time, offset, traf }]
    this.timescales = new Map();
    this.end = 0; // seconds
  }

  async #write(bytes) {
    await this.sink.write(bytes);
    this.position += bytes.length;
  }

  async writeHeader() {
    const scale = this.inits[0].movieTimescale;
    const traks = [];
    const trexes = [];
    let nextId = 1;
    this.inits.forEach((init, source) => {
      for (const track of init.tracks) {
        const id = nextId++;
        this.ids[source].set(track.id, id);
        this.index.set(id, []);
        this.timescales.set(id, track.timescale);
        traks.push(rebuildTrak(track, id, scale / init.movieTimescale));
        const trex = track.trex ? track.trex.bytes.slice() : makeBox('trex', u32(0, 0, 1, 0, 0, 0));
        view(trex).setUint32(12, id);
        trexes.push(trex);
      }
    });
    const mvhd = this.inits[0].mvhd.slice();
    view(mvhd).setUint32(mvhd.length - 4, nextId);

    const ascii = (s) => Uint8Array.from(s, (c) => c.charCodeAt(0));
    const ftyp = makeBox('ftyp', ascii('isom'), u32(0x200), ascii('isomiso5iso6mp41'));
    const beforeMvex = [mvhd, ...traks].reduce((n, b) => n + b.length, 0);
    // mehd: total length in movie time, filled in when it is known. Players show it as the duration.
    this.durationAt = ftyp.length + 8 + beforeMvex + 8 + 12;
    const moov = makeBox('moov', mvhd, ...traks, makeBox('mvex', makeBox('mehd', u32(0x01000000, 0, 0)), ...trexes));
    await this.#write(concatBytes([ftyp, moov]));
  }

  /** shift: seconds added to the fragment's own time. */
  async writeFragment(source, { fragment, data }, shift) {
    const moof = fragment.moof.slice();
    const v = view(moof);
    if (fragment.sequenceAt) v.setUint32(fragment.sequenceAt, ++this.sequence);

    fragment.trafs.forEach((traf, i) => {
      const id = this.ids[source].get(traf.track.id);
      const { timescale } = traf.track;
      v.setUint32(traf.idAt, id);
      // Absolute offsets pointed at this moof in the original file.
      if (traf.baseOffsetAt) v.setBigUint64(traf.baseOffsetAt, BigInt(this.position));
      if (traf.time === null) return;

      let time = traf.time + BigInt(Math.round(shift * timescale));
      if (time < 0n) time = 0n;
      if (traf.wide) v.setBigUint64(traf.timeAt, time);
      else if (time <= 0xffffffffn) v.setUint32(traf.timeAt, Number(time));
      else throw new MuxError('The video is too long to be joined into one file.');
      this.end = Math.max(this.end, toSeconds(time + BigInt(traf.duration), timescale));
      if (traf.startsWithKeyframe) this.index.get(id).push({ time, offset: this.position, traf: i + 1 });
    });
    await this.#write(moof);
    await this.#write(data);
  }

  /** Adds the fragment index players use to seek, and the total duration. */
  async finish() {
    const tables = [...this.index].filter(([, entries]) => entries.length).map(([id, entries]) => {
      const rows = new Uint8Array(entries.length * 19);
      const v = view(rows);
      entries.forEach((e, i) => {
        v.setBigUint64(i * 19, e.time);
        v.setBigUint64(i * 19 + 8, BigInt(e.offset));
        rows[i * 19 + 16] = e.traf;
        rows[i * 19 + 17] = 1; // trun
        rows[i * 19 + 18] = 1; // sample
      });
      return makeBox('tfra', u32(0x01000000, id, 0, entries.length), rows);
    });
    const size = 8 + tables.reduce((n, t) => n + t.length, 0) + 16;
    await this.#write(makeBox('mfra', ...tables, makeBox('mfro', u32(0, size))));

    const total = new Uint8Array(8);
    view(total).setBigUint64(0, BigInt(Math.round(this.end * this.inits[0].movieTimescale)));
    await this.sink.patch(this.durationAt, total);
  }
}

/**
 * Joins fMP4 streams into one file, or into numbered files where the format changes halfway (a stream
 * with ads in another resolution, for example).
 *
 * tracks: [{ chunks, ptoOf(group) }]; ptoOf gives the presentation time offset in seconds.
 * openFile(): resolves to a sink with write, patch and close.
 */
export async function joinFragments(tracks, openFile) {
  const states = tracks.map((t, index) => ({
    index, ptoOf: t.ptoOf || (() => 0), events: readFragments(t.chunks)[Symbol.asyncIterator](), init: null, current: null, time: 0, end: 0
  }));

  async function advance(state) {
    for (;;) {
      const { value, done } = await state.events.next();
      if (done) { state.current = null; return; }
      state.init = value.init;
      if (!value.fragment) continue;
      const traf = value.fragment.trafs[0];
      state.time = traf.time === null ? state.end : toSeconds(traf.time, traf.track.timescale) - state.ptoOf(value.group);
      state.end = state.time + traf.duration / traf.track.timescale;
      state.current = value;
      return;
    }
  }

  let sink = null;
  let writer = null;
  let group = -1;
  let shift = 0;
  let files = 0;
  const finish = async () => { if (writer) { await writer.finish(); await sink.close(); } };

  try {
    await Promise.all(states.map(advance));
    for (;;) {
      const active = states.filter((s) => s.current);
      if (!active.length) break;
      const lowest = Math.min(...active.map((s) => s.current.group));
      const members = active.filter((s) => s.current.group === lowest);
      const start = Math.min(...members.map((s) => s.time));
      // Clocks may restart at a discontinuity or a new period: continue where the last one ended.
      if (lowest !== group) {
        group = lowest;
        shift = (writer ? writer.end : 0) - start;
      }
      const next = members.reduce((a, b) => (b.time < a.time ? b : a));
      if (!writer || writer.inits[next.index]?.signature !== next.current.init.signature) {
        if (states.some((s) => !s.init)) throw new MuxError('One of the tracks is empty.');
        await finish();
        sink = await openFile();
        writer = new FragmentWriter(sink, states.map((s) => (s.current || s).init));
        await writer.writeHeader();
        shift = -start;
        files++;
      }
      await writer.writeFragment(next.index, next.current, shift);
      await advance(next);
    }
    if (!writer) throw new MuxError('The video is empty.');
    await finish();
    return files;
  } finally {
    await Promise.allSettled(states.map((s) => s.events.return()));
  }
}

/**
 * Looks at the first bytes of an MP4: 'fragmented', 'progressive' (an ordinary MP4 file) or 'more'
 * when the answer isn't in there yet.
 */
export function probeMp4(bytes) {
  let at = 0;
  for (;;) {
    const head = headerAt(bytes, at);
    if (!head) return 'more';
    if (head.type === 'mdat') return 'progressive';
    if (head.type === 'moof') throw new MuxError('The video has no header.');
    if (head.type === 'moov') {
      if (at + head.size > bytes.length) return 'more';
      return parseInit(bytes.subarray(at, at + head.size)).fragmented ? 'fragmented' : 'progressive';
    }
    if (!head.size) return 'progressive';
    at += head.size;
  }
}

