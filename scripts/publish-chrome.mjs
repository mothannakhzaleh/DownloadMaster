#!/usr/bin/env node
// Uploads the built extension to the Chrome Web Store and sends it to review (Chrome Web Store API v2).
//   node scripts/publish-chrome.mjs <package.zip> <version> [--upload-only]
// Environment: CWS_SERVICE_ACCOUNT (JSON key of a Google service account), CWS_PUBLISHER_ID, CWS_EXTENSION_ID.
// Set up once as described in docs/chrome-web-store.md. No dependencies.
import { createSign } from 'node:crypto';
import { appendFileSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const API = 'https://chromewebstore.googleapis.com';
const SCOPE = 'https://www.googleapis.com/auth/chromewebstore';

export function compareVersions(a, b) {
  const [x, y] = [a, b].map((v) => String(v || '0').split('.').map(Number));
  for (let i = 0; i < 4; i++) if ((x[i] || 0) !== (y[i] || 0)) return (x[i] || 0) - (y[i] || 0);
  return 0;
}

async function call(fetcher, what, url, options) {
  const response = await fetcher(url, { signal: AbortSignal.timeout(120000), ...options });
  const text = await response.text();
  let json = null;
  try { json = JSON.parse(text); } catch {}
  if (!response.ok) throw new Error(`${what} failed (HTTP ${response.status}): ${json?.error?.message || json?.error_description || text.slice(0, 300)}`);
  return json || {};
}

async function accessToken(fetcher, account, now) {
  const encode = (value) => Buffer.from(JSON.stringify(value)).toString('base64url');
  const seconds = Math.floor(now / 1000);
  const audience = 'https://oauth2.googleapis.com/token';
  const unsigned = `${encode({ alg: 'RS256', typ: 'JWT' })}.${encode({ iss: account.client_email, scope: SCOPE, aud: audience, iat: seconds, exp: seconds + 600 })}`;
  const signature = createSign('RSA-SHA256').update(unsigned).sign(account.private_key, 'base64url');
  const { access_token: token } = await call(fetcher, 'Google sign-in', audience, {
    method: 'POST',
    body: new URLSearchParams({ grant_type: 'urn:ietf:params:oauth:grant-type:jwt-bearer', assertion: `${unsigned}.${signature}` })
  });
  if (!token) throw new Error('Google sign-in gave no access token.');
  return token;
}

const versionOf = (revision) => (revision?.distributionChannels || []).map((c) => c.crxVersion).sort(compareVersions).pop() || '';

/** Returns a sentence about what happened. Throws when something needs attention. */
export async function publish({ zip, version, account, publisherId, extensionId, uploadOnly = false, fetcher = fetch, now = Date.now, wait = (ms) => new Promise((r) => setTimeout(r, ms)) }) {
  if (!account?.client_email || !account?.private_key) throw new Error('CWS_SERVICE_ACCOUNT is not the JSON key of a service account.');
  if (!/^[a-p]{32}$/.test(extensionId)) throw new Error('CWS_EXTENSION_ID must be the 32-letter id of the extension.');
  if (!/^[\w-]+$/.test(publisherId)) throw new Error('CWS_PUBLISHER_ID is not valid.');

  const headers = { Authorization: `Bearer ${await accessToken(fetcher, account, now())}` };
  const item = `publishers/${publisherId}/items/${extensionId}`;
  const status = () => call(fetcher, 'Reading the store status', `${API}/v2/${item}:fetchStatus`, { headers });

  const before = await status();
  if (before.takenDown) throw new Error('The store has taken this extension down. Look at the Developer Dashboard first.');
  const live = versionOf(before.publishedItemRevisionStatus);
  if (live && compareVersions(version, live) <= 0) {
    return `Nothing to do: the store already has ${live} (this package is ${version}). Raise "version" in src/browser-extension/manifest.json to publish.`;
  }
  const submitted = before.submittedItemRevisionStatus;
  if (submitted?.state === 'PENDING_REVIEW') {
    // Replacing it would send the extension to the back of the review queue.
    return `Not uploaded: ${versionOf(submitted) || 'another version'} is still in review. Run the "Chrome Web Store" workflow again when it is done, or cancel that review in the Developer Dashboard.`;
  }

  const upload = await call(fetcher, 'Upload', `${API}/upload/v2/${item}:upload`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/zip' },
    body: zip
  });
  let state = upload.uploadState;
  for (let i = 0; state === 'IN_PROGRESS' && i < 60; i++) {
    await wait(5000);
    state = (await status()).lastAsyncUploadState;
  }
  if (state !== 'SUCCEEDED') throw new Error(`The store did not accept the package (${state || 'no state'}). Details are in the Developer Dashboard.`);
  if (uploadOnly) return `Uploaded ${version} as a draft. Submit it in the Developer Dashboard.`;

  const result = await call(fetcher, 'Submitting for review', `${API}/v2/${item}:publish`, {
    method: 'POST',
    headers: { ...headers, 'Content-Type': 'application/json' },
    body: JSON.stringify({ publishType: 'DEFAULT_PUBLISH' })
  });
  if (['REJECTED', 'CANCELLED'].includes(result.state)) throw new Error(`Submitting ${version} ended as ${result.state}.`);
  const warnings = (result.warningInfo?.warnings || []).map((w) => ` Warning: ${w.description || w.reason}`).join('');
  return `Submitted ${version} (${result.state || 'state unknown'}). It goes live by itself once Google approves it.${warnings}`;
}

async function main([file, version, option]) {
  if (!file || !version || (option && option !== '--upload-only')) throw new Error('Usage: publish-chrome.mjs <package.zip> <version> [--upload-only]');
  let account;
  try {
    account = JSON.parse(process.env.CWS_SERVICE_ACCOUNT || '');
  } catch {
    throw new Error('CWS_SERVICE_ACCOUNT is not valid JSON.'); // never print it
  }
  const message = await publish({
    zip: readFileSync(file),
    version,
    account,
    publisherId: process.env.CWS_PUBLISHER_ID || '',
    extensionId: process.env.CWS_EXTENSION_ID || '',
    uploadOnly: !!option
  });
  console.log(message);
  if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, `**Chrome Web Store:** ${message}\n`);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main(process.argv.slice(2)).catch((error) => {
    console.error(process.env.GITHUB_ACTIONS ? `::error::${error.message}` : error.message);
    process.exitCode = 1;
  });
}
