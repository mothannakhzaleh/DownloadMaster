// instagram.js in a fake tab: once the app says it no longer wants the data, the tab must stay where it is.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const script = fs.readFileSync(require.resolve('../../src/browser-extension/instagram.js'), 'utf8');

/** answers(payload) is what the app replies; time runs a thousand times faster. */
async function collect(path, answers, saved) {
  const session = new Map(saved ? [['downloadmaster-collect', JSON.stringify(saved)]] : []);
  const visited = [];
  const notices = [];
  const element = () => ({ style: {}, set textContent(t) { notices.push(t); } });
  const location = { hash: saved ? '' : '#downloadmaster-collect=abc', pathname: path, search: '', origin: 'https://www.instagram.com', href: `https://www.instagram.com${path}`, assign: (to) => visited.push(to) };
  const window = { addEventListener() {}, scrollTo() {} };
  window.top = window;
  let now = Date.now();
  vm.runInNewContext(script, {
    window, location, history: { replaceState() {} },
    sessionStorage: { getItem: (k) => session.get(k) ?? null, setItem: (k, v) => session.set(k, v), removeItem: (k) => session.delete(k) },
    document: { body: { appendChild() {} }, documentElement: { scrollHeight: 0 }, hidden: false, createElement: element, querySelectorAll: () => [] },
    chrome: { runtime: { sendMessage: async ({ payload }) => answers(payload) } },
    Date: { now: () => now },
    setTimeout: (fn, ms) => setImmediate(() => { now += ms; fn(); })
  });
  await new Promise((r) => setTimeout(r, 200));
  return { visited, notices, active: session.size > 0 };
}

test('a profile collection goes on to the stories while the app wants it', async () => {
  const { visited, active } = await collect('/someone/', () => ({ ok: true }));
  assert.deepEqual([...visited], ['/stories/someone/']);
  assert.equal(active, true);
});

test('when the app stops listening halfway, no stories are opened and nothing stays armed', async () => {
  const { visited, active, notices } = await collect('/someone/', ({ phase }) => (phase === 'hello' ? { ok: true } : { ok: false, error: 'not reading' }));
  assert.deepEqual([...visited], []);
  assert.equal(active, false);
  assert.match(notices.at(-1), /stopped/);
});

test('a refused last batch is not reported as delivered', async () => {
  const { notices } = await collect('/p/abc/', ({ phase }) => ({ ok: phase !== 'done', error: 'closed' }));
  assert.ok(!notices.some((n) => /has the list/.test(n)), notices.join(' / '));
});

test('a collection changed by the page cannot open another site', async () => {
  const state = { nonce: 'abc', target: 'profile', username: 'someone', phase: 'done', highlights: [], doneHighlights: [], tries: {}, startedAt: Date.now() };
  assert.deepEqual([...(await collect('/x/', () => ({ ok: true }), state)).visited], ['https://www.instagram.com/someone/']);
  for (const change of [{ username: '/evil.example' }, { username: '..' }, { username: '' }, { phase: 'highlights', highlights: [{ id: '../../x' }] }, { nonce: null }]) {
    const { visited } = await collect('/x/', () => ({ ok: true }), { ...state, ...change });
    assert.deepEqual([...visited], [], JSON.stringify(change));
  }
});
