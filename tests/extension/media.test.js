// End-to-end check with real media: FFmpeg makes HLS and DASH streams, the extension's engine downloads
// them from a local server, and FFmpeg must decode every frame of the result without a complaint.
// Skipped where the bundled FFmpeg (scripts/setup-tools) isn't there.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const http = require('node:http');
const path = require('node:path');
const { execFileSync, spawnSync } = require('node:child_process');

const root = path.resolve(__dirname, '../..');
const exe = process.platform === 'win32' ? '.exe' : '';
const tool = (name) => path.join(root, 'src/DownloadMaster/tools/ffmpeg', name + exe);
const skip = !fs.existsSync(tool('ffmpeg')) || !fs.existsSync(tool('ffprobe')) ? 'FFmpeg is not installed' : false;
const work = path.join(root, 'test-output/extension-media');

const FRAMES = 300; // 12 s at 25 fps
let server, base;
const requests = [];

const ffmpeg = (cwd, ...args) => execFileSync(tool('ffmpeg'), ['-hide_banner', '-loglevel', 'error', '-y', ...args], { cwd });

function makeSamples() {
  fs.rmSync(work, { recursive: true, force: true });
  const dir = (name) => { const d = path.join(work, name); fs.mkdirSync(d, { recursive: true }); return d; };
  dir('out');
  const src = path.join(work, 'src.mp4');
  ffmpeg(work, '-f', 'lavfi', '-i', 'testsrc2=s=640x360:r=25:d=12', '-f', 'lavfi', '-i', 'sine=440:d=12',
    '-c:v', 'libx264', '-preset', 'veryfast', '-g', '50', '-bf', '2', '-pix_fmt', 'yuv420p', '-c:a', 'aac', src);
  const vod = ['-c', 'copy', '-f', 'hls', '-hls_time', '2', '-hls_playlist_type', 'vod'];
  const split = ['-map', '0:v', '-map', '0:a', ...vod, '-master_pl_name', 'master.m3u8', '-var_stream_map', 'v:0,agroup:a a:0,agroup:a,default:yes'];

  ffmpeg(dir('ts'), '-i', src, ...vod, 'i.m3u8');
  const aes = dir('aes');
  fs.writeFileSync(path.join(aes, 'k.bin'), Buffer.from('00112233445566778899aabbccddeeff', 'hex'));
  fs.writeFileSync(path.join(aes, 'info'), 'k.bin\nk.bin\n');
  ffmpeg(aes, '-i', src, ...vod, '-start_number', '7', '-hls_key_info_file', 'info', 'explicit.m3u8');
  // FFmpeg used the sequence number as the IV; without the attribute we must derive the same one.
  fs.writeFileSync(path.join(aes, 'default.m3u8'),
    fs.readFileSync(path.join(aes, 'explicit.m3u8'), 'utf8').replace(/,IV=0x[0-9a-f]+/gi, ''));
  ffmpeg(dir('fmp4'), '-i', src, ...split, '-hls_segment_type', 'fmp4', '-hls_fmp4_init_filename', 'init%v.mp4', '-hls_segment_filename', 's%v_%d.m4s', 'v%v.m3u8');
  ffmpeg(dir('separate-ts'), '-i', src, ...split, '-hls_segment_filename', 's%v_%d.ts', 'v%v.m3u8');
  ffmpeg(dir('byterange'), '-i', src, ...vod, '-hls_segment_type', 'fmp4', '-hls_flags', 'single_file', 'i.m3u8');
  const dash = ['-c', 'copy', '-f', 'dash', '-seg_duration', '2'];
  ffmpeg(dir('dash-number'), '-i', src, ...dash, '-use_timeline', '0', 'm.mpd');
  ffmpeg(dir('dash-timeline'), '-i', src, ...dash, '-use_timeline', '1', 'm.mpd');
  ffmpeg(dir('dash-list'), '-i', src, ...dash, '-single_file', '1', 'm.mpd');

  // One fragmented file per track and nothing but BaseURL (what SegmentBase manifests come down to).
  const whole = dir('dash-base');
  for (const [track, name] of [['v', 'video'], ['a', 'audio']]) {
    ffmpeg(whole, '-i', src, '-map', `0:${track}`, '-c', 'copy', '-movflags', '+frag_keyframe+empty_moov+default_base_moof+global_sidx', '-frag_duration', '2000000', `${name}.mp4`);
    // Fragments with absolute data offsets, and a normal file that isn't fragmented at all.
    ffmpeg(whole, '-i', src, '-map', `0:${track}`, '-c', 'copy', '-movflags', '+frag_keyframe+empty_moov', '-frag_duration', '2000000', `${name}-absolute.mp4`);
    ffmpeg(whole, '-i', src, '-map', `0:${track}`, '-c', 'copy', '-movflags', '+faststart', `${name}-plain.mp4`);
  }
  const mpd = (periods, total) => `<?xml version="1.0"?><MPD xmlns="urn:mpeg:dash:schema:mpd:2011" type="static" mediaPresentationDuration="PT${total}S">${periods}</MPD>`;
  const sets = (suffix) => ['video', 'audio'].map((k) => `<AdaptationSet mimeType="${k}/mp4"><Representation id="${k}" bandwidth="500000"><BaseURL>${k}${suffix}.mp4</BaseURL><SegmentBase indexRange="800-900"/></Representation></AdaptationSet>`).join('');
  for (const [name, suffix] of [['m', ''], ['absolute', '-absolute'], ['plain', '-plain']]) {
    fs.writeFileSync(path.join(whole, `${name}.mpd`), mpd(`<Period>${sets(suffix)}</Period>`, 12));
  }

  // Two periods whose clocks both start at zero, and the same with another resolution in the middle.
  const template = (folder) => ['video', 'audio'].map((k, i) => `<AdaptationSet contentType="${k}" mimeType="${k}/mp4"><SegmentTemplate timescale="1000" duration="2000" startNumber="1" initialization="../${folder}/init-stream$RepresentationID$.m4s" media="../${folder}/chunk-stream$RepresentationID$-$Number%05d$.m4s"/><Representation id="${i}" bandwidth="500000"/></AdaptationSet>`).join('');
  const other = dir('dash-other');
  ffmpeg(other, '-f', 'lavfi', '-i', 'testsrc2=s=320x240:r=25:d=4', '-f', 'lavfi', '-i', 'sine=880:d=4', '-c:v', 'libx264', '-g', '50', '-pix_fmt', 'yuv420p', '-c:a', 'aac', '-f', 'dash', '-seg_duration', '2', '-use_timeline', '0', 'm.mpd');
  const periods = dir('dash-periods');
  const period = (folder, seconds) => `<Period duration="PT${seconds}S">${template(folder)}</Period>`;
  fs.writeFileSync(path.join(periods, 'same.mpd'), mpd(period('dash-number', 12) + period('dash-number', 12), 24));
  fs.writeFileSync(path.join(periods, 'changing.mpd'), mpd(period('dash-number', 12) + period('dash-other', 4), 16));

  // HLS: the same with a discontinuity.
  const lines = (n) => fs.readFileSync(path.join(work, 'byterange/i.m3u8'), 'utf8').split(/\r?\n/)
    .filter((l) => n ? !/^#EXT(M3U|-X-(VERSION|TARGET|MEDIA|PLAYLIST))/.test(l) : l !== '#EXT-X-ENDLIST').join('\n').replaceAll('i.m4s', '../byterange/i.m4s');
  fs.writeFileSync(path.join(dir('discontinuity'), 'i.m3u8'), `${lines(0)}\n#EXT-X-DISCONTINUITY\n${lines(1)}`);
}

test.before(async () => {
  if (skip) return;
  makeSamples();
  let failOnce = true;
  server = http.createServer((req, res) => {
    const name = decodeURIComponent(new URL(req.url, 'http://x').pathname);
    requests.push(name);
    const file = path.join(work, name.replace(/^\/norange/, ''));
    if (name.endsWith('/s0_2.m4s') && failOnce) { failOnce = false; res.writeHead(503).end(); return; }
    if (!fs.existsSync(file)) { res.writeHead(404).end(); return; }
    const data = fs.readFileSync(file);
    const range = /^bytes=(\d+)-(\d+)$/.exec(req.headers.range || '');
    if (!range || name.startsWith('/norange')) { res.writeHead(200, { 'Content-Length': data.length }).end(data); return; }
    const part = data.subarray(Number(range[1]), Number(range[2]) + 1);
    res.writeHead(206, { 'Content-Range': `bytes ${range[1]}-${Number(range[1]) + part.length - 1}/${data.length}`, 'Content-Length': part.length }).end(part);
  });
  await new Promise((r) => server.listen(0, '127.0.0.1', r));
  base = `http://127.0.0.1:${server.address().port}/`;
});
test.after(() => server?.close());

async function download(url, name) {
  const lib = '../../src/browser-extension/lib/';
  const [{ loadManifest }, { Transfer }, { runPlan }] = await Promise.all(
    ['plan.mjs', 'transfer.mjs', 'engine.mjs'].map((f) => import(lib + f)));
  const fetchText = async (u) => { const r = await fetch(u); return { text: await r.text(), url: r.url }; };
  const manifest = await loadManifest(base + url, fetchText);
  const plan = await manifest.select(manifest.videos[0].id);
  const transfer = new Transfer({ signal: new AbortController().signal, backoffMs: 5, wholeChunk: 100000 });
  const files = [];
  const { notes } = await runPlan(plan, transfer, async ({ extension, label }) => {
    const file = path.join(work, 'out', `${name}${label ? `-${label.replace(' ', '')}` : ''}.${extension}`);
    const fd = fs.openSync(file, 'w');
    let size = 0;
    files.push(file);
    return {
      async write(b) { fs.writeSync(fd, b, 0, b.length, size); size += b.length; },
      async patch(at, b) { fs.writeSync(fd, b, 0, b.length, at); },
      async close() { fs.closeSync(fd); },
      async discard() { try { fs.closeSync(fd); } catch {} files.splice(files.indexOf(file), 1); }
    };
  });
  return { files, notes, transfer, plan };
}

/** Decodes the whole file; returns the frame count and length of each stream. */
function decode(file) {
  const run = spawnSync(tool('ffmpeg'), ['-v', 'warning', '-xerror', '-i', file, '-f', 'null', '-'], { encoding: 'utf8' });
  assert.equal(run.status, 0, run.stderr);
  assert.equal(run.stderr.trim(), '', `${path.basename(file)}: ${run.stderr}`);
  const info = JSON.parse(execFileSync(tool('ffprobe'), ['-v', 'error', '-count_frames', '-show_entries',
    'stream=codec_type,nb_read_frames,start_time:format=duration', '-of', 'json', file], { encoding: 'utf8' }));
  const by = (t) => info.streams.find((s) => s.codec_type === t);
  const result = {
    video: Number(by('video')?.nb_read_frames || 0), audio: Number(by('audio')?.nb_read_frames || 0), duration: Number(info.format.duration)
  };
  test.diagnostic?.(JSON.stringify(result));
  if (process.env.SHOW_MEDIA) console.log(path.basename(file), JSON.stringify(result), JSON.stringify(info.streams.map((s) => s.start_time)));
  return result;
}

const near = (actual, expected, slack = 0.15) => assert.ok(Math.abs(actual - expected) <= slack, `${actual} is not close to ${expected}`);
const audioFrames = (seconds) => (seconds * 44100) / 1024;

for (const [name, url, extension] of [
  ['hls-ts', 'ts/i.m3u8', 'ts'],
  ['hls-aes-explicit-iv', 'aes/explicit.m3u8', 'ts'],
  ['hls-aes-default-iv', 'aes/default.m3u8', 'ts'],
  ['hls-fmp4-separate-audio', 'fmp4/master.m3u8', 'mp4'],
  ['hls-byterange', 'byterange/i.m3u8', 'mp4'],
  ['hls-byterange-ignored', 'norange/byterange/i.m3u8', 'mp4'],
  ['dash-number', 'dash-number/m.mpd', 'mp4'],
  ['dash-timeline', 'dash-timeline/m.mpd', 'mp4'],
  ['dash-list', 'dash-list/m.mpd', 'mp4'],
  ['dash-base', 'dash-base/m.mpd', 'mp4'],
  ['dash-base-no-ranges', 'norange/dash-base/m.mpd', 'mp4'],
  ['dash-absolute-offsets', 'dash-base/absolute.mpd', 'mp4']
]) {
  test(`${name} becomes one playable file`, { skip }, async () => {
    const { files, notes, transfer } = await download(url, name);
    assert.deepEqual(notes, []);
    assert.equal(files.length, 1);
    assert.equal(path.extname(files[0]), `.${extension}`);
    assert.equal(transfer.missing, 0);
    const media = decode(files[0]);
    assert.equal(media.video, FRAMES);
    near(media.audio, audioFrames(12), 3);
    near(media.duration, 12);
  });
}

test('a part that fails once is fetched again', { skip }, () => {
  assert.equal(requests.filter((r) => r.endsWith('/fmp4/s0_2.m4s')).length, 2);
});

for (const [name, url] of [['dash-periods', 'dash-periods/same.mpd'], ['hls-discontinuity', 'discontinuity/i.m3u8']]) {
  test(`${name}: clocks that restart continue in one file`, { skip }, async () => {
    const { files } = await download(url, name);
    assert.equal(files.length, 1);
    const media = decode(files[0]);
    assert.equal(media.video, FRAMES * 2);
    near(media.duration, 24, 0.3);
  });
}

test('a format change halfway gives numbered files and says so', { skip }, async () => {
  const { files, notes } = await download('dash-periods/changing.mpd', 'dash-changing');
  assert.equal(files.length, 2);
  assert.match(notes[0], /2 files/);
  assert.equal(decode(files[0]).video, FRAMES);
  assert.equal(decode(files[1]).video, 100);
});

test('TS video with separate audio is saved as two files and says so', { skip }, async () => {
  const { files, notes } = await download('separate-ts/master.m3u8', 'hls-separate-ts');
  assert.deepEqual(files.map((f) => path.basename(f)), ['hls-separate-ts-video.ts', 'hls-separate-ts-audio.ts']);
  assert.match(notes[0], /two files/);
  assert.equal(decode(files[0]).video, FRAMES);
  near(decode(files[1]).audio, audioFrames(12), 3);
});

test('ordinary MP4 tracks are saved separately and say so', { skip }, async () => {
  const { files, notes } = await download('dash-base/plain.mpd', 'dash-plain');
  assert.deepEqual(files.map((f) => path.extname(f)), ['.mp4', '.m4a']);
  assert.match(notes[0], /two files/);
  assert.equal(decode(files[0]).video, FRAMES);
});
