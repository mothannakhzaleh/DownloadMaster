const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const worker = fs.readFileSync(require.resolve('../../src/browser-extension/background.js'), 'utf8');
const popup = 'chrome-extension://test/popup/popup.html';
const url = 'https://example.org/movie.mp4?token=abc';
const item = { id: 9, state: 'in_progress', url };

function setup(online = false, rejectPost = false) {
  const calls = [];
  const noop = async () => {};
  const event = { addListener() {} };
  let created, message;
  const chrome = {
    runtime: {
      id: 'test', getURL: path => 'chrome-extension://test/' + path,
      getManifest: () => ({ version: '2.2.0' }),
      onInstalled: event, onStartup: event, onMessage: { addListener(fn) { message = fn; } }
    },
    storage: { local: { get: async defaults => defaults }, session: { get: async () => ({}), set: noop, remove: noop } },
    action: { setIcon: noop, setTitle: noop },
    webRequest: { onHeadersReceived: event },
    tabs: { onUpdated: event, onRemoved: event, create: async ({ url }) => { calls.push(url.split('#')[0]); } },
    cookies: { onChanged: event, getAll: async () => { calls.push('cookies'); return []; } },
    downloads: {
      onCreated: { addListener(fn) { created = fn; } },
      download: async options => { calls.push(options.url); return 9; },
      pause: async id => calls.push('pause' + id),
      resume: async id => calls.push('resume' + id),
      cancel: async id => calls.push('cancel' + id),
      erase: async ({id}) => calls.push('erase' + id)
    }
  };
  async function fetch(address, options) {
    const path = address.split('/api/v1/')[1].split('?')[0];
    calls.push(path);
    if (!online || (rejectPost && options.method === 'POST')) throw Error('offline');
    return { ok: true, json: async () => ({ app: 'DownloadMaster', interceptEnabled: true, fileTypes: ['mp4'] }) };
  }
  vm.runInNewContext(worker, { chrome, fetch, URL, AbortController, AbortSignal, crypto,
    setTimeout: () => {}, clearTimeout() {}, navigator: { userAgent: 'test' } });
  return { calls, created, send: (data, sender = { url: popup }) => new Promise(resolve => message(data, sender, resolve)) };
}

test('manual downloads stay in browser even with desktop running', async () => {
  const { calls, created, send } = setup(true);
  assert.equal((await send({ type: 'downloadLink', url })).id, 9);
  await created({ ...item, byExtensionId: 'test' });
  assert.deepEqual(calls, [url]);
});

test('offline media falls back without sharing cookies, normal downloads continue', async () => {
  const { calls, created, send } = setup();
  await created(item);
  for (const type of ['audio', 'video']) {
    const result = await send({ type: 'sendStream', stream: { type, url } });
    assert.equal(result.browser, true);
  }
  assert.deepEqual(calls, ['status', 'status', url, 'status', url]);
});

test('streams open the downloader tab when the app is closed', async () => {
  const { calls, send } = setup();
  const page = 'chrome-extension://test/downloader/downloader.html';
  for (const value of ['https://x/a.m3u8?v=1', 'https://x/b.mpd']) {
    assert.equal((await send({ type: 'downloadLink', url: value })).downloader, true);
  }
  assert.equal((await send({ type: 'sendStream', stream: { type: 'hls', url } })).downloader, true);
  assert.deepEqual(calls, [page, page, 'status', page]);
});

test('reject unsupported links, content-script manual requests and offline page extraction', async () => {
  const { calls, send } = setup();
  for (const value of ['blob:https://example.org/foo', 'file:///abc', 'data:,x', 'invalid']) {
    assert.equal((await send({ type: 'downloadLink', url: value })).ok, false);
  }
  assert.equal((await send({ type: 'downloadLink', url }, { url })).ok, false);
  assert.equal((await send({ type: 'sendPage', pageUrl: url })).ok, false);
  assert.deepEqual(calls, ['status']);
});

test('desktop handoff resumes original request on failure and removes only accepted downloads', async () => {
  for (const failure of [true, false]) {
    const { calls, created } = setup(true, failure);
    await created(item);
    assert.deepEqual(calls, ['status', 'pause9', 'cookies', 'download', ...(failure ? ['resume9'] : ['cancel9', 'erase9'])]);
  }
});

test('connected streams can use either destination', async () => {
  const { calls, send } = setup(true);
  const msg = { type: 'sendStream', stream: { type: 'video', url } };
  await send({ ...msg, browser: true });
  await send(msg);
  assert.deepEqual(calls, [url, 'status', 'cookies', 'media-stream']);
});
