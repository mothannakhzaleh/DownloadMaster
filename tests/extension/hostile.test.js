// Playlists, manifests and pages that try to freeze the extension or turn it against the user.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const lib = (name) => import(`../../src/browser-extension/lib/${name}.mjs`);

/** Generous for a slow CI machine; each of these took from seconds to hours before. */
function quick(what, work) {
  const start = performance.now();
  try { work(); } catch (error) { if (error instanceof RangeError) throw error; }
  const took = performance.now() - start;
  assert.ok(took < 1500, `${what} took ${Math.round(took)} ms`);
}

test('hostile XML and tag lines are read in linear time', async () => {
  const { parseXml } = await lib('xml');
  const { parseAttributes } = await lib('hls');
  const n = 400000;
  quick('many <', () => parseXml('<MPD>' + '<'.repeat(n)));
  quick('open comments', () => parseXml('<MPD>' + '<!--'.repeat(n / 4)));
  quick('open CDATA', () => parseXml('<MPD>' + '<![CDATA['.repeat(n / 9)));
  quick('one long name', () => parseXml(`<MPD ${'a'.repeat(n)}></MPD>`));
  quick('quotes', () => parseXml(`<MPD ${'"" '.repeat(n / 3)}></MPD>`));
  quick('many quotes', () => parseXml(`<MPD ${'"" '.repeat(n)}></MPD>`));
  quick('spaces', () => parseXml(`<MPD a${' '.repeat(n)}b></MPD>`));
  quick('HLS run', () => parseAttributes('A'.repeat(n)));
  quick('HLS spaces', () => parseAttributes(`A${' '.repeat(n)}`));
});

test('XML still reads what manifests contain', async () => {
  const { parseXml } = await lib('xml');
  const x = parseXml('\n<?xml version="1.0"?><!DOCTYPE x><!-- <a> --><m:MPD a="1 > 0" b=\'"q"\' xlink:href="u"><B>x &amp; y<![CDATA[<z>]]></B><C d = "2" /></m:MPD>\n');
  assert.equal(x.name, 'MPD');
  assert.deepEqual(x.attrs, { a: '1 > 0', b: '"q"', 'xlink:href': 'u' });
  assert.equal(x.children[0].text, 'x & y<z>');
  assert.deepEqual([x.children[1].name, x.children[1].attrs.d], ['C', '2']);
  for (const bad of ['', '<a>', '<a></b>', '</a>', '<a b="1></a>', '<a', '< a></a>']) assert.throws(() => parseXml(bad), /not valid XML/, bad);
});

test('small manifests cannot ask for endless segments or padding', async () => {
  const { parseDash, fillTemplate } = await lib('dash');
  const mpd = (inner, d = 'PT200000S') => `<MPD mediaPresentationDuration="${d}"><Period><AdaptationSet mimeType="video/mp4"><SegmentTemplate media="$Number$.m4s" duration="2"/>${inner}</AdaptationSet></Period></MPD>`;
  quick('1000 versions', () => {
    const m = parseDash(mpd('<Representation id="x"/>'.repeat(1000)), 'https://a.example/m.mpd');
    assert.equal(m.periods[0].representations.length, 1000);
    assert.equal(m.periods[0].representations[3].items.length, 100000);
  });
  assert.throws(() => parseDash(mpd('<Representation id="x"/>'.repeat(2001)), 'https://a.example/m.mpd'), /too many versions/);
  assert.equal(fillTemplate('$Number%0200000000d$', { Number: 7 }).length, 20);
});

test('an internet playlist cannot reach the local network, an intranet one can', async () => {
  const { loadManifest } = await lib('plan');
  const { isLocalAddress } = await lib('url');
  for (const host of ['localhost', '127.0.0.1', '2130706433', '0x7f.1', '10.0.0.1', '192.168.1.1', '172.20.0.1', '169.254.169.254', '100.64.0.1', '0.0.0.0', '[::1]', '[fd00::1]', '[fe80::1]', '[::ffff:127.0.0.1]', 'router', 'nas.local', 'x.localhost', 'nas.local.'])
    assert.ok(isLocalAddress(`http://${host}/`), host);
  for (const host of ['example.com', '8.8.8.8', '172.32.0.1', '192.169.0.1', '100.128.0.1', '[2606:4700::1]', 'fd.example.com'])
    assert.ok(!isLocalAddress(`http://${host}/`), host);

  const asked = [];
  const answers = (files) => async (url) => { asked.push(url); return { text: files[url], url }; };
  const master = (url) => `#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=1000,RESOLUTION=640x360\n${url}\n`;
  const media = (segment, key = '') => `#EXTM3U\n#EXT-X-TARGETDURATION:4\n${key}#EXTINF:4,\n${segment}\n#EXT-X-ENDLIST\n`;
  const top = 'https://video.example/a.m3u8';
  const child = 'https://cdn.example/b.m3u8';
  const attempt = async (files) => (await loadManifest(top, answers(files))).select('0');

  await assert.rejects(attempt({ [top]: master('http://192.168.1.1/apply.cgi?reboot=1') }), /local network/);
  assert.deepEqual(asked, [top], 'the router was never asked');
  await assert.rejects(attempt({ [top]: master(child), [child]: media('http://127.0.0.1:8080/x.ts') }), /local network/);
  await assert.rejects(attempt({ [top]: master(child), [child]: media('s.ts', '#EXT-X-KEY:METHOD=AES-128,URI="http://10.0.0.1/key"\n') }), /local network/);
  assert.equal((await attempt({ [top]: master(child), [child]: media('s.ts') })).parts, 1);
  const home = 'http://192.168.1.5/a.m3u8';
  assert.equal((await (await loadManifest(home, answers({ [home]: media('http://192.168.1.6/s.ts') }))).select('0')).parts, 1);
});

test('playlists are limited in size, and looking at one in the popup sends no cookies', async (t) => {
  const { fetchManifest } = await lib('fetch-manifest');
  const original = globalThis.fetch;
  t.after(() => { globalThis.fetch = original; });
  const modes = [];
  globalThis.fetch = async (url, options) => { modes.push(options.credentials); return new Response('é'.repeat(1000)); };
  assert.equal((await fetchManifest('https://a.example/x')).text.length, 1000);
  await assert.rejects(fetchManifest('https://a.example/x', { cookies: false, maxBytes: 1999 }), /too large/);
  assert.deepEqual(modes, ['include', 'omit']);
  const popup = fs.readFileSync(require.resolve('../../src/browser-extension/popup/popup.mjs'), 'utf8');
  for (const call of popup.match(/fetchManifest\(url[^;]*;/g)) assert.match(call, /cookies: false/);
});

test('private windows leave nothing in the normal one', async () => {
  for (const firefox of [false, true]) {
    const saved = [];
    let message;
    const any = () => new Proxy(function () {}, { get: (t, k) => (k === 'then' ? undefined : any()), apply: () => Promise.resolve({}) });
    const over = (o) => new Proxy(o, { get: (t, k) => t[k] ?? any() });
    const base = firefox ? 'moz-extension://test/' : 'chrome-extension://test/';
    const chrome = over({
      runtime: over({ id: 'test', getURL: (p) => base + p, onMessage: { addListener(f) { message = f; } } }),
      downloads: over({ download: async (o) => { saved.push(o); return 1; } })
    });
    vm.runInNewContext(fs.readFileSync(require.resolve('../../src/browser-extension/background.js'), 'utf8'), {
      chrome, URL, AbortController, AbortSignal, setTimeout, clearTimeout, crypto, fetch: async () => { throw Error(); }, navigator: { userAgent: 't' }
    });
    const url = 'https://www.instagram.com/p/x/';
    const send = (m) => new Promise((r) => message(m, { url, tab: { id: 1, url, incognito: true } }, r));
    const results = [await send({ type: 'saveMedia', files: [{ url: 'https://a.cdninstagram.com/a.jpg', name: 'a.jpg' }] }),
      await send({ type: 'sendStream', browser: true, stream: { type: 'video', url: 'https://a.example/v.mp4' } })];
    assert.deepEqual(results.map((r) => r.ok), [firefox, firefox]);
    assert.deepEqual(saved.map((s) => s.incognito), firefox ? [true, true] : []);
  }
});
