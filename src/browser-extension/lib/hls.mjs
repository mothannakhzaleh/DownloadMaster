// HLS playlist parser (RFC 8216). Pure: text in, plain objects out.
import { resolveUrl } from './url.mjs';

export function parseAttributes(text) {
  const attributes = {};
  for (const [, name, value] of text.matchAll(/(?<![A-Z0-9-])([A-Z0-9-]+)\s*=\s*("[^"]*"|[^,]*)/g)) {
    attributes[name] = value.startsWith('"') ? value.slice(1, -1) : value.trim();
  }
  return attributes;
}

/** "length@offset"; without an offset the range continues where the previous one ended. */
function parseByteRange(text, continueAt) {
  const match = /^(\d+)(?:@(\d+))?$/.exec((text || '').trim());
  if (!match) throw new Error('The playlist has an invalid byte range.');
  return { offset: match[2] !== undefined ? Number(match[2]) : continueAt, length: Number(match[1]) };
}

export function parseIv(text) {
  const hex = /^0x([0-9a-f]{1,32})$/i.exec((text || '').trim())?.[1].padStart(32, '0');
  if (!hex) throw new Error('The playlist has an invalid encryption IV.');
  return Uint8Array.from({ length: 16 }, (_, i) => parseInt(hex.slice(i * 2, i * 2 + 2), 16));
}

/** Default IV: the media sequence number as a 128-bit big-endian integer. */
export function sequenceIv(sequence) {
  const iv = new Uint8Array(16);
  new DataView(iv.buffer).setBigUint64(8, BigInt(sequence));
  return iv;
}

/** Name of the DRM system a KEY / SESSION-KEY tag asks for, or '' for clear and plain AES-128. */
function drmOf(attributes) {
  const method = attributes.METHOD || 'NONE';
  if (method === 'NONE') return '';
  const format = (attributes.KEYFORMAT || 'identity').toLowerCase();
  const uri = (attributes.URI || '').toLowerCase();
  if (format.includes('edef8ba9')) return 'Widevine';
  if (format.includes('playready')) return 'PlayReady';
  if (format.includes('apple') || uri.startsWith('skd:')) return 'FairPlay';
  if (method !== 'AES-128') return method;
  return format === 'identity' ? '' : format;
}

const isAudioOnly = (codecs) => !!codecs && codecs.split(',').every((c) => /^\s*(mp4a|ac-3|ec-3|ac-4|opus|flac|alac)/i.test(c));

function parseMaster(lines, baseUrl) {
  const playlist = { kind: 'master', variants: [], audio: [], drm: '' };
  let pending = null;

  for (const line of lines) {
    if (line.startsWith('#EXT-X-STREAM-INF:')) {
      const a = parseAttributes(line.slice(18));
      const [width, height] = (a.RESOLUTION || '').split('x').map((n) => Number(n) || 0);
      pending = {
        bandwidth: Number(a.BANDWIDTH) || 0,
        averageBandwidth: Number(a['AVERAGE-BANDWIDTH']) || 0,
        width: width || 0,
        height: height || 0,
        frameRate: Number(a['FRAME-RATE']) || 0,
        codecs: a.CODECS || '',
        audioGroup: a.AUDIO || '',
        audioOnly: !a.RESOLUTION && isAudioOnly(a.CODECS)
      };
    } else if (line.startsWith('#EXT-X-MEDIA:')) {
      const a = parseAttributes(line.slice(13));
      if (a.TYPE === 'AUDIO') {
        playlist.audio.push({
          group: a['GROUP-ID'] || '',
          name: a.NAME || a.LANGUAGE || 'Audio',
          language: a.LANGUAGE || '',
          isDefault: a.DEFAULT === 'YES',
          url: a.URI ? resolveUrl(a.URI, baseUrl) : null // no URI: this audio is inside the variant itself
        });
      }
    } else if (line.startsWith('#EXT-X-SESSION-KEY:')) {
      playlist.drm ||= drmOf(parseAttributes(line.slice(19)));
    } else if (!line.startsWith('#') && pending) {
      playlist.variants.push({ ...pending, url: resolveUrl(line, baseUrl) });
      pending = null;
    }
  }
  return playlist;
}

function parseMedia(lines, baseUrl) {
  const playlist = {
    kind: 'media', segments: [], drm: '', duration: 0, targetDuration: 0, mediaSequence: 0, ended: false
  };
  let duration = 0;
  let range = null;
  let key = null;
  let map = null;
  let group = 0; // bumped at every discontinuity
  let gap = false;
  let lastEnd = { url: '', end: 0 };

  for (const line of lines) {
    if (line.startsWith('#EXTINF:')) duration = Number.parseFloat(line.slice(8)) || 0;
    else if (line.startsWith('#EXT-X-TARGETDURATION:')) playlist.targetDuration = Number(line.slice(22)) || 0;
    else if (line.startsWith('#EXT-X-MEDIA-SEQUENCE:')) playlist.mediaSequence = Number.parseInt(line.slice(22), 10) || 0;
    else if (line === '#EXT-X-ENDLIST') playlist.ended = true;
    else if (line === '#EXT-X-I-FRAMES-ONLY') throw new Error('This playlist only has preview images.');
    else if (line === '#EXT-X-GAP') gap = true;
    else if (line === '#EXT-X-DISCONTINUITY') { if (playlist.segments.length) group++; }
    else if (line.startsWith('#EXT-X-BYTERANGE:')) range = line.slice(17);
    else if (line.startsWith('#EXT-X-KEY:')) {
      const a = parseAttributes(line.slice(11));
      playlist.drm ||= drmOf(a);
      if (a.METHOD === 'AES-128' && !drmOf(a)) {
        if (!a.URI) throw new Error('The playlist has an encryption key without an address.');
        key = {
          url: a.URI.startsWith('data:') ? a.URI : resolveUrl(a.URI, baseUrl),
          iv: a.IV ? parseIv(a.IV) : null
        };
      } else key = null;
    } else if (line.startsWith('#EXT-X-MAP:')) {
      const a = parseAttributes(line.slice(11));
      if (!a.URI) throw new Error('The playlist has a header segment without an address.');
      map = {
        url: resolveUrl(a.URI, baseUrl),
        range: a.BYTERANGE ? parseByteRange(a.BYTERANGE, 0) : null,
        key,
        iv: key && (key.iv || sequenceIv(playlist.mediaSequence + playlist.segments.length))
      };
    } else if (!line.startsWith('#')) {
      const url = resolveUrl(line, baseUrl);
      const bytes = range === null ? null : parseByteRange(range, lastEnd.url === url ? lastEnd.end : 0);
      if (bytes) lastEnd = { url, end: bytes.offset + bytes.length };
      const sequence = playlist.mediaSequence + playlist.segments.length;
      playlist.segments.push({
        url, duration, range: bytes, key, iv: key && (key.iv || sequenceIv(sequence)), map, group, sequence, gap
      });
      playlist.duration += duration;
      duration = 0;
      range = null;
      gap = false;
    }
  }
  return playlist;
}

/** Parses a playlist. baseUrl is the final address after redirects. */
export function parseHls(text, baseUrl) {
  const lines = String(text).replace(/^\uFEFF/, '').split(/\r\n|\n|\r/).map((l) => l.trim()).filter(Boolean);
  if (!lines[0]?.startsWith('#EXTM3U')) throw new Error('This address did not return an HLS playlist.');
  return lines.some((l) => l.startsWith('#EXT-X-STREAM-INF:')) ? parseMaster(lines, baseUrl) : parseMedia(lines, baseUrl);
}

/** The requests that make up a media playlist, in file order: header segments (EXT-X-MAP) included. */
export function hlsItems(playlist) {
  const items = [];
  let map = null;
  let group = -1;
  for (const segment of playlist.segments) {
    if (segment.gap) continue;
    if (segment.map && (segment.map !== map || segment.group !== group)) {
      items.push({ ...segment.map, duration: 0, group: segment.group, init: true });
    }
    map = segment.map;
    group = segment.group;
    items.push({
      url: segment.url, range: segment.range, key: segment.key, iv: segment.iv,
      duration: segment.duration, group: segment.group
    });
  }
  return items;
}
