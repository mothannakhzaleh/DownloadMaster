// scripts/publish-chrome.mjs against a pretend Chrome Web Store. Nothing is sent anywhere.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const load = () => import('../../scripts/publish-chrome.mjs');

const provider = 'projects/123/locations/global/workloadIdentityPools/github/providers/downloadmaster';
const signIn = { provider, serviceAccount: 'store-upload@x-y.iam.gserviceaccount.com', requestUrl: 'https://token.actions.test/id?api-version=2', requestToken: 'gh-request' };
const extensionId = 'abcdefghijklmnopabcdefghijklmnop';
const revision = (state, crxVersion) => ({ state, distributionChannels: [{ deployPercentage: 100, crxVersion }] });

async function run({ status = [{}], upload = { uploadState: 'SUCCEEDED' }, result = { state: 'PENDING_REVIEW' }, httpStatus = 200, ...options } = {}) {
  const calls = [];
  const fetcher = async (url, { method = 'GET', headers = {}, body } = {}) => {
    const name = url.includes('actions.test') ? 'identity' : url.includes('sts.') ? 'exchange' : url.split(':').pop();
    calls.push({ name, url, method, headers, body });
    const answer = name === 'identity' ? { value: 'gh-jwt' } : name === 'exchange' ? { access_token: 'fed' } : name === 'generateAccessToken' ? { accessToken: 'tok' } : name === 'fetchStatus' ? (status.length > 1 ? status.shift() : status[0]) : name === 'upload' ? upload : result;
    const code = name === 'upload' ? httpStatus : 200;
    return { ok: code === 200, status: code, text: async () => JSON.stringify(answer) };
  };
  const { publish } = await load();
  const outcome = await publish({
    zip: Buffer.from('zip'), version: '2.4.0', signIn,
    publisherId: 'pub-1', extensionId, fetcher, wait: async () => {}, ...options
  }).then((message) => ({ message }), (error) => ({ error: error.message }));
  return { ...outcome, calls, names: calls.map((c) => c.name) };
}

test('uploads a newer version and submits it, signed in as the service account', async () => {
  const { message, calls, names } = await run({ status: [{ publishedItemRevisionStatus: revision('PUBLISHED', '2.3.0') }] });
  assert.match(message, /Submitted 2\.4\.0/);
  assert.deepEqual(names, ['identity', 'exchange', 'generateAccessToken', 'fetchStatus', 'upload', 'publish']);
  assert.equal(new URL(calls[0].url).searchParams.get('audience'), `https://iam.googleapis.com/${provider}`);
  assert.equal(calls[0].headers.Authorization, 'Bearer gh-request');
  const exchange = JSON.parse(calls[1].body);
  assert.deepEqual([exchange.audience, exchange.subjectToken], [`//iam.googleapis.com/${provider}`, 'gh-jwt']);
  assert.match(calls[2].url, /serviceAccounts\/store-upload@x-y\.iam\.gserviceaccount\.com:generateAccessToken$/);
  assert.equal(calls[2].headers.Authorization, 'Bearer fed');
  assert.deepEqual(JSON.parse(calls[2].body).scope, ['https://www.googleapis.com/auth/chromewebstore']);
  assert.equal(calls[4].url, `https://chromewebstore.googleapis.com/upload/v2/publishers/pub-1/items/${extensionId}:upload`);
  assert.equal(calls[5].url, `https://chromewebstore.googleapis.com/v2/publishers/pub-1/items/${extensionId}:publish`);
  assert.equal(calls[4].headers.Authorization, 'Bearer tok');
});

test('leaves the store alone when it has this version, or a review is running', async () => {
  for (const status of [{ publishedItemRevisionStatus: revision('PUBLISHED', '2.4.0') }, { publishedItemRevisionStatus: revision('PUBLISHED', '2.10.0') },
    { publishedItemRevisionStatus: revision('PUBLISHED', '2.2.0'), submittedItemRevisionStatus: revision('PENDING_REVIEW', '2.3.0') }]) {
    const { message, names } = await run({ status: [status] });
    assert.match(message, /Nothing to do|still in review/);
    assert.deepEqual(names, ['identity', 'exchange', 'generateAccessToken', 'fetchStatus']);
  }
});

test('waits for slow uploads, can stop at a draft', async () => {
  const slow = await run({ upload: { uploadState: 'IN_PROGRESS' }, status: [{}, { lastAsyncUploadState: 'IN_PROGRESS' }, { lastAsyncUploadState: 'SUCCEEDED' }], uploadOnly: true });
  assert.match(slow.message, /draft/);
  assert.ok(!slow.names.includes('publish'));
});

test('failures are errors and never submit', async () => {
  for (const options of [{ upload: { uploadState: 'FAILED' } }, { httpStatus: 403, upload: { error: { message: 'no access' } } }, { status: [{ takenDown: true }] },
    { extensionId: 'x' }, { publisherId: '../x' }, { signIn: {} }, { signIn: { ...signIn, requestUrl: '' } }, { signIn: { ...signIn, serviceAccount: 'x@evil.test/' } }]) {
    const { error, names } = await run(options);
    assert.ok(error, JSON.stringify(options));
    assert.ok(!names.includes('publish'));
    assert.ok(!/gh-jwt|gh-request|\btok\b|\bfed\b/.test(error));
  }
  assert.match((await run({ httpStatus: 403, upload: { error: { message: 'no access' } } })).error, /403.*no access/);
});
