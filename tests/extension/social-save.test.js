// The worker's side of the Instagram / Facebook button: what it accepts and what it hands to the browser.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const worker = fs.readFileSync(require.resolve('../../src/browser-extension/background.js'), 'utf8');

function load() {
  const saved = [];
  let message;
  const any = () => new Proxy(function () {}, { get: (t, k) => (k === 'then' ? undefined : any()), apply: () => Promise.resolve({}) });
  const chrome = new Proxy({
    runtime: new Proxy({ id: 'test', getURL: (p) => 'chrome-extension://test/' + p, onMessage: { addListener(f) { message = f; } } }, { get: (t, k) => t[k] ?? any() }),
    downloads: new Proxy({ download: async (o) => { if (/broken/.test(o.url)) throw Error('no'); saved.push(o); return saved.length; } }, { get: (t, k) => t[k] ?? any() })
  }, { get: (t, k) => t[k] ?? any() });
  vm.runInNewContext(worker, { chrome, URL, AbortController, AbortSignal, setTimeout, clearTimeout, crypto, fetch: async () => { throw Error(); }, navigator: { userAgent: 't' } });
  return { saved, send: (files, url) => new Promise((r) => message({ type: 'saveMedia', files }, { url, tab: { id: 1, url } }, r)) };
}

test('saves only files of the media servers, with safe names, from the two sites only', async () => {
  const { saved, send } = load();
  const good = 'https://scontent.cdninstagram.com/a.jpg';
  assert.equal((await send([{ url: good, name: 'a.jpg' }], 'https://evil.example/')).ok, false);
  assert.equal((await send([{ url: good, name: 'a.jpg' }], 'https://instagram.com.evil.example/')).ok, false);
  const result = await send([
    { url: good, name: 'some.one_Abc_1.jpg' },
    { url: good, name: '../../start.bat' },
    { url: good, name: 'x.exe' },
    { url: 'https://evil.example/a.jpg', name: 'a.jpg' },
    { url: 'file:///c:/a.jpg', name: 'a.jpg' },
    { url: 'https://video.xx.fbcdn.net/broken.mp4', name: 'b.mp4' },
    null
  ], 'https://www.instagram.com/p/Abc/');
  assert.equal(result.ok, true);
  assert.equal(result.count, 3);
  assert.deepEqual(saved.map((s) => s.filename), ['some.one_Abc_1.jpg', undefined, undefined]);
  assert.equal((await send([{ url: 'https://evil.example/a.jpg' }], 'https://www.facebook.com/')).ok, false);
  assert.equal((await send('junk', 'https://www.facebook.com/')).ok, false);
});
