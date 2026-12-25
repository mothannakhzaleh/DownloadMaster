// DASH manifest (MPD) parser for on-demand presentations. Pure: text in, plain objects out.
import { parseXml, childOf, childrenOf } from './xml.mjs';
import { resolveUrl } from './url.mjs';

const MAX_SEGMENTS = 100000; // a broken manifest must not make us build an endless list

const MAX_REPRESENTATIONS = 2000;
const MAX_PADDING = 20;

const DRM_SYSTEMS = {
  'edef8ba9-79d6-4ace-a3c8-27dcd51d21ed': 'Widevine',
  '9a04f079-9840-4286-ab92-e65be0885f95': 'PlayReady',
  '94ce86fb-07ff-4f43-adb8-93d2fa968ca2': 'FairPlay'
};

/** xs:duration ("PT1H2M3.5S") in seconds; NaN when missing or invalid. */
export function parseDuration(text) {
  const m = /^P(?:(\d+)Y)?(?:(\d+)M)?(?:(\d+)D)?(?:T(?:(\d+)H)?(?:(\d+)M)?(?:([\d.]+)S)?)?$/.exec(text || '');
  if (!m) return NaN;
  const [, y = 0, mo = 0, d = 0, h = 0, min = 0, s = 0] = m;
  return ((Number(y) * 365 + Number(mo) * 30 + Number(d)) * 24 + Number(h)) * 3600 + Number(min) * 60 + Number(s);
}

/** Fills $RepresentationID$, $Bandwidth$, $Number%05d$, $Time$ and $$. */
export function fillTemplate(template, values) {
  return template.replace(/\$(?:(RepresentationID|Bandwidth|Number|Time)(?:%0(\d+)d)?)?\$/g, (all, name, width) => {
    if (!name) return '$';
    if (values[name] === undefined) return all;
    return String(values[name]).padStart(Math.min(Number(width || 0), MAX_PADDING), '0');
  });
}

const parseRange = (text) => {
  const m = /^(\d+)-(\d+)$/.exec(text || '');
  return m ? { offset: Number(m[1]), length: Number(m[2]) - Number(m[1]) + 1 } : null;
};

/** SegmentTemplate/SegmentList/SegmentBase inherit attributes and children from the levels above. */
function inherited(levels, name) {
  const found = levels.map((l) => childOf(l, name)).filter(Boolean);
  if (!found.length) return null;
  const merged = { name, attrs: {}, children: [] };
  for (const element of found) {
    Object.assign(merged.attrs, element.attrs);
    const names = new Set(element.children.map((c) => c.name));
    merged.children = merged.children.filter((c) => !names.has(c.name)).concat(element.children);
  }
  return merged;
}

/** SegmentTimeline as [{ time, duration }] in timescale units. */
function expandTimeline(timeline, periodEnd) {
  const entries = childrenOf(timeline, 'S');
  const out = [];
  let time = 0;
  entries.forEach((s, i) => {
    if (s.attrs.t !== undefined) time = Number(s.attrs.t);
    const duration = Number(s.attrs.d);
    if (!(duration > 0)) throw new Error('The manifest has an invalid segment duration.');
    let repeat = Number(s.attrs.r || 0);
    if (repeat < 0) { // until the next S@t, or the end of the period
      const end = entries[i + 1]?.attrs.t !== undefined ? Number(entries[i + 1].attrs.t) : periodEnd;
      if (!Number.isFinite(end)) throw new Error('The manifest does not say where the video ends.');
      repeat = Math.max(0, Math.ceil((end - time) / duration - 1e-6) - 1);
    }
    if (out.length + repeat > MAX_SEGMENTS) throw new Error('The manifest lists too many segments.');
    for (let n = 0; n <= repeat; n++) {
      out.push({ time, duration });
      time += duration;
    }
  });
  return out;
}

function expandNumbers(attrs, timescale, periodDuration) {
  const duration = Number(attrs.duration);
  const start = Number(attrs.startNumber ?? 1);
  let count = duration > 0 ? Math.ceil((periodDuration * timescale) / duration - 1e-6) : NaN;
  if (attrs.endNumber !== undefined) count = Number(attrs.endNumber) - start + 1;
  if (!Number.isFinite(count) || count < 0) throw new Error('The manifest does not say how many segments there are.');
  if (count > MAX_SEGMENTS) throw new Error('The manifest lists too many segments.');
  return Array.from({ length: count }, (_, i) => ({ time: i * duration, duration }));
}

function ptoSecondsOf(levels) {
  const { attrs = {} } = inherited(levels, 'SegmentTemplate') || inherited(levels, 'SegmentList') || inherited(levels, 'SegmentBase') || {};
  return Number(attrs.presentationTimeOffset || 0) / (Number(attrs.timescale) || 1);
}

/** The requests for one Representation, in file order. */
function itemsOf(levels, baseUrl, representation, periodDuration) {
  const template = inherited(levels, 'SegmentTemplate');
  const list = inherited(levels, 'SegmentList');
  const base = inherited(levels, 'SegmentBase');
  const info = template || list || base;
  const attrs = info?.attrs || {};
  const timescale = Number(attrs.timescale) || 1;
  const periodEnd = Number(attrs.presentationTimeOffset || 0) + periodDuration * timescale;
  const timeline = childOf(info, 'SegmentTimeline');
  const initElement = childOf(info, 'Initialization');
  const items = [];

  if (template) {
    if (!attrs.media) throw new Error('The manifest has no segment addresses.');
    const values = { RepresentationID: representation.id, Bandwidth: representation.bandwidth };
    const init = attrs.initialization ? fillTemplate(attrs.initialization, values) : initElement?.attrs.sourceURL;
    if (init) items.push({ url: resolveUrl(init, baseUrl), range: parseRange(initElement?.attrs.range), duration: 0, init: true });
    const start = Number(attrs.startNumber ?? 1);
    const segments = timeline ? expandTimeline(timeline, periodEnd) : expandNumbers(attrs, timescale, periodDuration);
    segments.forEach((s, i) => items.push({
      url: resolveUrl(fillTemplate(attrs.media, { ...values, Number: start + i, Time: s.time }), baseUrl),
      range: null,
      duration: s.duration / timescale
    }));
  } else if (list) {
    if (initElement) {
      items.push({
        url: initElement.attrs.sourceURL ? resolveUrl(initElement.attrs.sourceURL, baseUrl) : baseUrl,
        range: parseRange(initElement.attrs.range), duration: 0, init: true
      });
    }
    const times = timeline ? expandTimeline(timeline, periodEnd) : [];
    childrenOf(list, 'SegmentURL').forEach((s, i) => items.push({
      url: s.attrs.media ? resolveUrl(s.attrs.media, baseUrl) : baseUrl,
      range: parseRange(s.attrs.mediaRange),
      duration: (times[i]?.duration ?? Number(attrs.duration || 0)) / timescale
    }));
  } else {
    // SegmentBase or a bare BaseURL: one file that already starts with its own header.
    items.push({ url: baseUrl, range: null, duration: periodDuration || 0, whole: true });
  }
  return items;
}

function drmOf(elements) {
  const protections = elements.flatMap((e) => childrenOf(e, 'ContentProtection'));
  if (!protections.length) return '';
  for (const p of protections) {
    const system = DRM_SYSTEMS[(p.attrs.schemeIdUri || '').toLowerCase().replace('urn:uuid:', '')];
    if (system) return system;
  }
  return 'encrypted content';
}

function kindOf(adaptation, attrs) {
  const declared = adaptation.attrs.contentType || (attrs.mimeType || '').split('/')[0];
  if (declared === 'video' || declared === 'audio') return declared;
  if (declared && declared !== 'application') return declared; // text, image
  if (/^(avc|hvc|hev|vp0?[89]|av01|dvh)/i.test(attrs.codecs || '')) return 'video';
  if (/^(mp4a|ac-3|ec-3|opus|flac)/i.test(attrs.codecs || '')) return 'audio';
  return declared || '';
}

const isTrickMode = (adaptation) => adaptation.children.some((c) =>
  /^(Essential|Supplemental)Property$/.test(c.name) && /trickmode/i.test(c.attrs.schemeIdUri || ''));

/** baseUrl is the final manifest address after redirects. */
export function parseDash(text, baseUrl) {
  const mpd = parseXml(String(text).replace(/^\uFEFF/, ''));
  if (mpd.name !== 'MPD') throw new Error('This address did not return a DASH manifest.');

  const manifest = { kind: 'dash', live: mpd.attrs.type === 'dynamic', drm: '', duration: 0, periods: [] };
  if (manifest.live) return manifest;

  const baseOf = (element, base) => {
    const own = childOf(element, 'BaseURL')?.text.trim();
    return own ? resolveUrl(own, base) : base;
  };
  const total = parseDuration(mpd.attrs.mediaPresentationDuration);
  const root = baseOf(mpd, baseUrl);
  const periods = childrenOf(mpd, 'Period');
  let clock = 0;
  let count = 0;

  periods.forEach((period, index) => {
    if (Object.keys(period.attrs).some((k) => k.endsWith(':href')) && !childOf(period, 'AdaptationSet')) {
      throw new Error('This manifest loads parts from another file, which is not supported.');
    }
    const start = Number.isNaN(parseDuration(period.attrs.start)) ? clock : parseDuration(period.attrs.start);
    let duration = parseDuration(period.attrs.duration);
    if (Number.isNaN(duration)) {
      const next = parseDuration(periods[index + 1]?.attrs.start);
      duration = (Number.isNaN(next) ? total : next) - start;
    }
    clock = start + (duration || 0);

    const representations = [];
    for (const adaptation of childrenOf(period, 'AdaptationSet')) {
      if (isTrickMode(adaptation)) continue;
      for (const element of childrenOf(adaptation, 'Representation')) {
        const attrs = { ...adaptation.attrs, ...element.attrs };
        const kind = kindOf(adaptation, attrs);
        if (kind !== 'video' && kind !== 'audio') continue;
        manifest.drm ||= drmOf([period, adaptation, element]);
        const representation = {
          kind,
          id: element.attrs.id || '',
          bandwidth: Number(attrs.bandwidth) || 0,
          width: Number(attrs.width) || 0,
          height: Number(attrs.height) || 0,
          codecs: attrs.codecs || '',
          mimeType: attrs.mimeType || '',
          language: adaptation.attrs.lang || '',
          label: childOf(adaptation, 'Label')?.text.trim() || adaptation.attrs.label || ''
        };
        const base = baseOf(element, baseOf(adaptation, baseOf(period, root)));
        const levels = [period, adaptation, element];
        representation.ptoSeconds = ptoSecondsOf(levels);
        // Only the chosen quality needs its list of segments, which can be long. Not enumerable, so
        // copying a representation does not build the list either.
        let items;
        Object.defineProperty(representation, 'items', { get: () => (items ??= itemsOf(levels, base, representation, duration)) });
        if (++count > MAX_REPRESENTATIONS) throw new Error('The manifest lists too many versions of the video.');
        representations.push(representation);
      }
    }
    if (representations.length) manifest.periods.push({ start, duration: duration || 0, representations });
  });

  manifest.duration = manifest.periods.reduce((sum, p) => sum + p.duration, 0);
  if (!manifest.periods.length) throw new Error('The manifest has no video or audio.');
  return manifest;
}
