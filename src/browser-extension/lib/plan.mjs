// From a manifest to the choices shown to the user, and from a choice to the list of requests.
import { DrmError, LiveError } from './errors.mjs';
import { parseHls, hlsItems } from './hls.mjs';
import { parseDash } from './dash.mjs';
import { checkReach } from './url.mjs';

const CODEC_NAMES = [
  [/avc[13]/i, 'H.264'], [/hvc1|hev1/i, 'H.265'], [/dvh/i, 'Dolby Vision'], [/av01/i, 'AV1'], [/vp0?9/i, 'VP9'], [/vp0?8/i, 'VP8']
];
const codecName = (codecs) => CODEC_NAMES.find(([re]) => re.test(codecs || ''))?.[1] || '';
const codecRank = (codecs) => (/avc[13]/i.test(codecs || '') || !codecs ? 0 : 1);

function videoLabel(v) {
  const size = v.height ? `${v.height}p${v.frameRate > 31 ? Math.round(v.frameRate) : ''}` : 'Video';
  const rate = v.bandwidth ? `${(v.bandwidth / 1e6).toFixed(v.bandwidth < 1e6 ? 2 : 1)} Mbit/s` : '';
  return [size, codecName(v.codecs), rate].filter(Boolean).join(' · ');
}

function audioLabel(a) {
  const rate = a.bandwidth ? `${Math.round(a.bandwidth / 1000)} kbit/s` : '';
  return [a.label || a.name || a.language || 'Audio', a.label || a.name ? a.language : '', rate].filter(Boolean).join(' · ');
}

const bestFirst = (a, b) => (b.height - a.height) || (codecRank(a.codecs) - codecRank(b.codecs)) || (b.bandwidth - a.bandwidth);

function checkMedia(playlist) {
  if (playlist.drm) throw new DrmError(playlist.drm);
  if (!playlist.ended) throw new LiveError();
  if (!playlist.segments.length) throw new Error('The playlist is empty.');
  return playlist;
}

/**
 * Loads a manifest. fetchText(url) resolves to { text, url } with the final address.
 * Returns { videos: [{ id, label, height, … }], audiosFor(videoId), select(videoId, audioId) }.
 */
export async function loadManifest(url, fetchText) {
  const { text, url: finalUrl } = await fetchText(url);
  checkReach(finalUrl, url);
  if (/^\uFEFF?\s*#EXTM3U/.test(text)) return hlsManifest(parseHls(text.trimStart(), finalUrl), finalUrl, fetchText);
  if (/<(?:\w+:)?MPD[\s>]/.test(text.slice(0, 4096))) return dashManifest(parseDash(text, finalUrl), finalUrl);
  if (/<html|<!doctype html/i.test(text.slice(0, 1024))) throw new Error('The site returned a web page instead of the stream.');
  throw new Error('This address is not an HLS or DASH stream.');
}

// ---- HLS ----------------------------------------------------------------------------------------

function hlsManifest(playlist, finalUrl, fetchText) {
  if (playlist.drm) throw new DrmError(playlist.drm);
  const loaded = new Map();
  const load = (url) => {
    if (!loaded.has(url)) {
      const loading = Promise.resolve().then(() => fetchText(checkReach(url, finalUrl))).then(({ text, url: at }) => {
        checkReach(at, finalUrl);
        const media = parseHls(text, at);
        if (media.kind !== 'media') throw new Error('The playlist points to another list of qualities.');
        return checkMedia(media);
      });
      loading.catch(() => loaded.delete(url)); // let the user try again
      loaded.set(url, loading);
    }
    return loaded.get(url);
  };
  const trackOf = (kind, media) => ({ kind, items: hlsItems(media), duration: media.duration, ptoOf: () => 0 });

  if (playlist.kind === 'media') {
    checkMedia(playlist);
    return {
      type: 'hls',
      videos: [{ id: '0', label: 'Original quality', height: 0, bandwidth: 0 }],
      audiosFor: () => [],
      select: async () => plan([trackOf('video', playlist)], 0, finalUrl)
    };
  }
  if (!playlist.variants.length) throw new Error('The playlist lists no video.');

  const seen = new Set();
  const videos = playlist.variants
    .filter((v) => !seen.has(v.url + v.audioGroup) && seen.add(v.url + v.audioGroup))
    .sort((a, b) => a.audioOnly - b.audioOnly || bestFirst(a, b))
    .map((v, i) => ({ ...v, id: String(i), label: v.audioOnly ? `Audio only · ${Math.round(v.bandwidth / 1000)} kbit/s` : videoLabel(v) }));
  const audiosFor = (id) => {
    const { audioGroup } = videos[Number(id)];
    if (!audioGroup) return [];
    return playlist.audio.filter((a) => a.group === audioGroup)
      .sort((a, b) => b.isDefault - a.isDefault)
      .map((a, i) => ({ ...a, id: String(i), label: audioLabel(a) }));
  };

  return {
    type: 'hls',
    videos,
    audiosFor,
    async select(videoId, audioId = '0') {
      const video = videos[Number(videoId)];
      const audio = audiosFor(videoId)[Number(audioId)];
      const separate = audio?.url && audio.url !== video.url ? audio.url : null;
      const [videoList, audioList] = await Promise.all([load(video.url), separate ? load(separate) : null]);
      const tracks = [trackOf(video.audioOnly ? 'audio' : 'video', videoList)];
      if (audioList) {
        tracks.push(trackOf('audio', audioList));
        // Discontinuities must line up to be used for timing; when they don't, trust the timestamps.
        const groups = (t) => new Set(t.items.map((i) => i.group)).size;
        if (groups(tracks[0]) !== groups(tracks[1])) for (const t of tracks) for (const i of t.items) i.group = 0;
      }
      return plan(tracks, video.averageBandwidth || video.bandwidth, finalUrl);
    }
  };
}

// ---- DASH ---------------------------------------------------------------------------------------

function dashManifest(manifest, finalUrl) {
  if (manifest.live) throw new LiveError();
  if (manifest.drm) throw new DrmError(manifest.drm);

  // The longest period is the main content; the choice is matched to the closest quality in the others.
  const main = manifest.periods.reduce((a, b) => (b.duration > a.duration ? b : a));
  const inMain = (kind) => main.representations.filter((r) => r.kind === kind);
  const container = (r) => (r?.mimeType || '').split('/')[1] || '';
  const videos = inMain('video').sort(bestFirst).map((r, i) => ({
    ...r, id: String(i), label: videoLabel(r) + (container(r) === 'webm' ? ' · WebM' : '')
  }));
  const audios = inMain('audio').sort((a, b) => b.bandwidth - a.bandwidth);
  // Prefer an equally sharp version that can be joined with the audio into one file.
  videos.sort((a, b) => (b.height - a.height)
    || audios.some((x) => container(x) === container(b)) - audios.some((x) => container(x) === container(a)));
  if (audios.length) videos.push({ id: 'audio', label: 'Audio only', height: 0, bandwidth: 0, audioOnly: true });

  const audiosFor = (id) => {
    const video = videos.find((v) => v.id === id);
    return audios.map((a, i) => ({ ...a, id: String(i), label: audioLabel(a) }))
      .sort((a, b) => (container(b) === container(video)) - (container(a) === container(video)));
  };

  const closest = (period, wanted) => period.representations
    .filter((r) => r.kind === wanted.kind)
    .map((r) => ({
      r,
      score: (container(r) === container(wanted) ? 0 : 1e12) + (r.codecs.slice(0, 4) === wanted.codecs.slice(0, 4) ? 0 : 1e11)
        + (r.language === wanted.language ? 0 : 1e10) + Math.abs(r.height - wanted.height) * 1e6 + Math.abs(r.bandwidth - wanted.bandwidth) / 1e3
    }))
    .sort((a, b) => a.score - b.score)[0]?.r;

  function trackFor(wanted) {
    const parts = manifest.periods.map((p) => closest(p, wanted));
    return {
      kind: wanted.kind,
      duration: manifest.duration,
      items: parts.flatMap((r, group) => (r ? r.items.map((item) => ({ ...item, group })) : [])),
      ptoOf: (group) => parts[group]?.ptoSeconds || 0
    };
  }

  return {
    type: 'dash',
    videos,
    audiosFor,
    async select(videoId, audioId) {
      const video = videos.find((v) => v.id === videoId);
      const choices = audiosFor(videoId);
      const audio = choices.find((a) => a.id === audioId) || choices[0];
      const wanted = [video.audioOnly ? null : video, audio].filter(Boolean);
      return plan(wanted.map(trackFor), wanted.reduce((n, r) => n + r.bandwidth, 0), finalUrl);
    }
  };
}

function plan(tracks, bandwidth, from) {
  for (const { items } of tracks) {
    for (const item of items) {
      checkReach(item.url, from);
      if (item.key) checkReach(item.key.url, from);
    }
  }
  const duration = Math.max(...tracks.map((t) => t.duration));
  return {
    tracks,
    duration,
    parts: tracks.reduce((n, t) => n + t.items.length, 0),
    estimatedBytes: Math.round((bandwidth * duration) / 8)
  };
}
