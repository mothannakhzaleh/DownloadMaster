#!/usr/bin/env node
// Builds the unpacked browser extension for Chrome / Edge and for Firefox from src/browser-extension.
//   node scripts/build-extension.mjs [--version 1.2.3] [--out ship/extension]
// Output: <out>/chrome and <out>/firefox. No dependencies.
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SOURCE = path.join(ROOT, 'src', 'browser-extension');

export const FIREFOX_ID = 'downloadmaster@mothannakh';
// 140: data_collection_permissions, which addons.mozilla.org requires. What the code itself uses is older:
// "world": "MAIN" content scripts 128, storage.session 115, declarativeNetRequestWithHostAccess 113.
export const FIREFOX_MIN_VERSION = '140.0';

/** Stores accept 1 to 4 dot-separated numbers up to 65535, without leading zeros. */
export function checkVersion(version) {
  const parts = String(version).split('.');
  const valid = parts.length <= 4 && parts.every((p) => /^(0|[1-9]\d{0,4})$/.test(p) && Number(p) <= 65535);
  if (!valid || parts.every((p) => p === '0')) throw new Error(`'${version}' is not a valid extension version (1 to 4 numbers, like 2.3.0)`);
  return version;
}

export function chromeManifest(source, version = source.version) {
  return { ...source, version: checkVersion(version) };
}

export function firefoxManifest(source, version = source.version) {
  const { minimum_chrome_version: _, background, ...rest } = structuredClone(source);
  return {
    ...rest,
    version: checkVersion(version),
    background: { scripts: [background.service_worker] },
    // Firefox adds upgrade-insecure-requests by default, which would turn the app's http://127.0.0.1
    // address and http:// video servers into https:// ones that don't exist.
    content_security_policy: { extension_pages: "script-src 'self'; object-src 'none'" },
    browser_specific_settings: {
      gecko: {
        id: FIREFOX_ID,
        strict_min_version: FIREFOX_MIN_VERSION,
        // Handing a download to the desktop app sends these out of the browser (to this computer only).
        data_collection_permissions: { required: ['authenticationInfo', 'browsingActivity', 'websiteContent'] }
      }
    }
  };
}

export function build({ version, out = path.join(ROOT, 'ship', 'extension') } = {}) {
  const manifest = JSON.parse(readFileSync(path.join(SOURCE, 'manifest.json'), 'utf8'));
  const targets = { chrome: chromeManifest(manifest, version), firefox: firefoxManifest(manifest, version) };
  for (const [name, content] of Object.entries(targets)) {
    const folder = path.join(out, name);
    rmSync(folder, { recursive: true, force: true });
    mkdirSync(folder, { recursive: true });
    cpSync(SOURCE, folder, { recursive: true, filter: (file) => path.basename(file) !== 'README.md' });
    writeFileSync(path.join(folder, 'manifest.json'), `${JSON.stringify(content, null, 2)}\n`);
  }
  return Object.keys(targets).map((name) => path.join(out, name));
}

function main(args) {
  const options = {};
  for (let i = 0; i < args.length; i++) {
    const [name, inline] = args[i].split(/=(.*)/s);
    if (name !== '--version' && name !== '--out') throw new Error(`Unknown option ${args[i]}`);
    const value = inline ?? args[++i];
    if (!value) throw new Error(`${name} needs a value`);
    options[name.slice(2)] = name === '--out' ? path.resolve(value) : value;
  }
  for (const folder of build(options)) console.log(folder);
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  try {
    main(process.argv.slice(2));
  } catch (error) {
    console.error(error.message);
    process.exitCode = 1;
  }
}
