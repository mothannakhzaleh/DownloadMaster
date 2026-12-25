// scripts/publish-chrome.mjs against a pretend Chrome Web Store. Nothing is sent anywhere.
'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const { generateKeyPairSync, createVerify } = require('node:crypto');
const load = () => import('../../scripts/publish-chrome.mjs');

const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048, privateKeyEncoding: { type: 'pkcs8', format: 'pem' }, publicKeyEncoding: { type: 'spki', format: 'pem' } });
const extensionId = 'abcdefghijklmnopabcdefghijklmnop';
const revision = (state, crxVersion) => ({ state, distributionChannels: [{ deployPercentage: 100, crxVersion }] });

async function run({ status = [{}], upload = { uploadState: 'SUCCEEDED' }, result = { state: 'PENDING_REVIEW' }, httpStatus = 200, ...options } = {}) {
  const calls = [];
  const fetcher = async (url, { method = 'GET', headers = {}, body } = {}) => {
    const name = url.includes('oauth2') ? 'token' : url.split(':').pop();
    calls.push({ name, url, method, headers, body });
    const answer = name === 'token' ? { access_token: 'tok' } : name === 'fetchStatus' ? (status.length > 1 ? status.shift() : status[0]) : name === 'upload' ? upload : result;
    const code = name === 'upload' ? httpStatus : 200;
    return { ok: code === 200, status: code, text: async () => JSON.stringify(answer) };
  };
  const { publish } = await load();
  const outcome = await publish({
    zip: Buffer.from('zip'), version: '2.4.0', account: { client_email: 'bot@x.iam.gserviceaccount.com', private_key: privateKey },
    publisherId: 'pub-1', extensionId, fetcher, wait: async () => {}, ...options
  }).then((message) => ({ message }), (error) => ({ error: error.message }));
  return { ...outcome, calls, names: calls.map((c) => c.name) };
}

test('uploads a newer version and submits it, signed in as the service account', async () => {
  const { message, calls, names } = await run({ status: [{ publishedItemRevisionStatus: revision('PUBLISHED', '2.3.0') }] });
  assert.match(message, /Submitted 2\.4\.0/);
  assert.deepEqual(names, ['token', 'fetchStatus', 'upload', 'publish']);
  assert.equal(calls[2].url, `https://chromewebstore.googleapis.com/upload/v2/publishers/pub-1/items/${extensionId}:upload`);
  assert.equal(calls[3].url, `https://chromewebstore.googleapis.com/v2/publishers/pub-1/items/${extensionId}:publish`);
  assert.equal(calls[2].headers.Authorization, 'Bearer tok');
  const [head, claims, signature] = calls[0].body.get('assertion').split('.');
  assert.ok(createVerify('RSA-SHA256').update(`${head}.${claims}`).verify(publicKey, signature, 'base64url'));
  assert.equal(JSON.parse(Buffer.from(claims, 'base64url')).scope, 'https://www.googleapis.com/auth/chromewebstore');
});

test('leaves the store alone when it has this version, or a review is running', async () => {
  for (const status of [{ publishedItemRevisionStatus: revision('PUBLISHED', '2.4.0') }, { publishedItemRevisionStatus: revision('PUBLISHED', '2.10.0') },
    { publishedItemRevisionStatus: revision('PUBLISHED', '2.2.0'), submittedItemRevisionStatus: revision('PENDING_REVIEW', '2.3.0') }]) {
    const { message, names } = await run({ status: [status] });
    assert.match(message, /Nothing to do|still in review/);
    assert.deepEqual(names, ['token', 'fetchStatus']);
  }
});

test('waits for slow uploads, can stop at a draft', async () => {
  const slow = await run({ upload: { uploadState: 'IN_PROGRESS' }, status: [{}, { lastAsyncUploadState: 'IN_PROGRESS' }, { lastAsyncUploadState: 'SUCCEEDED' }], uploadOnly: true });
  assert.match(slow.message, /draft/);
  assert.ok(!slow.names.includes('publish'));
});

test('failures are errors and never submit', async () => {
  for (const options of [{ upload: { uploadState: 'FAILED' } }, { httpStatus: 403, upload: { error: { message: 'no access' } } }, { status: [{ takenDown: true }] },
    { extensionId: 'x' }, { publisherId: '../x' }, { account: {} }]) {
    const { error, names } = await run(options);
    assert.ok(error, JSON.stringify(options));
    assert.ok(!names.includes('publish'));
    assert.ok(!error.includes('PRIVATE KEY'));
  }
  assert.match((await run({ httpStatus: 403, upload: { error: { message: 'no access' } } })).error, /403.*no access/);
});
