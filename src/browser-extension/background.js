// DownloadMaster browser extension — service worker.
// 1. Hands browser downloads to the desktop app (with cookies, referrer and user agent).
// 2. Sniffs HLS / DASH / MP4 streams per tab for the in-page "Download" button and the popup.
// 3. Without the app: files go to the browser's downloads, HLS / DASH to the downloader tab.
// The app listens on 127.0.0.1:45780. If it isn't running, the browser keeps the download. When the user
// turned the native helper on, the native messaging host is tried after the local address fails.

const API = 'http://127.0.0.1:45780/api/v1';
const NATIVE_HOST = 'com.downloadmaster.bridge';
const NATIVE_MAX_BYTES = 1024 * 1024; // the host refuses anything larger
const DEFAULTS = { interceptEnabled: true, videoButton: true, socialButton: true, minSizeMB: 1, nativeBridge: false };
const MIN_DIRECT_MEDIA_BYTES = 2 * 1024 * 1024;
const MAX_STREAMS_PER_TAB = 25;
// Sites whose video requests are useless on their own; the "whole page" option (yt-dlp) handles them.
const IGNORED_MEDIA_HOSTS = [/\.googlevideo\.com$/i, /\.fbcdn\.net$/i, /\.cdninstagram\.com$/i];

let statusCache = { at: 0, value: null };
let transport = null;   // how the app last answered: 'http', 'native' or null
let nativeProblem = ''; // 'missing' when the native host isn't registered

// ---- helpers ---------------------------------------------------------------------------------

async function getSettings() {
  return { ...DEFAULTS, ...(await chrome.storage.local.get(DEFAULTS)) };
}

async function httpStatus(path) {
  const controller = new AbortController();
  const timer = setTimeout(() => controller.abort(), 1200);
  try {
    const response = await fetch(`${API}${path}`, { signal: controller.signal, cache: 'no-store' });
    return response.ok ? await response.json() : null;
  } catch {
    return null; // app not running, or the address is blocked
  } finally {
    clearTimeout(timer);
  }
}

/** One command to the native messaging host: resolves to { id, status, body, error }. */
let nativeId = 0;
async function nativeRequest(message, timeoutMs = 10000) {
  if (!chrome.runtime.sendNativeMessage) throw new Error('The native helper is not allowed yet. Turn it on again in the popup.');
  const id = ++nativeId;
  const request = { id, ...message };
  if (new TextEncoder().encode(JSON.stringify(request)).length > NATIVE_MAX_BYTES) {
    throw new Error('This is too large to send to DownloadMaster.');
  }
  let timer;
  try {
    const reply = await Promise.race([
      chrome.runtime.sendNativeMessage(NATIVE_HOST, request),
      new Promise((_, reject) => { timer = setTimeout(() => reject(new Error('The native helper did not answer.')), timeoutMs); })
    ]);
    nativeProblem = '';
    if (reply?.id !== id) throw new Error('The native helper sent an unexpected answer.');
    return reply;
  } catch (error) {
    // Chrome: "Specified native messaging host not found." / "Access to the ... host is forbidden."
    // Firefox: "No such native application com.downloadmaster.bridge"
    if (/host not found|forbidden|no such native application/i.test(String(error?.message))) nativeProblem = 'missing';
    throw error;
  } finally {
    clearTimeout(timer);
  }
}

async function nativeStatus(path) {
  if (!(await getSettings()).nativeBridge) return null;
  try {
    const reply = await nativeRequest({ method: 'GET', path }, 4000);
    return reply.status === 200 ? reply.body : null;
  } catch {
    return null;
  }
}

async function getStatus(force = false) {
  if (!force && Date.now() - statusCache.at < 4000) return statusCache.value;

  // "from": Chrome sends no Origin with this request, and the app wants to know which extension it talks to.
  const from = chrome.runtime.getURL('').replace(/\/$/, '');
  const path = `/status?ext=${encodeURIComponent(chrome.runtime.getManifest().version)}&from=${encodeURIComponent(from)}`;
  const isApp = (json) => json?.app === 'DownloadMaster';
  let value = await httpStatus(path);
  let via = 'http';
  if (!isApp(value)) {
    value = await nativeStatus(path);
    via = 'native';
  }
  if (!isApp(value)) value = via = null;

  transport = via;
  statusCache = { at: Date.now(), value };
  updateActionIcon(value);
  return value;
}

async function startApp() {
  const reply = await nativeRequest({ method: 'START' }, 30000);
  if (reply.status !== 200) throw new Error(reply.error || 'DownloadMaster could not be started.');
  for (let i = 0; i < 15; i++) {
    if (await getStatus(true)) return { ok: true };
    await new Promise((resolve) => setTimeout(resolve, 1000));
  }
  throw new Error('DownloadMaster was started but does not answer yet.');
}

function updateActionIcon(status) {
  const suffix = status ? '' : '-off';
  chrome.action.setIcon({
    path: {
      16: `icons/icon16${suffix}.png`,
      32: `icons/icon32${suffix}.png`,
      48: `icons/icon48${suffix}.png`,
      128: `icons/icon128${suffix}.png`
    }
  }).catch(() => {});
  chrome.action.setTitle({
    title: status ? 'DownloadMaster — connected' : 'DownloadMaster — browser mode'
  }).catch(() => {});
}

/** Cookies the browser would send to this address. tab picks the right jar for private windows and containers. */
async function cookieHeader(url, tab) {
  try {
    const query = { url };
    if (tab?.cookieStoreId) query.storeId = tab.cookieStoreId;
    else if (tab?.incognito) {
      const store = (await chrome.cookies.getAllCookieStores()).find((s) => s.tabIds.includes(tab.id));
      if (!store) return '';
      query.storeId = store.id;
    }
    const cookies = await chrome.cookies.getAll(query);
    return cookies.map((c) => `${c.name}=${c.value}`).join('; ');
  } catch {
    return '';
  }
}

async function post(path, body) {
  // Use the way that answered last; never try both, or the app could get the same download twice.
  if (!transport) await getStatus(true);
  if (transport === 'native') {
    const reply = await nativeRequest({ method: 'POST', path, body });
    if (reply.status >= 200 && reply.status < 300) return reply.body || {};
    throw new Error(reply.body?.error || reply.error
      || (reply.status ? `DownloadMaster answered ${reply.status}` : 'DownloadMaster is not running.'));
  }
  const response = await fetch(`${API}${path}`, {
    signal: AbortSignal.timeout(10000),
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body)
  });
  if (!response.ok) {
    let message = `DownloadMaster answered ${response.status}`;
    try {
      const json = await response.json();
      if (json && json.error) message = json.error;
    } catch {}
    throw new Error(message);
  }
  return response.json().catch(() => ({}));
}

const isHttp = (url) => /^https?:\/\//i.test(url || '');
const isIgnoredHost = (url) => {
  try { return IGNORED_MEDIA_HOSTS.some((re) => re.test(new URL(url).hostname)); } catch { return false; }
};

function fileNameFromUrl(url) {
  try {
    const path = new URL(url).pathname;
    return decodeURIComponent(path.substring(path.lastIndexOf('/') + 1));
  } catch {
    return '';
  }
}

function extensionOf(name) {
  const match = /\.([a-z0-9]{1,9})$/i.exec(name || '');
  return match ? match[1].toLowerCase() : '';
}

function baseName(path) {
  return (path || '').split(/[\\/]/).pop();
}

// ---- 1. download interception ----------------------------------------------------------------

chrome.downloads.onCreated.addListener(async (item) => {
  const url = item.finalUrl || item.url;
  if (!/^https?:/i.test(url)) return;               // blob:, data:, file: stay in the browser
  if (item.byExtensionId === chrome.runtime.id) return; // never intercept our own downloads
  if (item.state && item.state !== 'in_progress') return;
  if (item.incognito) return;                       // private downloads leave no trace in the app

  const settings = await getSettings();
  if (!settings.interceptEnabled) return;

  const status = await getStatus(true);
  if (!status || !status.interceptEnabled) return;  // app closed or interception off → browser keeps it

  const filename = baseName(item.filename) || fileNameFromUrl(url);
  const ext = extensionOf(filename) || extensionOf(fileNameFromUrl(url));
  const size = item.fileSize > 0 ? item.fileSize : item.totalBytes;
  const typeMatch = ext && (status.fileTypes || []).includes(ext);
  const bigEnough = size > 0 && size >= settings.minSizeMB * 1024 * 1024;
  if (!typeMatch && !bigEnough) return;
  if (item.paused) return;

  // The worker can be stopped at any moment: note what is paused so the next start can put it right.
  const note = `handoff:${item.id}`;
  handingOff.add(note);
  try {
    await chrome.storage.session.set({ [note]: 'offered' });
    await handOff(item, { url, filename, size }, note);
  } finally {
    handingOff.delete(note);
    await chrome.storage.session.remove(note).catch(() => {});
  }
});

const handingOff = new Set();

async function handOff(item, { url, filename, size }, note) {
  try {
    await chrome.downloads.pause(item.id);
  } catch {
    return; // already finished or cannot be paused
  }

  const payload = {
    url,
    filename,
    fileSize: size > 0 ? size : 0,
    mimeType: item.mime || '',
    referrer: item.referrer || '',
    userAgent: navigator.userAgent,
    cookies: await cookieHeader(url),
    headers: {}
  };

  try {
    await post('/download', payload);
  } catch {
    // Keep the original request, including its referrer and any existing progress.
    await chrome.downloads.resume(item.id).catch(() => {});
    return;
  }
  await chrome.storage.session.set({ [note]: 'accepted' }).catch(() => {});
  await dropDownload(item.id);
}

const dropDownload = (id) =>
  chrome.downloads.cancel(id).then(() => chrome.downloads.erase({ id })).catch(() => {});

/** Downloads a stopped worker left paused: continue them, or remove them if the app already has them. */
async function recoverHandoffs() {
  const notes = Object.entries(await chrome.storage.session.get(null))
    .filter(([key]) => key.startsWith('handoff:') && !handingOff.has(key));
  for (const [key, state] of notes) {
    const id = Number(key.slice('handoff:'.length));
    if (state === 'accepted') await dropDownload(id);
    else await chrome.downloads.resume(id).catch(() => {});
    await chrome.storage.session.remove(key);
  }
}
recoverHandoffs().catch(() => {});

// ---- 2. media stream sniffer -----------------------------------------------------------------

function streamTypeFor(url, contentType) {
  const type = (contentType || '').toLowerCase();
  let path = '';
  try { path = new URL(url).pathname.toLowerCase(); } catch {}

  if (type.includes('mpegurl') || path.endsWith('.m3u8')) return 'hls';
  if (type.includes('dash+xml') || path.endsWith('.mpd')) return 'dash';
  if (/\.(ts|m4s|m4f|aac)$/.test(path)) return null; // individual segments
  if (/^video\/(mp4|webm|x-matroska|quicktime|ogg)/.test(type)) return 'video';
  if (/^audio\/(mp4|mpeg|webm|ogg|aac|x-m4a)/.test(type)) return 'audio';
  return null;
}

function totalSize(headers) {
  const range = headers['content-range'];
  if (range) {
    const match = /\/(\d+)\s*$/.exec(range);
    if (match) return Number(match[1]);
  }
  return Number(headers['content-length'] || 0);
}

function qualityLabel(url) {
  const match = /(?:^|[^0-9])(2160|1440|1080|720|540|480|360|240|144)p?(?:[^0-9]|$)/i.exec(url);
  return match ? `${match[1]}p` : '';
}

// Everything about one tab is { page, streams } under one key. Requests arrive in bursts, so changes to
// a tab run one after another; without that, two streams found together overwrite each other.
const tabQueues = new Map();
const tabKey = (tabId) => `tab:${tabId}`;

async function loadTab(tabId) {
  const key = tabKey(tabId);
  return (await chrome.storage.session.get(key))[key] || { page: '', streams: [] };
}

function changeTab(tabId, change) {
  const run = (tabQueues.get(tabId) || Promise.resolve()).then(async () => {
    const state = await change(await loadTab(tabId));
    if (!state) return;
    await chrome.storage.session.set({ [tabKey(tabId)]: state });
    const text = state.streams.length ? String(state.streams.length) : '';
    chrome.action.setBadgeBackgroundColor({ tabId, color: '#6366F1' }).catch(() => {});
    chrome.action.setBadgeText({ tabId, text }).catch(() => {});
  });
  const settled = run.catch(() => {}).then(() => { if (tabQueues.get(tabId) === settled) tabQueues.delete(tabId); });
  tabQueues.set(tabId, settled);
  return run;
}

const withoutHash = (url) => (url || '').split('#')[0];

function addStream(tabId, stream) {
  return changeTab(tabId, ({ page, streams }) => {
    const known = streams.find((s) => withoutHash(s.url) === withoutHash(stream.url));
    if (known && !known.earlier) return null;
    const next = [stream, ...streams.filter((s) => s !== known)].slice(0, MAX_STREAMS_PER_TAB);
    chrome.tabs.sendMessage(tabId, { type: 'streamsChanged', count: next.length }).catch(() => {});
    return { page, streams: next };
  });
}

chrome.webRequest.onHeadersReceived.addListener(
  (details) => {
    if (details.tabId < 0 || !isHttp(details.url)) return;
    const initiator = details.initiator || details.originUrl || ''; // Chrome / Firefox
    if (initiator.startsWith(chrome.runtime.getURL('').slice(0, -1))) return; // our own downloader tab

    const headers = {};
    for (const h of details.responseHeaders || []) headers[h.name.toLowerCase()] = h.value || '';
    const ok = details.statusCode >= 200 && details.statusCode < 300;

    if (details.type === 'main_frame') {
      // A new document replaces the old one, except for downloads, empty answers and hidden prerenders.
      const redirect = details.statusCode >= 300 && details.statusCode < 400;
      const stays = redirect || details.statusCode === 204 || details.statusCode === 205
        || /^\s*attachment/i.test(headers['content-disposition'] || '') || details.documentLifecycle === 'prerender';
      if (stays) return;
      changeTab(details.tabId, () => ({ page: details.url, streams: [] })).catch(() => {});
    }
    if (!ok || details.method !== 'GET') return; // error pages and CORS preflights aren't streams

    const contentType = (headers['content-type'] || '').split(';')[0].trim();
    const type = streamTypeFor(details.url, contentType);
    if (!type || isIgnoredHost(details.url)) return;

    const size = totalSize(headers);
    if ((type === 'video' || type === 'audio') && size < MIN_DIRECT_MEDIA_BYTES) return;

    addStream(details.tabId, {
      url: details.url,
      type,
      mime: contentType,
      size: type === 'video' || type === 'audio' ? size : 0, // a playlist's own size says nothing
      quality: qualityLabel(details.url),
      referrer: isHttp(initiator) ? initiator : '',
      seenAt: Date.now()
    }).catch(() => {});
  },
  { urls: ['<all_urls>'], types: ['main_frame', 'xmlhttprequest', 'media', 'other'] },
  ['responseHeaders']
);

chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (!changeInfo.url) return;
  // A new document was already handled when its headers arrived. What is left are address changes made by
  // the page itself: a jump inside the page changes nothing, another "page" makes the old finds older.
  changeTab(tabId, ({ page, streams }) => {
    if (withoutHash(page) === withoutHash(changeInfo.url)) return null;
    return { page: changeInfo.url, streams: streams.map((s) => ({ ...s, earlier: true })) };
  }).catch(() => {});
});

chrome.tabs.onRemoved.addListener((tabId) => {
  changeTab(tabId, async () => { await chrome.storage.session.remove(tabKey(tabId)); return null; }).catch(() => {});
  // The downloader tab removes its own Referer rule; this covers a tab that crashed.
  chrome.declarativeNetRequest?.updateSessionRules?.({ removeRuleIds: [tabId] })?.catch(() => {});
});

// ---- 3. where a download goes: the browser, the downloader tab or the app ---------------------

/**
 * A worker's downloads belong to the normal window: its history and logins. From a private window that
 * would leave traces, so Firefox is told where they belong and other browsers refuse.
 */
function privateOptions(tab) {
  if (!tab?.incognito) return {};
  if (chrome.runtime.getURL('').startsWith('moz-extension:')) return { incognito: true };
  throw new Error("Downloads from a private window would show up in your normal one. Use the browser's own Save as there.");
}

async function downloadInBrowser(rawUrl, tab) {
  const options = privateOptions(tab);
  let url;
  try { url = new URL(rawUrl); } catch {}
  if (!url || !['http:', 'https:'].includes(url.protocol) || url.username || url.password)
    throw new Error('Enter a direct HTTP or HTTPS file link.');
  const type = streamTypeFor(url.href);
  if (type === 'hls' || type === 'dash') return openDownloader({ url: url.href, type });

  const id = await chrome.downloads.download({ url: url.href, conflictAction: 'uniquify', ...options });
  return { ok: true, browser: true, id };
}

/** Opens the tab that downloads an HLS or DASH stream without the app. */
async function openDownloader(stream, tab, pageUrl, pageTitle) {
  if (isIgnoredHost(stream.url)) throw new Error("This site's streams can't be saved in the browser.");
  // Extension pages always open in a normal window, where a private window's logins are missing.
  if (tab?.incognito) throw new Error("Streams from a private window can't be saved in the browser.");

  const jobs = Object.entries(await chrome.storage.session.get(null)).filter(([key]) => key.startsWith('job:'));
  jobs.sort(([, a], [, b]) => b.createdAt - a.createdAt);
  if (jobs.length > 20) await chrome.storage.session.remove(jobs.slice(20).map(([key]) => key));

  const id = crypto.randomUUID();
  await chrome.storage.session.set({
    [`job:${id}`]: {
      url: stream.url,
      type: stream.type,
      title: pageTitle || tab?.title || fileNameFromUrl(stream.url).replace(/\.(m3u8|mpd)$/i, ''),
      referrer: stream.referrer || pageUrl || tab?.url || '',
      createdAt: Date.now()
    }
  });
  await chrome.tabs.create({
    url: chrome.runtime.getURL(`downloader/downloader.html#${id}`),
    ...(tab?.index >= 0 ? { index: tab.index + 1, windowId: tab.windowId } : {})
  });
  return { ok: true, browser: true, downloader: true };
}

// Photos and videos picked with the Instagram / Facebook button (social.js).
const isSocialHost = (host) => /(^|\.)(instagram|facebook)\.com$/i.test(host || '');
const SOCIAL_MEDIA_HOST = /(^|\.)(cdninstagram\.com|fbcdn\.net)$/i;

async function saveMedia(files, tab) {
  let host = '';
  try { host = new URL(tab?.url).hostname; } catch {}
  if (!isSocialHost(host)) throw new Error('Not an Instagram or Facebook tab.');

  // Names and addresses come through the page: only its media servers, only plain names.
  const wanted = (Array.isArray(files) ? files : []).slice(0, 100).flatMap((file) => {
    try {
      const url = new URL(file.url);
      if (url.protocol !== 'https:' || url.port || url.username || url.password || !SOCIAL_MEDIA_HOST.test(url.hostname)) return [];
      const name = String(file.name || '');
      return [{ url: url.href, name: /^[\p{L}\p{N}][\p{L}\p{N}._-]{0,180}\.(jpe?g|png|webp|gif|heic|mp4|mov|webm)$/u.test(name) ? name : '' }];
    } catch {
      return [];
    }
  });
  if (!wanted.length) throw new Error('Nothing to download here.');

  const options = privateOptions(tab);
  let count = 0;
  let problem = null;
  for (const { url, name } of wanted) {
    try {
      await chrome.downloads.download({ url, ...(name ? { filename: name } : {}), conflictAction: 'uniquify', ...options });
      count++;
    } catch (error) {
      problem = error;
    }
  }
  if (!count) throw problem;
  return { ok: true, browser: true, count };
}

async function sendStream(tab, stream, pageUrl, pageTitle) {
  const referrer = pageUrl || tab?.url || '';
  return post('/media-stream', {
    tabId: tab?.id ?? -1,
    pageTitle: pageTitle || tab?.title || '',
    pageUrl: referrer,
    streamUrl: stream.url,
    streamType: stream.type,
    qualityLabel: stream.quality || '',
    fileSize: stream.size || 0,
    cookies: await cookieHeader(stream.url, tab),
    userAgent: navigator.userAgent,
    referrer
  });
}

async function sendPage(tab, pageUrl, pageTitle) {
  const url = pageUrl || tab?.url;
  return post('/media-stream', {
    tabId: tab?.id ?? -1,
    pageTitle: pageTitle || tab?.title || '',
    pageUrl: url,
    streamUrl: url,
    streamType: 'page',
    cookies: await cookieHeader(url, tab),
    userAgent: navigator.userAgent,
    referrer: url
  });
}

// ---- 4. Instagram login for the app ("Sync from browser") -----------------------------------
// The app opens https://www.instagram.com/#downloadmaster-sync; content.js asks for this.
// Chrome 127+ encrypts its cookie database so other programs can't read it, but an extension with
// the cookies permission can. Only Instagram cookies are sent, only to the app on 127.0.0.1, and the
// app accepts them only while its own Sync is waiting.
// If the user still has to log in, the request stays armed for a few minutes and the cookies go out
// as soon as Instagram sets its sessionid cookie.
const SYNC_HASH = '#downloadmaster-sync';
const SYNC_ARM_MS = 3 * 60 * 1000;
const isInstagramHost = (host) => /(^|\.)instagram\.com$/i.test(host || '');

async function syncState() {
  const { igSync } = await chrome.storage.session.get('igSync');
  return igSync || { armedUntil: 0, sentAt: 0 };
}

// Each click in the app opens a new tab, so a new tab id means a new sync.
async function armInstagramSync(tabId) {
  await chrome.storage.session.set({ igSync: { armedUntil: Date.now() + SYNC_ARM_MS, sentAt: 0, tabId } });
  return trySendInstagramCookies();
}

// The tab listener, the cookie listener and content.js can all fire for one click: send once.
let sendingCookies = null;
function trySendInstagramCookies() {
  sendingCookies ??= doSendInstagramCookies().finally(() => { sendingCookies = null; });
  return sendingCookies;
}

async function doSendInstagramCookies() {
  const state = await syncState();
  if (Date.now() > state.armedUntil) return { ok: false, error: 'Click Sync from browser in DownloadMaster first.' };
  if (!(await getStatus(true))) return { ok: false, error: 'DownloadMaster is not running.' };

  const cookies = await chrome.cookies.getAll({ domain: 'instagram.com' });
  if (!cookies.some((c) => c.name === 'sessionid' && c.value)) return { ok: true, loggedIn: false };

  await post('/cookies', {
    domain: 'instagram.com',
    cookies: cookies.map((c) => ({
      name: c.name,
      value: c.value,
      domain: c.domain,
      path: c.path,
      secure: c.secure,
      httpOnly: c.httpOnly,
      hostOnly: c.hostOnly,
      expirationDate: Math.floor(c.expirationDate || 0)
    }))
  });
  await chrome.storage.session.set({ igSync: { armedUntil: 0, sentAt: Date.now(), tabId: state.tabId } });
  return { ok: true, loggedIn: true };
}

// The app opened instagram.com#downloadmaster-sync (seen here even if the page rewrites its URL later).
chrome.tabs.onUpdated.addListener((tabId, changeInfo) => {
  if (!changeInfo.url || !changeInfo.url.includes(SYNC_HASH)) return;
  try {
    if (isInstagramHost(new URL(changeInfo.url).hostname)) armInstagramSync(tabId).catch(() => {});
  } catch {}
});

// Logged in after the tab opened → send right away.
chrome.cookies.onChanged.addListener(({ removed, cookie }) => {
  if (removed || cookie.name !== 'sessionid' || !isInstagramHost(cookie.domain.replace(/^\./, ''))) return;
  trySendInstagramCookies().catch(() => {});
});

async function sendInstagramCookies(tab) {
  const host = tab?.url ? new URL(tab.url).hostname : '';
  if (!isInstagramHost(host)) throw new Error('Not an Instagram tab');

  // Usually the tab listener above already armed (and maybe sent) for this tab: just report.
  const state = await syncState();
  if (state.tabId === tab.id) {
    if (state.sentAt) return { ok: true, loggedIn: true };
    if (Date.now() < state.armedUntil) return trySendInstagramCookies();
  }
  return armInstagramSync(tab.id);
}

// ---- 5. right-click menu ---------------------------------------------------------------------

function createMenus() {
  if (!chrome.contextMenus) return; // Firefox for Android
  chrome.contextMenus.removeAll().then(() => {
    chrome.contextMenus.create({ id: 'link', title: 'Download link with DownloadMaster', contexts: ['link'] });
    chrome.contextMenus.create({ id: 'media', title: 'Download with DownloadMaster', contexts: ['video', 'audio', 'image'] });
  }).catch(() => {});
}

async function downloadFromMenu(info, tab) {
  const url = info.menuItemId === 'link' ? info.linkUrl : info.srcUrl;
  if (!isHttp(url)) {
    throw new Error(info.menuItemId === 'link' ? 'This link does not lead to a file.'
      : 'This has no direct address. Play it, then pick a stream from the DownloadMaster button.');
  }
  if (['video', 'audio'].includes(info.mediaType) && info.menuItemId === 'media' && isIgnoredHost(url)) {
    throw new Error("This site's videos have no usable direct address. Use the page download in the DownloadMaster app.");
  }

  const pageUrl = info.frameUrl || info.pageUrl || tab?.url || '';
  const type = streamTypeFor(url);
  const isStream = type === 'hls' || type === 'dash';
  if (!(await getStatus(true))) {
    if (isStream) await openDownloader({ url, type }, tab, pageUrl);
    else await downloadInBrowser(url, tab);
    return;
  }
  if (isStream) await sendStream(tab, { url, type }, pageUrl);
  else {
    await post('/download', {
      url,
      filename: fileNameFromUrl(url),
      fileSize: 0,
      mimeType: '',
      referrer: pageUrl,
      userAgent: navigator.userAgent,
      cookies: await cookieHeader(url, tab),
      headers: {}
    });
  }
  notice(tab, 'Sent to DownloadMaster');
}

function notice(tab, text) {
  if (tab?.id >= 0) chrome.tabs.sendMessage(tab.id, { type: 'notice', text }, { frameId: 0 }).catch(() => {});
}

chrome.contextMenus?.onClicked.addListener((info, tab) => {
  downloadFromMenu(info, tab).catch((error) => notice(tab, `DownloadMaster: ${error?.message || error}`));
});

// ---- 6. native helper (native messaging), off until the user allows it in the popup --------------------
// The popup can close while the browser asks for the permission, so the answer is picked up here.

chrome.permissions?.onAdded.addListener(({ permissions = [] }) => {
  if (permissions.includes('nativeMessaging')) chrome.storage.local.set({ nativeBridge: true });
});
chrome.permissions?.onRemoved.addListener(({ permissions = [] }) => {
  if (permissions.includes('nativeMessaging')) chrome.storage.local.set({ nativeBridge: false });
});

/** What the popup shows about the native helper: the command that registers the host, when it is missing. */
function linkState(settings) {
  if (!settings.nativeBridge || nativeProblem !== 'missing') return { problem: '', command: '' };
  const command = 'downloadmaster-cli native-host install';
  // Firefox uses the fixed id from the manifest, which the host already knows.
  const firefox = chrome.runtime.getURL('').startsWith('moz-extension:');
  return { problem: 'missing', command: firefox ? command : `${command} --extension-id ${chrome.runtime.id}` };
}

// ---- 7. messages -----------------------------------------------------------------------------

/** Content scripts run inside web pages: take only the fields we know, and only web addresses. */
function checkedStream(stream) {
  if (!stream || !isHttp(stream.url) || !['hls', 'dash', 'video', 'audio'].includes(stream.type)) {
    throw new Error('This stream has no usable address.');
  }
  return {
    url: String(stream.url),
    type: stream.type,
    quality: String(stream.quality || ''),
    size: Number(stream.size) || 0,
    referrer: isHttp(stream.referrer) ? String(stream.referrer) : ''
  };
}

chrome.runtime.onMessage.addListener((message, sender, sendResponse) => {
  (async () => {
    // Only our own pages may act for another tab; a content script always means the tab it is in.
    const ownPage = !!sender.url?.startsWith(chrome.runtime.getURL(''));
    const tabId = ownPage ? message.tabId ?? sender.tab?.id : sender.tab?.id;
    const tab = (ownPage ? null : sender.tab) ?? (tabId != null ? await chrome.tabs.get(tabId).catch(() => null) : null);

    switch (message.type) {
      case 'status': {
        const [status, settings] = await Promise.all([getStatus(true), getSettings()]);
        return { status, settings, link: linkState(settings) };
      }
      case 'getStreams':
        await tabQueues.get(tabId); // finds still being written
        return { streams: tabId != null ? (await loadTab(tabId)).streams : [] };
      case 'startApp':
        if (!ownPage) throw new Error('Use the extension popup.');
        return startApp();
      case 'downloadLink':
        if (sender.url !== chrome.runtime.getURL('popup/popup.html')) throw new Error('Use the extension popup.');
        return downloadInBrowser(message.url);
      case 'sendStream': {
        const stream = checkedStream(message.stream);
        if (message.browser || !(await getStatus(true))) {
          return ['audio', 'video'].includes(stream.type)
            ? downloadInBrowser(stream.url, tab)
            : openDownloader(stream, tab, message.pageUrl, message.pageTitle);
        }
        await sendStream(tab, stream, message.pageUrl, message.pageTitle);
        return { ok: true };
      }
      case 'saveMedia':
        return saveMedia(message.files, sender.tab);
      case 'sendPage':
        if (!(await getStatus(true))) throw new Error('DownloadMaster is not running.');
        await sendPage(tab, message.pageUrl, message.pageTitle);
        return { ok: true };
      case 'syncCookies':
        return await sendInstagramCookies(tab);
      case 'igCollect': {
        // instagram.js forwarding what Instagram's page loaded; the app answers 409 when it isn't
        // waiting for this nonce, which stops the collection in that tab.
        if (!sender.tab || !/^https:\/\/www\.instagram\.com\//.test(sender.tab.url || '')) {
          return { ok: false, error: 'Not an Instagram tab' };
        }
        try {
          await post('/instagram/collect', message.payload);
          return { ok: true };
        } catch (error) {
          return { ok: false, error: String(error?.message || error) };
        }
      }
      default:
        return { ok: false, error: 'Unknown message' };
    }
  })()
    .then(sendResponse)
    .catch((error) => sendResponse({ ok: false, error: String(error?.message || error) }));
  return true; // async response
});

chrome.runtime.onStartup.addListener(() => {
  getStatus(true);
  // No transfer survives a browser restart; free the disk space of any that was cut off.
  navigator.storage?.getDirectory?.()
    .then((root) => root.removeEntry('transfers', { recursive: true }))
    .catch(() => {});
});
chrome.runtime.onInstalled.addListener(() => {
  createMenus();
  getStatus(true);
});
