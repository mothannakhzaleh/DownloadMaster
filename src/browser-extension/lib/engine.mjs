// Runs a plan: decides what the pieces are (from their first bytes), then joins or concatenates them.
import { MuxError } from './errors.mjs';
import { concatBytes, joinFragments, probeMp4 } from './mp4.mjs';

const MP4_BOXES = new Set(['ftyp', 'styp', 'moov', 'moof', 'sidx', 'free', 'skip', 'emsg', 'prft', 'mdat', 'wide']);

/** Container of a stream from its first bytes: mp4, ts, aac, mp3, ac3, webm. */
export function sniffFormat(bytes) {
  let at = 0;
  // Packed audio starts with an ID3 tag that carries its timestamp.
  while (bytes[at] === 0x49 && bytes[at + 1] === 0x44 && bytes[at + 2] === 0x33 && at + 10 < bytes.length) {
    at += 10 + ((bytes[at + 6] << 21) | (bytes[at + 7] << 14) | (bytes[at + 8] << 7) | bytes[at + 9]);
  }
  const b = bytes.subarray(at, at + 512);
  if (b[0] === 0x47 && (b.length <= 188 || b[188] === 0x47)) return 'ts';
  if (MP4_BOXES.has(String.fromCharCode(...b.subarray(4, 8)))) return 'mp4';
  if (b[0] === 0x1a && b[1] === 0x45 && b[2] === 0xdf && b[3] === 0xa3) return 'webm';
  if (b[0] === 0xff && (b[1] & 0xf6) === 0xf0) return 'aac';
  if (b[0] === 0xff && (b[1] & 0xe0) === 0xe0) return 'mp3';
  if (b[0] === 0x0b && b[1] === 0x77) return 'ac3';
  const text = new TextDecoder().decode(b).trimStart().toLowerCase();
  if (text.startsWith('<!doctype') || text.startsWith('<html')) throw new Error('The site returned a web page instead of video.');
  if (text.startsWith('webvtt')) throw new Error('This stream only has subtitles.');
  throw new Error('This stream uses a format the extension does not know.');
}

/** Reads just enough of a track to know what it is; the pieces read are handed out again. */
async function openTrack(track, transfer) {
  const source = transfer.chunks(track.items)[Symbol.asyncIterator]();
  const head = [];
  let format = '';
  for (;;) {
    const { value, done } = await source.next();
    if (done) break;
    if (!value.data.length) continue;
    head.push(value);
    const prefix = concatBytes(head.map((c) => c.data));
    if (prefix.length < 16) continue;
    format = sniffFormat(prefix);
    if (format !== 'mp4') break;
    const kind = probeMp4(prefix);
    if (kind === 'more') continue;
    if (kind === 'fragmented') format = 'fmp4';
    break;
  }
  if (!head.length) throw new Error('The stream is empty.');
  async function* chunks() {
    try {
      while (head.length) yield head.shift();
      for (;;) {
        const { value, done } = await source.next();
        if (done) return;
        yield value;
      }
    } finally {
      await source.return();
    }
  }
  return { ...track, format, chunks: chunks(), close: () => source.return() };
}

function extensionFor(track) {
  if (track.format === 'fmp4' || track.format === 'mp4') return track.kind === 'audio' ? 'm4a' : 'mp4';
  return track.format || 'bin';
}

/**
 * plan: from lib/plan.mjs. openFile({ extension, label }) resolves to a sink { write, patch, close }.
 * Returns { notes: [text for the user] }.
 */
export async function runPlan(plan, transfer, openFile) {
  const notes = [];
  const labelOf = (kind) => (plan.tracks.length > 1 ? kind : '');

  async function saveSeparately(tracks) {
    for (const track of tracks) {
      const sink = await openFile({ extension: extensionFor(track), label: labelOf(track.kind) });
      for await (const { data } of track.chunks) await sink.write(data);
      await sink.close();
    }
  }

  let tracks = await Promise.all(plan.tracks.map((t) => openTrack(t, transfer)));
  if (tracks.every((t) => t.format === 'fmp4')) {
    const created = [];
    try {
      const extension = tracks.some((t) => t.kind === 'video') ? 'mp4' : 'm4a';
      const files = await joinFragments(tracks, async () => {
        const sink = await openFile({ extension, label: created.length ? `part ${created.length + 1}` : '' });
        created.push(sink);
        return sink;
      });
      if (files > 1) notes.push(`The stream changes format halfway, so it was saved as ${files} files.`);
      return { notes };
    } catch (error) {
      if (!(error instanceof MuxError)) throw error;
      await Promise.allSettled(created.map((s) => s.discard()));
      notes.push(`${error.message} It was saved without rebuilding the file${tracks.length > 1 ? 's: video and audio are separate' : ''}.`);
      await Promise.allSettled(tracks.map((t) => t.close()));
      transfer.restart?.();
      tracks = await Promise.all(plan.tracks.map((t) => openTrack(t, transfer)));
    }
  } else if (tracks.length > 1) {
    notes.push('Video and audio of this stream can\'t be joined in the browser, so they were saved as two files. '
      + 'The DownloadMaster app saves them as one.');
  }
  await saveSeparately(tracks);
  return { notes };
}
