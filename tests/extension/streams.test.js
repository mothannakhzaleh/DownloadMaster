// Pure parts of the browser-mode downloader: playlist and manifest parsing, IVs and decryption, MP4 boxes,
// the transfer's ordering and retries, file names, and the build script.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const { createCipheriv } = require('node:crypto');
const { execFileSync, spawnSync } = require('node:child_process');

const lib = (name) => import(`../../src/browser-extension/lib/${name}.mjs`);
const BASE = 'https://cdn.test/show/index.m3u8';
const names = (items) => items.map((i) => i.url.split('/').pop());

// ---- HLS ----------------------------------------------------------------------------------------

test('HLS master: qualities, quoted commas, relative addresses, audio groups', async () => {
  const { parseHls } = await lib('hls');
  const p = parseHls(`\uFEFF#EXTM3U\r
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="English, main",LANGUAGE="en",DEFAULT=YES,URI="en/a.m3u8"
#EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="a",NAME="In video",DEFAULT=NO
#EXT-X-MEDIA:TYPE=SUBTITLES,GROUP-ID="s",NAME="x",URI="s.m3u8"
#EXT-X-STREAM-INF:BANDWIDTH=5000000,AVERAGE-BANDWIDTH=4000000,RESOLUTION=1920x1080,CODECS="avc1.640028,mp4a.40.2",FRAME-RATE=59.940,AUDIO="a"

../hd.m3u8?x=1
#EXT-X-STREAM-INF:BANDWIDTH=64000,CODECS="mp4a.40.2"
/low.m3u8`, BASE);
  assert.equal(p.kind, 'master');
  assert.deepEqual(p.variants.map((v) => [v.url, v.height, v.bandwidth, v.audioOnly, v.audioGroup]), [
    ['https://cdn.test/hd.m3u8?x=1', 1080, 5000000, false, 'a'],
    ['https://cdn.test/low.m3u8', 0, 64000, true, '']
  ]);
  assert.equal(p.variants[0].codecs, 'avc1.640028,mp4a.40.2');
  assert.deepEqual(p.audio.map((a) => [a.name, a.url]), [['English, main', 'https://cdn.test/show/en/a.m3u8'], ['In video', null]]);
});

test('HLS media: byte ranges continue, maps, discontinuities, gaps, live', async () => {
  const { parseHls, hlsItems } = await lib('hls');
  const p = parseHls(`#EXTM3U
#EXT-X-TARGETDURATION:4
#EXT-X-MEDIA-SEQUENCE:10
#EXT-X-MAP:URI="a.mp4",BYTERANGE="100@0"
#EXTINF:4.5,title
#EXT-X-BYTERANGE:50@100
a.mp4
#EXTINF:4,
#EXT-X-BYTERANGE:60
a.mp4
#EXT-X-DISCONTINUITY
#EXT-X-MAP:URI="b-init.mp4"
#EXTINF:2,
b.mp4
#EXT-X-GAP
#EXTINF:2,
gone.mp4
#EXT-X-ENDLIST`, BASE);
  assert.equal(p.ended, true);
  assert.equal(p.duration, 12.5);
  assert.deepEqual(p.segments.map((s) => s.range), [{ offset: 100, length: 50 }, { offset: 150, length: 60 }, null, null]);
  assert.deepEqual(p.segments.map((s) => s.sequence), [10, 11, 12, 13]);
  const items = hlsItems(p);
  assert.deepEqual(names(items), ['a.mp4', 'a.mp4', 'a.mp4', 'b-init.mp4', 'b.mp4']);
  assert.deepEqual(items.map((i) => i.group), [0, 0, 0, 1, 1]);
  assert.deepEqual(items.map((i) => !!i.init), [true, false, false, true, false]);
  assert.equal(parseHls('#EXTM3U\n#EXTINF:2,\na.ts', BASE).ended, false);
});

test('HLS keys: IV from the sequence number, explicit IV, key off again', async () => {
  const { parseHls, sequenceIv } = await lib('hls');
  const p = parseHls(`#EXTM3U
#EXT-X-MEDIA-SEQUENCE:258
#EXT-X-KEY:METHOD=AES-128,URI="k1"
#EXTINF:1,
a.ts
#EXTINF:1,
b.ts
#EXT-X-KEY:METHOD=AES-128,URI="k2",IV=0xABC
#EXTINF:1,
c.ts
#EXT-X-KEY:METHOD=NONE
#EXTINF:1,
d.ts
#EXT-X-ENDLIST`, BASE);
  const hex = (iv) => iv && Buffer.from(iv).toString('hex');
  assert.deepEqual(p.segments.map((s) => hex(s.iv)), [
    '00000000000000000000000000000102', '00000000000000000000000000000103', '00000000000000000000000000000abc', null
  ]);
  assert.deepEqual(p.segments.map((s) => s.key?.url || null), ['https://cdn.test/show/k1', 'https://cdn.test/show/k1', 'https://cdn.test/show/k2', null]);
  assert.equal(hex(sequenceIv(2 ** 40)), '00000000000000000000010000000000');
  assert.equal(p.drm, '');
});

test('HLS: DRM is recognised in every form and refused; live is refused', async () => {
  const { loadManifest } = await lib('plan');
  const load = (text) => loadManifest(BASE, async () => ({ text, url: BASE }));
  const media = (key, end = '#EXT-X-ENDLIST') => `#EXTM3U\n${key}\n#EXTINF:1,\na.ts\n${end}`;
  for (const key of [
    '#EXT-X-KEY:METHOD=SAMPLE-AES,URI="skd://x",KEYFORMAT="com.apple.streamingkeydelivery"',
    '#EXT-X-KEY:METHOD=SAMPLE-AES,URI="k"',
    '#EXT-X-KEY:METHOD=SAMPLE-AES-CTR,URI="data:x",KEYFORMAT="urn:uuid:edef8ba9-79d6-4ace-a3c8-27dcd51d21ed"',
    '#EXT-X-KEY:METHOD=AES-128,URI="k",KEYFORMAT="com.microsoft.playready"'
  ]) await assert.rejects(load(media(key)), { name: 'DrmError' });
  await assert.rejects(load('#EXTM3U\n#EXT-X-SESSION-KEY:METHOD=SAMPLE-AES,URI="skd://x"\n#EXT-X-STREAM-INF:BANDWIDTH=1\na.m3u8'), { name: 'DrmError' });
  await assert.rejects(load(media('', '')), { name: 'LiveError' });
  await assert.rejects(load('<!doctype html><html>login</html>'), /web page/);
});

test('manifests can only point at web addresses', async () => {
  const { parseHls } = await lib('hls');
  for (const bad of ['file:///C:/x.ts', 'chrome-extension://abc/x', 'javascript:1']) {
    assert.throws(() => parseHls(`#EXTM3U\n#EXTINF:1,\n${bad}\n#EXT-X-ENDLIST`, BASE), /unsupported address/);
  }
});

// ---- DASH ---------------------------------------------------------------------------------------

const MPD = 'https://cdn.test/v/m.mpd';
const mpd = (body, attrs = 'type="static" mediaPresentationDuration="PT10S"') => `<?xml version="1.0"?><!-- x --><MPD xmlns="urn:mpeg:dash:schema:mpd:2011" ${attrs}>${body}</MPD>`;
const video = (inner, attrs = '') => `<Period><AdaptationSet mimeType="video/mp4" ${attrs}><Representation id="v&amp;1" bandwidth="1000" height="720">${inner}</Representation></AdaptationSet></Period>`;
const first = async (text) => (await lib('dash')).parseDash(text, MPD).periods[0].representations[0];

test('DASH: templates, padding, inherited attributes and BaseURL', async () => {
  const { parseDash, fillTemplate, parseDuration } = await lib('dash');
  const r = parseDash(mpd(`<BaseURL>https://other.test/root/</BaseURL><Period duration="PT9.5S"><BaseURL>p/</BaseURL>
    <AdaptationSet contentType="video"><BaseURL>a/</BaseURL>
      <SegmentTemplate timescale="1000" duration="2000" startNumber="5" presentationTimeOffset="3000" initialization="$RepresentationID$-i.mp4"/>
      <Representation id="hd" bandwidth="77"><SegmentTemplate media="$Bandwidth$/$Number%04d$$$.m4s"/></Representation>
    </AdaptationSet></Period>`), MPD).periods[0].representations[0];
  assert.equal(r.ptoSeconds, 3);
  assert.deepEqual(r.items.map((i) => i.url.replace('https://other.test/root/p/a/', '')),
    ['hd-i.mp4', '77/0005$.m4s', '77/0006$.m4s', '77/0007$.m4s', '77/0008$.m4s', '77/0009$.m4s']);
  assert.equal(fillTemplate('$Time$_$Unknown$', { Time: 0 }), '0_$Unknown$');
  assert.equal(parseDuration('PT1H2M3.5S'), 3723.5);
  assert.equal(parseDuration('P1DT1S'), 86401);
  assert.ok(Number.isNaN(parseDuration('10')));
});

test('DASH: timelines with repeats, gaps and open ends', async () => {
  const times = async (s, extra = '') => (await first(mpd(video(`<SegmentTemplate timescale="10" ${extra} media="$Time$-$Number$"><SegmentTimeline>${s}</SegmentTimeline></SegmentTemplate>`)))).items.map((i) => i.url.split('/').pop());
  assert.deepEqual(await times('<S t="5" d="20" r="1"/><S d="10"/><S t="100" d="1"/>'), ['5-1', '25-2', '45-3', '100-4']);
  assert.deepEqual(await times('<S t="0" d="30" r="-1"/>'), ['0-1', '30-2', '60-3', '90-4'], 'to the end of the period');
  assert.deepEqual(await times('<S t="0" d="30" r="-1"/><S t="60" d="40"/>'), ['0-1', '30-2', '60-3'], 'to the next entry');
  assert.deepEqual(await times('<S t="1000" d="50" r="-1"/>', 'presentationTimeOffset="1000"'), ['1000-1', '1050-2']);
  await assert.rejects(times('<S t="0" d="1" r="999999999"/>'), /too many/);
});

test('DASH: segment lists and whole files', async () => {
  const list = await first(mpd(video('<BaseURL>one.mp4</BaseURL><SegmentList duration="5"><Initialization range="0-99"/><SegmentURL mediaRange="100-199"/><SegmentURL media="two.mp4"/></SegmentList>')));
  assert.equal(list.id, 'v&1');
  assert.deepEqual(list.items.map((i) => [i.url.split('/').pop(), i.range]), [
    ['one.mp4', { offset: 0, length: 100 }], ['one.mp4', { offset: 100, length: 100 }], ['two.mp4', null]
  ]);
  const whole = await first(mpd(video('<BaseURL>one.mp4</BaseURL><SegmentBase indexRange="100-200"><Initialization range="0-99"/></SegmentBase>')));
  assert.deepEqual(whole.items.map((i) => [i.url.split('/').pop(), i.whole]), [['one.mp4', true]]);
});

test('DASH: several periods get the closest quality; live, DRM and broken files are refused', async () => {
  const { loadManifest } = await lib('plan');
  const load = (text) => loadManifest(MPD, async () => ({ text, url: MPD }));
  const reps = (list) => `<AdaptationSet mimeType="video/mp4">${list.map(([h, f]) => `<Representation id="${h}" height="${h}" bandwidth="${h}000" codecs="avc1"><BaseURL>${f}</BaseURL></Representation>`).join('')}</AdaptationSet>`;
  const m = await load(mpd(`<Period duration="PT2S">${reps([[480, 'ad480'], [720, 'ad720']])}</Period><Period duration="PT8S">${reps([[1080, 'm1080'], [480, 'm480']])}</Period>`));
  assert.deepEqual(m.videos.map((v) => v.height), [1080, 480]);
  const plan = await m.select(m.videos[0].id);
  assert.deepEqual(names(plan.tracks[0].items), ['ad720', 'm1080']);
  assert.deepEqual(plan.tracks[0].items.map((i) => i.group), [0, 1]);

  await assert.rejects(load(mpd('', 'type="dynamic"')), { name: 'LiveError' });
  const widevine = '<ContentProtection schemeIdUri="urn:mpeg:dash:mp4protection:2011" value="cenc"/><ContentProtection schemeIdUri="urn:uuid:EDEF8BA9-79D6-4ACE-A3C8-27DCD51D21ED"/>';
  await assert.rejects(load(mpd(video(`${widevine}<BaseURL>x</BaseURL>`))), /Widevine/);
  await assert.rejects(load(mpd('<Period>')), /not valid XML/);
});

// ---- decryption and transfer --------------------------------------------------------------------

const keyBytes = Buffer.from('00112233445566778899aabbccddeeff', 'hex');
const encrypt = (text, iv) => { const c = createCipheriv('aes-128-cbc', keyBytes, iv); return Buffer.concat([c.update(text), c.final()]); };

async function transfer(responses, options = {}) {
  const { Transfer } = await lib('transfer');
  const log = [];
  const controller = new AbortController();
  let active = 0;
  const stats = { peak: 0 };
  const t = new Transfer({
    signal: controller.signal, backoffMs: 1, ...options,
    fetchImpl: async (url, { headers = {} }) => {
      log.push(url);
      stats.peak = Math.max(stats.peak, ++active);
      await new Promise((r) => setTimeout(r, Math.random() * 8));
      active--;
      const answer = responses(url, headers.Range, log.filter((u) => u === url).length);
      return typeof answer === 'number' ? new Response(null, { status: answer }) : answer instanceof Response ? answer : new Response(answer);
    }
  });
  const read = async (items) => { const out = []; for await (const { data } of t.chunks(items)) out.push(Buffer.from(data).toString()); return out; };
  return { t, log, read, controller, stats };
}

test('AES-128 parts are decrypted with one key request', async () => {
  const { sequenceIv } = await lib('hls');
  const key = { url: 'https://x/key' };
  const w = await transfer((url) => (url.endsWith('key') ? keyBytes : encrypt(`part ${url.at(-1)}`, sequenceIv(Number(url.at(-1))))));
  assert.deepEqual(await w.read([1, 2, 3].map((n) => ({ url: `https://x/${n}`, key, iv: sequenceIv(n) }))), ['part 1', 'part 2', 'part 3']);
  assert.equal(w.log.filter((u) => u.endsWith('key')).length, 1);
});

test('parts stay in order, the limit holds, short failures are retried', async () => {
  const w = await transfer((url, range, attempt) => (attempt === 1 && url.endsWith('7') ? 503 : url.split('/').pop()), { concurrency: 4 });
  const items = Array.from({ length: 40 }, (_, i) => ({ url: `https://x/${i}`, duration: 1 }));
  assert.deepEqual(await w.read(items), items.map((_, i) => String(i)));
  assert.ok(w.stats.peak <= 4 && w.stats.peak > 1, `peak ${w.stats.peak}`);
  assert.deepEqual([w.t.doneParts, w.t.doneSeconds, w.t.missing], [40, 40, 0]);
});

test('a part that keeps failing waits for the user: retry or skip', async () => {
  const asked = [];
  let fixed = false;
  const w = await transfer((url) => (url.endsWith('b') && !fixed ? 404 : url.endsWith('c') ? 404 : url.at(-1)), {
    onStuck: async (error, item) => { asked.push([error.status, item.url.at(-1)]); if (item.url.endsWith('c')) return 'skip'; fixed = true; return 'retry'; }
  });
  assert.deepEqual(await w.read(['a', 'b', 'c', 'd'].map((n) => ({ url: `https://x/${n}` }))), ['a', 'b', 'd']);
  assert.deepEqual(asked.sort(), [[404, 'b'], [404, 'c']]);
  assert.equal(w.t.missing, 1);
});

test('cancelling stops the transfer', async () => {
  const w = await transfer(() => 503);
  setTimeout(() => w.controller.abort(), 20);
  await assert.rejects(w.read([{ url: 'https://x/a' }]), { name: 'AbortError' });
});

test('big files are fetched in ranges, or as one stream when the site has none', async () => {
  const body = 'abcdefghijklmnopqrstuvwxyz';
  const ranged = (url, range) => {
    const [, from, to] = /(\d+)-(\d+)/.exec(range);
    return new Response(body.slice(from, Number(to) + 1), { status: 206, headers: { 'Content-Range': `bytes ${from}-${to}/${body.length}` } });
  };
  const w = await transfer(ranged, { wholeChunk: 10 });
  assert.deepEqual(await w.read([{ url: 'https://x/f', whole: true }]), ['abcdefghij', 'klmnopqrst', 'uvwxyz']);
  const plain = await transfer(() => body, { wholeChunk: 10 });
  assert.equal((await plain.read([{ url: 'https://x/f', whole: true }])).join(''), body);
});

// ---- MP4 ----------------------------------------------------------------------------------------

const u32 = (...v) => Buffer.concat(v.map((n) => { const b = Buffer.alloc(4); b.writeUInt32BE(n); return b; }));
const box = (type, ...parts) => { const body = Buffer.concat(parts); return Buffer.concat([u32(body.length + 8), Buffer.from(type, 'latin1'), body]); };

/** A header with one track. */
function header({ id = 1, handler = 'vide', timescale = 1000, sample = 'avc1', extra = [] } = {}) {
  return Buffer.concat([box('ftyp', Buffer.from('iso6'), u32(0)), box('moov',
    box('mvhd', u32(0, 0, 0, 1000, 0), Buffer.alloc(76), u32(id + 1)),
    box('trak', box('tkhd', u32(0, 0, 0, id, 0, 0), Buffer.alloc(60)),
      box('mdia', box('mdhd', u32(0, 0, 0, timescale, 0, 0)), box('hdlr', u32(0, 0), Buffer.from(handler), Buffer.alloc(13)),
        box('minf', box('stbl', box('stsd', u32(0, 1), box(sample, Buffer.alloc(8))))))),
    box('mvex', box('trex', u32(0, id, 1, 500, 0, 0))), ...extra)]);
}
/** A fragment with two samples of the trex duration. */
const fragment = (id, time, payload, extra = []) => Buffer.concat([box('styp', Buffer.from('msdh')), box('sidx', Buffer.alloc(24)),
  box('moof', box('mfhd', u32(0, 9)), box('traf', box('tfhd', u32(0x020000, id)), box('tfdt', u32(0, time)), box('trun', u32(0x201, 2, 100, 3, 3)), ...extra)),
  box('mdat', Buffer.from(payload))]);

async function join(sources) {
  const { joinFragments } = await lib('mp4');
  const files = [];
  const count = await joinFragments(sources.map((chunks) => ({ chunks: (async function* () { for (const c of chunks) yield { data: c.data || c, group: c.group || 0 }; })() })), async () => {
    const file = { parts: [], closed: false };
    files.push(file);
    return {
      async write(b) { file.parts.push(Buffer.from(b)); },
      async patch(at, b) { const all = Buffer.concat(file.parts); Buffer.from(b).copy(all, at); file.parts = [all]; },
      async close() { file.closed = true; }
    };
  });
  assert.equal(count, files.length);
  assert.ok(files.every((f) => f.closed));
  return files.map((f) => Buffer.concat(f.parts));
}

test('two tracks with the same id become one file with ids 1 and 2, in time order', async () => {
  const { readBoxes, parseInit, parseFragment } = await lib('mp4');
  const [file] = await join([
    [header(), fragment(1, 5000, 'v-1'), fragment(1, 6000, 'v-2')],
    [header({ handler: 'soun', timescale: 2000, sample: 'mp4a' }), fragment(1, 10000, 'a-1'), fragment(1, 11500, 'a-2')]
  ]);
  const top = readBoxes(file);
  assert.deepEqual(top.map((b) => b.type), ['ftyp', 'moov', 'moof', 'mdat', 'moof', 'mdat', 'moof', 'mdat', 'moof', 'mdat', 'mfra']);
  const moov = top[1];
  const init = parseInit(file.subarray(moov.start, moov.end));
  assert.deepEqual(init.tracks.map((t) => [t.id, t.handler, t.timescale, t.trex.duration]), [[1, 'vide', 1000, 500], [2, 'soun', 2000, 500]]);
  assert.equal(file.readUInt32BE(readBoxes(file, moov.body, moov.end)[0].end - 4), 3, 'next_track_ID');

  const moofs = top.filter((b) => b.type === 'moof').map((b) => ({ at: b.start, ...parseFragment(file.subarray(b.start, b.end), init) }));
  assert.deepEqual(moofs.map((m) => [m.trafs[0].track.id, Number(m.trafs[0].time)]), [[1, 0], [2, 0], [2, 1500], [1, 1000]], 'both start at zero, sync kept');
  assert.deepEqual(top.filter((b) => b.type === 'mdat').map((b) => file.toString('latin1', b.body, b.end)), ['v-1', 'a-1', 'a-2', 'v-2']);
  assert.deepEqual(moofs.map((m) => file.readUInt32BE(m.at + m.sequenceAt)), [1, 2, 3, 4]);

  // Total length: video ends at 2 s. The seek index points at the fragments.
  const mvex = readBoxes(file, moov.body, moov.end).find((b) => b.type === 'mvex');
  assert.equal(Number(file.readBigUInt64BE(readBoxes(file, mvex.body, mvex.end)[0].body + 4)), 2000);
  const tfra = readBoxes(file, top.at(-1).body, top.at(-1).end)[0];
  assert.equal(file.readUInt32BE(tfra.body + 12), 2);
  assert.equal(Number(file.readBigUInt64BE(tfra.body + 16 + 19 + 8)), moofs[3].at);
  assert.equal(file.readUInt32BE(file.length - 4), top.at(-1).end - top.at(-1).start, 'mfro size');
});

test('chunk borders do not matter', async () => {
  const whole = Buffer.concat([header(), fragment(1, 0, 'one'), fragment(1, 1000, 'two')]);
  const [expected] = await join([[whole]]);
  for (const size of [1, 7, 64]) {
    const chunks = [];
    for (let i = 0; i < whole.length; i += size) chunks.push(whole.subarray(i, i + size));
    assert.deepEqual((await join([chunks]))[0], expected);
  }
});

test('a clock that restarts at a discontinuity continues; a new format starts a new file', async () => {
  const { readBoxes, parseInit, parseFragment } = await lib('mp4');
  const times = (file) => {
    const boxes = readBoxes(file);
    const init = parseInit(file.subarray(boxes[1].start, boxes[1].end));
    return boxes.filter((b) => b.type === 'moof').map((b) => Number(parseFragment(file.subarray(b.start, b.end), init).trafs[0].time));
  };
  const second = (options) => ({ data: Buffer.concat([header(options), fragment(1, 50, 'c')]), group: 1 });
  const start = [header(), fragment(1, 0, 'a'), fragment(1, 1000, 'b')];
  assert.deepEqual((await join([[...start, second()]])).map(times), [[0, 1000, 2000]]);
  assert.deepEqual((await join([[...start, second({ sample: 'hvc1' })]])).map(times), [[0, 1000], [0]]);
});

test('encrypted MP4 is refused; ordinary and broken MP4 is reported', async () => {
  const { probeMp4 } = await lib('mp4');
  await assert.rejects(join([[header({ sample: 'encv' })]]), { name: 'DrmError' });
  await assert.rejects(join([[header({ extra: [box('pssh', Buffer.alloc(20))] })]]), { name: 'DrmError' });
  await assert.rejects(join([[header(), fragment(1, 0, 'x', [box('senc', u32(0, 0))])]]), { name: 'DrmError' });
  await assert.rejects(join([[header(), fragment(1, 0, 'x').subarray(0, -1)]]), { name: 'MuxError' });
  await assert.rejects(join([[header(), fragment(4, 0, 'x')]]), /unknown track/);
  assert.equal(probeMp4(header()), 'fragmented');
  assert.equal(probeMp4(header().subarray(0, 60)), 'more');
  assert.equal(probeMp4(Buffer.concat([box('ftyp'), box('mdat')])), 'progressive');
});

test('formats are recognised from the first bytes', async () => {
  const { sniffFormat } = await lib('engine');
  const ts = Buffer.alloc(376); ts[0] = ts[188] = 0x47;
  assert.equal(sniffFormat(ts), 'ts');
  assert.equal(sniffFormat(header()), 'mp4');
  assert.equal(sniffFormat(Buffer.concat([Buffer.from([0x49, 0x44, 0x33, 4, 0, 0, 0, 0, 0, 5]), Buffer.alloc(5), Buffer.from([0xff, 0xf1, 0, 0, 0, 0])])), 'aac');
  assert.throws(() => sniffFormat(Buffer.from('<!DOCTYPE html><html></html>')), /web page/);
  assert.throws(() => sniffFormat(Buffer.from('WEBVTT\n\n00:00')), /subtitles/);
});

test('file names are safe on every system', async () => {
  const { safeFileName } = await lib('filename');
  assert.equal(safeFileName('  A/B: "C" <d>?  '), 'A B C d');
  assert.equal(safeFileName('../../.hidden.'), 'hidden');
  assert.equal(safeFileName('con'), '_con');
  assert.equal(safeFileName('photo\u202egpj.exe'), 'photogpj.exe');
  assert.equal(safeFileName('???'), 'video');
  assert.equal(safeFileName('فيديو'), 'فيديو');
  assert.equal([...safeFileName('🎬'.repeat(300))].length, 120);
});

// ---- build --------------------------------------------------------------------------------------

test('the build script writes a Chrome and a Firefox extension from one source', () => {
  const out = fs.mkdtempSync(path.join(os.tmpdir(), 'dm-ext-'));
  const script = path.resolve(__dirname, '../../scripts/build-extension.mjs');
  try {
    execFileSync(process.execPath, [script, '--version', '9.8.7.6', '--out', out]);
    const read = (name) => JSON.parse(fs.readFileSync(path.join(out, name, 'manifest.json'), 'utf8'));
    const chrome = read('chrome');
    const firefox = read('firefox');
    assert.deepEqual([chrome.version, firefox.version], ['9.8.7.6', '9.8.7.6']);
    assert.equal(chrome.background.service_worker, 'background.js');
    assert.equal(chrome.browser_specific_settings, undefined);
    assert.deepEqual(firefox.background, { scripts: ['background.js'] });
    assert.equal(firefox.minimum_chrome_version, undefined);
    assert.equal(firefox.browser_specific_settings.gecko.id, 'downloadmaster@mothannakh');
    assert.ok(!firefox.content_security_policy.extension_pages.includes('upgrade-insecure-requests'));
    for (const m of [chrome, firefox]) {
      assert.deepEqual(m.optional_permissions, ['nativeMessaging']);
      assert.ok(!m.permissions.includes('nativeMessaging') && !m.permissions.includes('declarativeNetRequest'));
    }
    for (const name of ['chrome', 'firefox']) {
      assert.ok(fs.existsSync(path.join(out, name, 'downloader/downloader.html')));
      assert.ok(!fs.existsSync(path.join(out, name, 'README.md')));
    }
    const bad = spawnSync(process.execPath, [script, '--version', '1.2.3-beta', '--out', out], { encoding: 'utf8' });
    assert.equal(bad.status, 1);
    assert.match(bad.stderr, /not a valid extension version/);
  } finally {
    fs.rmSync(out, { recursive: true, force: true });
  }
});
