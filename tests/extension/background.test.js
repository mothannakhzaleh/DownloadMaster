// The background worker against a fake browser that really stores things: stream lists, right-click menu,
// recovery after the worker was stopped, the native helper (native messaging) and who may send what.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const worker = fs.readFileSync(require.resolve('../../src/browser-extension/background.js'), 'utf8');

const ORIGIN = 'chrome-extension://abcdef/';
const POPUP = { url: `${ORIGIN}popup/popup.html` };
const copy = (value) => (value === undefined ? undefined : JSON.parse(JSON.stringify(value)));
const settle = () => new Promise((r) => setTimeout(r, 15));

function area(initial = {}) {
  const data = initial;
  return {
    data,
    async get(keys) {
      await new Promise(setImmediate); // storage is never instant: races must show
      if (keys === null) return copy(data);
      if (typeof keys === 'string') return keys in data ? { [keys]: copy(data[keys]) } : {};
      return Object.fromEntries(Object.entries(keys).map(([k, v]) => [k, k in data ? copy(data[k]) : v]));
    },
    async set(values) { await new Promise(setImmediate); Object.assign(data, copy(values)); },
    async remove(keys) { for (const k of [].concat(keys)) delete data[k]; }
  };
}

function setup({ session = {}, local = {}, app = null, native = null, origin = ORIGIN } = {}) {
  const calls = [];
  const listeners = {};
  const event = (name) => ({ addListener(fn) { (listeners[name] ??= []).push(fn); } });
  const log = (name) => async (...args) => { calls.push([name, ...copy(args)]); };
  const storage = { local: area(local), session: area(session) };
  const tabs = new Map([[5, { id: 5, index: 2, windowId: 1, url: 'https://site.test/watch', title: 'A video' }]]);
  const chrome = {
    runtime: {
      id: 'abcdef', getURL: (p) => origin + p, getManifest: () => ({ version: '2.3.0' }),
      onInstalled: event('installed'), onStartup: event('startup'), onMessage: event('message'),
      ...(native ? { sendNativeMessage: async (host, message) => { calls.push(['native', host, copy(message)]); return native(message); } } : {})
    },
    storage,
    action: { setIcon: async () => {}, setTitle: async () => {}, setBadgeText: async () => {}, setBadgeBackgroundColor: async () => {} },
    webRequest: { onHeadersReceived: event('headers') },
    tabs: {
      onUpdated: event('updated'), onRemoved: event('removed'), get: async (id) => tabs.get(id),
      create: log('open'), sendMessage: log('toTab')
    },
    cookies: { onChanged: event('cookie'), getAll: async (q) => { calls.push(['cookies', copy(q)]); return [{ name: 'a', value: '1' }]; },
      getAllCookieStores: async () => [{ id: '0', tabIds: [5] }, { id: '1', tabIds: [9] }] },
    contextMenus: { removeAll: async () => {}, create: (m) => calls.push(['menu', m.id]), onClicked: event('menu') },
    permissions: { onAdded: event('allowed'), onRemoved: event('disallowed') },
    declarativeNetRequest: { updateSessionRules: log('rules') },
    downloads: {
      onCreated: event('download'), download: async (o) => { calls.push(['browser', o.url]); return 1; },
      pause: log('pause'), resume: log('resume'), cancel: log('cancel'), erase: log('erase')
    }
  };
  async function fetch(address, options = {}) {
    if (!app) throw new TypeError('offline');
    const path = address.split('/api/v1')[1];
    calls.push(['http', path, options.body ? JSON.parse(options.body) : undefined]);
    return app(path, options);
  }
  vm.runInNewContext(worker, { chrome, fetch, URL, AbortController, AbortSignal, TextEncoder, crypto, setTimeout, clearTimeout, navigator: { userAgent: 'test' } });
  const emit = (name, ...args) => Promise.all(listeners[name].map((fn) => fn(...args)));
  return {
    calls, storage, emit, named: (n) => calls.filter(([c]) => c === n),
    send: (data, sender = POPUP) => new Promise((resolve) => listeners.message[0](data, sender, (r) => resolve(copy(r)))),
    found: (url, extra = {}) => emit('headers', { tabId: 5, url, type: 'xmlhttprequest', method: 'GET', statusCode: 200,
      initiator: 'https://player.test', responseHeaders: [{ name: 'Content-Type', value: 'application/vnd.apple.mpegurl' }], ...extra })
  };
}
const running = async () => ({ ok: true, json: async () => ({ app: 'DownloadMaster', version: '2.0.0', interceptEnabled: true, fileTypes: ['zip'] }) });
const urls = async (w) => (await w.send({ type: 'getStreams', tabId: 5 })).streams.map((s) => s.url.split('/').pop() + (s.earlier ? '*' : ''));

// ---- streams ------------------------------------------------------------------------------------

test('streams found at the same moment are all kept', async () => {
  const w = setup();
  for (let i = 0; i < 10; i++) w.found(`https://cdn.test/${i}.m3u8`);
  await settle(); await settle(); await settle();
  assert.equal((await urls(w)).length, 10);
});

test('a new document clears the list; downloads, redirects and prerenders do not', async () => {
  const w = setup();
  const page = (extra) => w.found('https://site.test/next', { type: 'main_frame', responseHeaders: [], ...extra });
  w.found('https://cdn.test/a.m3u8');
  page({ statusCode: 302 });
  page({ statusCode: 204 });
  page({ documentLifecycle: 'prerender' });
  page({ responseHeaders: [{ name: 'content-disposition', value: 'attachment; filename=x.zip' }] });
  await settle(); await settle();
  assert.deepEqual(await urls(w), ['a.m3u8']);
  page();
  await settle();
  assert.deepEqual(await urls(w), []);
});

test('streams of the new page survive the address change that follows it', async () => {
  const w = setup();
  w.found('https://site.test/next', { type: 'main_frame', responseHeaders: [] });
  w.found('https://cdn.test/a.m3u8');
  w.emit('updated', 5, { url: 'https://site.test/next' });
  await settle();
  assert.deepEqual(await urls(w), ['a.m3u8']);
});

test('a jump inside the page changes nothing; another view marks older finds', async () => {
  const w = setup();
  w.found('https://site.test/watch', { type: 'main_frame', responseHeaders: [] });
  w.found('https://cdn.test/a.m3u8');
  w.emit('updated', 5, { url: 'https://site.test/watch#comments' });
  await settle();
  assert.deepEqual(await urls(w), ['a.m3u8']);
  w.emit('updated', 5, { url: 'https://site.test/watch/2' });
  w.found('https://cdn.test/b.m3u8');
  await settle();
  assert.deepEqual(await urls(w), ['b.m3u8', 'a.m3u8*']);
  w.found('https://cdn.test/a.m3u8');
  await settle();
  assert.deepEqual(await urls(w), ['a.m3u8', 'b.m3u8'], 'playing it again makes it current');
});

test('errors, preflights, ignored hosts and our own requests are not listed', async () => {
  const w = setup();
  w.found('https://cdn.test/404.m3u8', { statusCode: 404 });
  w.found('https://cdn.test/options.m3u8', { method: 'OPTIONS' });
  w.found('https://r1.googlevideo.com/x.m3u8');
  w.found('https://cdn.test/own.m3u8', { initiator: 'chrome-extension://abcdef' });
  await settle();
  assert.deepEqual(await urls(w), []);
});

// ---- messages -----------------------------------------------------------------------------------

test('a content script cannot act for another tab or start the app', async () => {
  const w = setup();
  w.found('https://cdn.test/a.m3u8');
  await settle();
  const page = { url: 'https://evil.test/', tab: { id: 8, url: 'https://evil.test/' } };
  assert.deepEqual((await w.send({ type: 'getStreams', tabId: 5 }, page)).streams, []);
  assert.equal((await w.send({ type: 'startApp' }, page)).ok, false);
  for (const stream of [null, { type: 'hls', url: 'file:///etc/passwd' }, { type: 'page', url: 'https://x.test/' }]) {
    assert.equal((await w.send({ type: 'sendStream', stream }, page)).ok, false);
  }
});

test('the downloader job carries the site that asked for the stream', async () => {
  const w = setup();
  w.found('https://cdn.test/a.m3u8');
  await settle();
  const { streams: [stream] } = await w.send({ type: 'getStreams', tabId: 5 });
  const reply = await w.send({ type: 'sendStream', browser: true, tabId: 5, stream, pageUrl: 'https://site.test/watch', pageTitle: 'My film' });
  assert.equal(reply.downloader, true);
  const [, { url, index }] = w.named('open')[0];
  assert.equal(index, 3);
  assert.ok(!url.includes('cdn.test'), 'the address stays out of the tab URL');
  const job = w.storage.session.data[`job:${url.split('#')[1]}`];
  assert.equal(job.url, 'https://cdn.test/a.m3u8');
  assert.equal(job.referrer, 'https://player.test');
  assert.equal(job.title, 'My film');
});

test('ignored hosts and private windows have no browser stream download', async () => {
  const w = setup();
  assert.match((await w.send({ type: 'downloadLink', url: 'https://manifest.googlevideo.com/x.m3u8' })).error, /can't be saved/);
  const tab = { id: 9, incognito: true, url: 'https://site.test/' };
  assert.match((await w.send({ type: 'sendStream', stream: { type: 'hls', url: 'https://cdn.test/a.m3u8' } }, { url: 'https://site.test/', tab })).error, /private window/);
});

test('cookies come from the private window the video is in', async () => {
  const w = setup({ app: running });
  const tab = { id: 9, incognito: true, url: 'https://site.test/' };
  await w.send({ type: 'sendPage', pageUrl: 'https://site.test/' }, { url: 'https://site.test/', tab });
  assert.deepEqual(w.named('cookies')[0][1], { url: 'https://site.test/', storeId: '1' });
});

// ---- right-click menu ---------------------------------------------------------------------------

test('menu items are created once per install', async () => {
  const w = setup();
  await w.emit('installed');
  await settle();
  assert.deepEqual(w.named('menu').map((c) => c[1]), ['link', 'media']);
});

test('menu: the browser downloads when the app is closed, the app when it runs', async () => {
  const tab = { id: 5, url: 'https://site.test/' };
  const click = async (w, info) => { w.emit('menu', info, tab); await settle(); };
  const off = setup();
  await click(off, { menuItemId: 'link', linkUrl: 'https://x.test/a.zip' });
  await click(off, { menuItemId: 'media', mediaType: 'image', srcUrl: 'https://x.test/b.png' });
  await click(off, { menuItemId: 'link', linkUrl: 'https://x.test/c.m3u8' });
  assert.deepEqual(off.named('browser').map((c) => c[1]), ['https://x.test/a.zip', 'https://x.test/b.png']);
  assert.equal(off.named('open').length, 1);

  const on = setup({ app: running });
  await click(on, { menuItemId: 'link', linkUrl: 'https://x.test/a.zip', pageUrl: 'https://site.test/' });
  await click(on, { menuItemId: 'media', mediaType: 'video', srcUrl: 'https://x.test/c.m3u8' });
  assert.deepEqual(on.named('http').map((c) => c[1]).filter((p) => !p.startsWith('/status')), ['/download', '/media-stream']);
  assert.equal(on.named('browser').length, 0);

  const blob = setup();
  await click(blob, { menuItemId: 'media', mediaType: 'video', srcUrl: 'blob:https://x.test/1' });
  assert.match(blob.named('toTab')[0][2].text, /no direct address/);
});

// ---- handing downloads over ---------------------------------------------------------------------

test('downloads a stopped worker left paused are put right on the next start', async () => {
  const w = setup({ session: { 'handoff:3': 'offered', 'handoff:4': 'accepted' } });
  await settle();
  assert.deepEqual(w.calls, [['resume', 3], ['cancel', 4], ['erase', { id: 4 }]]);
  assert.deepEqual(Object.keys(w.storage.session.data), []);
});

test('a hand-over leaves no note behind, and private downloads stay in the browser', async () => {
  const w = setup({ app: running });
  await w.emit('download', { id: 7, state: 'in_progress', url: 'https://x.test/a.zip' });
  assert.deepEqual(w.named('cancel'), [['cancel', 7]]);
  assert.deepEqual(Object.keys(w.storage.session.data), []);
  await w.emit('download', { id: 8, state: 'in_progress', url: 'https://x.test/a.zip', incognito: true });
  assert.equal(w.named('pause').length, 1);
});

// ---- native helper -----------------------------------------------------------------------------------

const statusBody = { app: 'DownloadMaster', version: '2.0.0', interceptEnabled: true, fileTypes: [] };

test('the native helper is not used unless it is turned on', async () => {
  const w = setup({ native: (m) => ({ id: m.id, status: 200, body: statusBody }) });
  assert.equal((await w.send({ type: 'status' })).status, null);
  assert.equal(w.named('native').length, 0);
});

test('the native helper carries status and requests when the local address fails', async () => {
  const w = setup({ local: { nativeBridge: true }, native: (m) => ({ id: m.id, status: 200, body: m.method === 'GET' ? statusBody : { accepted: true } }) });
  assert.equal((await w.send({ type: 'status' })).status.version, '2.0.0');
  await w.send({ type: 'sendPage', tabId: 5, pageUrl: 'https://site.test/watch' });
  const sent = w.named('native');
  assert.ok(sent.every(([, host]) => host === 'com.downloadmaster.bridge'));
  assert.deepEqual(sent[0][2], { id: 1, method: 'GET', path: '/status?ext=2.3.0&from=chrome-extension%3A%2F%2Fabcdef' });
  const { id, method, path, body } = sent.at(-1)[2];
  assert.deepEqual([id, method, path, body.streamType], [3, 'POST', '/media-stream', 'page']);
});

test('the local address wins while it works, so nothing is sent twice', async () => {
  const w = setup({ local: { nativeBridge: true }, app: running, native: () => { throw new Error('must not be used'); } });
  await w.send({ type: 'sendPage', tabId: 5, pageUrl: 'https://site.test/watch' });
  assert.equal(w.named('native').length, 0);
});

test('native helper errors: closed app, refusal, wrong id, too large', async () => {
  const closed = setup({ local: { nativeBridge: true }, native: (m) => ({ id: m.id, status: 0 }) });
  assert.equal((await closed.send({ type: 'status' })).status, null);

  const refuses = setup({ local: { nativeBridge: true }, native: (m) => (m.method === 'GET' ? { id: m.id, status: 200, body: statusBody } : { id: m.id, status: 409, body: { error: 'Not now' } }) });
  assert.equal((await refuses.send({ type: 'sendPage', tabId: 5, pageUrl: 'https://site.test/' })).error, 'Not now');
  assert.match((await refuses.send({ type: 'sendPage', tabId: 5, pageUrl: `https://site.test/${'x'.repeat(1100000)}` })).error, /too large/);

  const confused = setup({ local: { nativeBridge: true }, native: () => ({ id: 99, status: 200, body: statusBody }) });
  assert.equal((await confused.send({ type: 'status' })).status, null);
});

test('a missing host shows the command to run, with the id only where it varies', async () => {
  const options = { local: { nativeBridge: true } };
  const chrome = setup({ ...options, native: () => { throw new Error('Specified native messaging host not found.'); } });
  assert.deepEqual((await chrome.send({ type: 'status' })).link,
    { problem: 'missing', command: 'downloadmaster-cli native-host install --extension-id abcdef' });
  const firefox = setup({ ...options, origin: 'moz-extension://1-2-3/', native: () => { throw new Error('No such native application com.downloadmaster.bridge'); } });
  assert.equal((await firefox.send({ type: 'status' }, { url: 'moz-extension://1-2-3/popup/popup.html' })).link.command, 'downloadmaster-cli native-host install');
});

test('Start DownloadMaster asks the host and waits for the app', async () => {
  let started = false;
  const w = setup({ local: { nativeBridge: true }, native: (m) => {
    if (m.method === 'START') { started = true; return { id: m.id, status: 200 }; }
    return { id: m.id, status: started ? 200 : 0, body: started ? statusBody : undefined };
  } });
  assert.deepEqual(await w.send({ type: 'startApp' }), { ok: true });
  assert.deepEqual(w.named('native')[0][2], { id: 1, method: 'START' });
});

test('allowing or removing the permission switches the native helper', async () => {
  const w = setup();
  await w.emit('allowed', { permissions: ['nativeMessaging'] });
  await settle();
  assert.equal(w.storage.local.data.nativeBridge, true);
  await w.emit('disallowed', { permissions: ['nativeMessaging'] });
  await settle();
  assert.equal(w.storage.local.data.nativeBridge, false);
});
