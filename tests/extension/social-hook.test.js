// social-hook.js in an imitation page: Facebook streams its answers in lines, often aborts them before
// they end, and keeps the HTML itself loading for a long time.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const read = (f) => fs.readFileSync(require.resolve(`../../src/browser-extension/${f}`), 'utf8');
const video = (id) => JSON.stringify({ data: { node: { __typename: 'Video', id, videoDeliveryResponseFragment: { videoDeliveryResponseResult: { progressive_urls: [
  { progressive_url: `https://video.xx.fbcdn.net/o1/${id}-sd.mp4`, metadata: { quality: 'SD' } }, { progressive_url: `https://video.xx.fbcdn.net/o1/${id}-hd.mp4`, metadata: { quality: 'HD' } }] } } } } });

function page({ fetchBody } = {}) {
  const posted = [];
  const listeners = {};
  const scripts = [];
  let mutated = () => {};
  class XMLHttpRequest extends EventTarget {
    constructor() { super(); this.responseType = ''; this.responseText = ''; }
    open() {}
    send() {}
  }
  const document = {
    readyState: 'loading',
    querySelectorAll: () => scripts,
    addEventListener: (type, f) => { listeners[type] = f; }
  };
  const context = {
    XMLHttpRequest, document, URL, TextDecoder, setTimeout, clearTimeout,
    location: { hostname: 'www.facebook.com', origin: 'https://www.facebook.com', href: 'https://www.facebook.com/' },
    MutationObserver: class { constructor(f) { mutated = f; } observe() {} disconnect() { mutated = () => {}; } },
    fetch: async () => new Response(fetchBody),
    addEventListener: (type, f) => { listeners[type] = f; },
    postMessage: (data) => posted.push(...data.items.map((i) => `${i.id}:${i.files[0].versions.map((v) => v.quality)}`))
  };
  context.window = context.top = context;
  vm.createContext(context);
  vm.runInContext(read('social-parse.js'), context);
  vm.runInContext(read('social-hook.js'), context);
  const realWindow = vm.runInContext('window', context); // node hands scripts a wrapper, not the object itself
  const control = (on) => listeners.message({ source: realWindow, data: { source: 'downloadmaster-social-control', on } });
  return { context, posted, scripts, control, listeners, mutate: () => mutated() };
}

test('reads each finished line of a streamed answer, even when it is aborted', () => {
  const { context, posted, control } = page();
  control(true);
  const xhr = new context.XMLHttpRequest();
  xhr.open('POST', '/api/graphql/');
  xhr.send();
  const [first, second] = [video('1000001'), video('1000002')];
  const step = (text, type = 'progress') => { xhr.responseText = text; xhr.dispatchEvent(new Event(type)); };
  step(first.slice(0, 90));
  assert.deepEqual(posted, []);
  step(`${first}\r\n${second.slice(0, 50)}`);
  assert.deepEqual(posted, ['1000001:HD,SD']);
  step(`${first}\r\n${second}\r\n`);
  step('', 'abort');
  assert.deepEqual(posted, ['1000001:HD,SD', '1000002:HD,SD']);
});

test('an answer that ends normally is read once, with its last line', async () => {
  const { context, posted, control } = page({ fetchBody: `${video('1000003')}\n${video('1000004')}` });
  control(true);
  const xhr = new context.XMLHttpRequest();
  xhr.open('POST', '/api/graphql/');
  xhr.send();
  xhr.responseText = `${video('1000001')}\n${video('1000002')}`;
  for (const type of ['progress', 'load']) xhr.dispatchEvent(new Event(type));
  assert.deepEqual(posted.splice(0), ['1000001:HD,SD', '1000002:HD,SD']);
  assert.ok(await (await context.fetch('/api/graphql/')).text(), 'the page still gets its answer');
  await new Promise((r) => setTimeout(r, 30));
  assert.deepEqual(posted, ['1000003:HD,SD', '1000004:HD,SD']);
});

test('embedded data is read while the page still loads; a script cut in half waits', async () => {
  const { posted, scripts, control, listeners, mutate } = page();
  const script = (text, more) => ({ textContent: text, isConnected: true, nextSibling: null, parentNode: { nextSibling: more ? {} : null } });
  const half = script(video('1000002').slice(0, 60), false);
  scripts.push(script(video('1000001'), true), half);
  mutate();
  await new Promise((r) => setTimeout(r, 350));
  control(true); // what was found before social.js was ready is handed over now
  assert.deepEqual(posted, ['1000001:HD,SD']);
  half.textContent = video('1000002');
  listeners.DOMContentLoaded();
  assert.deepEqual(posted, ['1000001:HD,SD', '1000002:HD,SD']);
});

test('switched off it reads nothing', () => {
  const { context, posted, control } = page();
  control(false);
  const xhr = new context.XMLHttpRequest();
  xhr.open('POST', '/api/graphql/');
  xhr.send();
  xhr.responseText = video('1000001');
  xhr.dispatchEvent(new Event('load'));
  assert.deepEqual(posted, []);
});
