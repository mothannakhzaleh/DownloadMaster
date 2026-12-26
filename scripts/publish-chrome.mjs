#!/usr/bin/env node
// Uploads the built extension to the Chrome Web Store and sends it to review (Chrome Web Store API v2).
//   node scripts/publish-chrome.mjs <package.zip> <version> [--upload-only]
// Runs in GitHub Actions; there is no key. Environment (nothing secret): CWS_IDENTITY_PROVIDER
// (projects/<number>/locations/global/workloadIdentityPools/<pool>/providers/<provider>), CWS_SERVICE_ACCOUNT (its
// email address), CWS_PUBLISHER_ID, CWS_EXTENSION_ID.
// Set up once as described in docs/chrome-web-store.md. No dependencies.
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

/**
 * Signs in without a key: GitHub vouches for this run with a token, Google trusts it for this repository's store
 * workflow only (workload identity federation), and gives a pass for the service account that ends after minutes.
 */
async function accessToken(fetcher, { provider, serviceAccount, requestUrl, requestToken }) {
  const url = new URL(requestUrl);
  url.searchParams.set('audience', `https://iam.googleapis.com/${provider}`);
  const { value: identity } = await call(fetcher, "GitHub's identity token", url.href, { headers: { Authorization: `Bearer ${requestToken}` } });
  if (!identity) throw new Error('GitHub gave no identity token.');

  const { access_token: federated } = await call(fetcher, 'Google sign-in', 'https://sts.googleapis.com/v1/token', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      grantType: 'urn:ietf:params:oauth:grant-type:token-exchange',
      audience: `//iam.googleapis.com/${provider}`,
      scope: 'https://www.googleapis.com/auth/cloud-platform',
      requestedTokenType: 'urn:ietf:params:oauth:token-type:access_token',
      subjectTokenType: 'urn:ietf:params:oauth:token-type:jwt',
      subjectToken: identity
    })
  });
  if (!federated) throw new Error('Google sign-in gave no access token.');

  const { accessToken: token } = await call(fetcher, 'Acting as the service account',
    `https://iamcredentials.googleapis.com/v1/projects/-/serviceAccounts/${serviceAccount}:generateAccessToken`, {
      method: 'POST',
      headers: { Authorization: `Bearer ${federated}`, 'Content-Type': 'application/json' },
      body: JSON.stringify({ scope: [SCOPE], lifetime: '900s' })
    });
  if (!token) throw new Error('Google gave no access token for the service account.');
  return token;
}

const versionOf = (revision) => (revision?.distributionChannels || []).map((c) => c.crxVersion).sort(compareVersions).pop() || '';

/** Returns a sentence about what happened. Throws when something needs attention. */
export async function publish({ zip, version, signIn, publisherId, extensionId, uploadOnly = false, fetcher = fetch, wait = (ms) => new Promise((r) => setTimeout(r, ms)) }) {
  if (!/^projects\/\d+\/locations\/global\/workloadIdentityPools\/[a-z0-9-]+\/providers\/[a-z0-9-]+$/.test(signIn?.provider)) throw new Error('CWS_IDENTITY_PROVIDER is not the name of a workload identity provider.');
  if (!/^[a-z0-9-]+@[a-z0-9-]+\.iam\.gserviceaccount\.com$/.test(signIn.serviceAccount)) throw new Error('CWS_SERVICE_ACCOUNT is not the email address of a service account.');
  if (!signIn.requestUrl || !signIn.requestToken) throw new Error('GitHub offers no identity token here: the job needs "id-token: write".');
  if (!/^[a-p]{32}$/.test(extensionId)) throw new Error('CWS_EXTENSION_ID must be the 32-letter id of the extension.');
  if (!/^[\w-]+$/.test(publisherId)) throw new Error('CWS_PUBLISHER_ID is not valid.');

  const headers = { Authorization: `Bearer ${await accessToken(fetcher, signIn)}` };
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
  const message = await publish({
    zip: readFileSync(file),
    version,
    signIn: {
      provider: process.env.CWS_IDENTITY_PROVIDER || '',
      serviceAccount: process.env.CWS_SERVICE_ACCOUNT || '',
      requestUrl: process.env.ACTIONS_ID_TOKEN_REQUEST_URL,
      requestToken: process.env.ACTIONS_ID_TOKEN_REQUEST_TOKEN
    },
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
