// Extension popup: connection status, settings, and the current tab's detected streams.
import { formatDuration, formatSize } from '../lib/format.mjs';
import { loadManifest } from '../lib/plan.mjs';
import { fetchManifest } from '../lib/fetch-manifest.mjs';
import { clearReferer, setReferer } from '../lib/referer.mjs';
import { removeLeftovers } from '../lib/storage.mjs';

const $ = (id) => document.getElementById(id);

function streamLabel(stream) {
  const kind = { hls: 'HLS stream', dash: 'DASH stream', video: 'Video file', audio: 'Audio file' }[stream.type] || stream.type;
  return [kind, stream.quality, formatSize(stream.size), stream.earlier && 'found earlier'].filter(Boolean).join(' · ');
}

function showMessage(text, ok) {
  const el = $('message');
  el.textContent = text;
  el.className = `small ${ok ? 'ok' : 'bad'}`;
  el.hidden = false;
}

async function send(message) {
  const response = await chrome.runtime.sendMessage(message);
  if (!response?.ok) throw new Error(response?.error || 'Download failed');
  showMessage(response.downloader ? 'Opened in a new tab.' : response.browser ? 'Started in browser.' : 'Sent to DownloadMaster.', true);
  if (response.browser) refreshDownloads();
}

// The browser owns the transfers. Rebuild the list when the popup reopens without
// keeping a second copy of download URLs or file paths in extension storage.
let refreshVersion = 0;
async function refreshDownloads() {
  const version = ++refreshVersion;
  const list = $('downloads');
  try {
    const [active, recent] = await Promise.all([
      chrome.downloads.search({ state: 'in_progress', limit: 0, orderBy: ['-startTime'] }),
      chrome.downloads.search({ limit: 50, orderBy: ['-startTime'] })
    ]);
    if (version !== refreshVersion) return;
    const own = item => item.byExtensionId === chrome.runtime.id;
    const items = active.filter(own).concat(recent.filter(i => own(i) && i.state !== 'in_progress').slice(0, 5));
    const rows = new Map(Array.from(list.children, row => [Number(row.dataset.id), row]));
    for (const [index, item] of items.entries()) {
      const row = rows.get(item.id) || document.createElement('li');
      rows.delete(item.id);
      row.dataset.id = item.id;
      const running = item.state === 'in_progress';
      const name = item.filename?.split(/[\\/]/).pop() || 'Starting download…';
      const key = JSON.stringify([name, item.state, item.paused, item.canResume, item.exists, item.error]);
      if (row.dataset.key !== key) {
        row.dataset.key = key;
        const title = document.createElement('div');
        title.className = 'label';
        title.textContent = name;
        const actions = document.createElement('div');
        actions.className = 'row muted small';
        actions.append(document.createElement('span'));
        const action = (label, method) => {
          const button = document.createElement('button');
          button.textContent = label;
          button.onclick = async () => {
            button.disabled = true;
            try { await chrome.downloads[method](item.id); }
            catch (error) { showMessage(error.message, false); }
            finally { button.disabled = false; refreshDownloads(); }
          };
          actions.append(button);
        };
        if (running && !item.paused) action('Pause', 'pause');
        if ((item.paused || !running) && item.canResume) action('Resume', 'resume');
        if (running) action('Cancel', 'cancel');
        if (item.state === 'complete' && item.exists) action('Show', 'show');
        row.replaceChildren(title, actions);
        if (running) row.append(document.createElement('progress'));
      }
      const detail = row.querySelector('span');
      if (running) {
        const bar = row.querySelector('progress');
        bar.max = item.totalBytes > 0 ? item.totalBytes : 1;
        if (item.totalBytes > 0) bar.value = item.bytesReceived;
        else bar.removeAttribute('value');
        detail.textContent = (item.paused ? 'Paused · ' : '') + (formatSize(item.bytesReceived) || '0 B')
          + (item.totalBytes > 0 ? ' / ' + formatSize(item.totalBytes) : '');
      } else {
        detail.textContent = item.state === 'complete' ? (item.exists ? 'Complete' : 'Removed')
          : item.error === 'USER_CANCELED' ? 'Canceled' : 'Interrupted · ' + (item.error || 'Unknown error');
      }
      if (list.children[index] !== row) list.insertBefore(row, list.children[index] || null);
    }
    for (const row of rows.values()) row.remove();
    list.hidden = !items.length;
  } catch (error) { showMessage(error.message, false); }
}

// ---- streams of the current tab ------------------------------------------------------------------

const described = new Map(); // manifest address → { text, children } once read

/** Reads a playlist or manifest to show its qualities, length and size instead of just "HLS". */
function describe(stream) {
  if (!described.has(stream.url)) {
    described.set(stream.url, (async () => {
      const children = new Set();
      try {
        const manifest = await loadManifest(stream.url, async (url) => {
          if (url !== stream.url) children.add(url);
          return fetchManifest(url, { cache: 'force-cache', cookies: false, maxBytes: 8 * 1024 * 1024, signal: AbortSignal.timeout(8000) });
        });
        for (const v of manifest.videos) if (v.url) children.add(v.url);
        for (const v of manifest.videos) for (const a of manifest.audiosFor(v.id)) if (a.url) children.add(a.url);
        const plan = await manifest.select(manifest.videos[0].id);
        const heights = [...new Set(manifest.videos.map((v) => v.height).filter(Boolean))];
        const text = [
          heights.length > 3 ? `${heights[0]}p to ${heights.at(-1)}p` : heights.map((h) => `${h}p`).join(', '),
          formatDuration(plan.duration),
          plan.estimatedBytes ? `up to ${formatSize(plan.estimatedBytes)}` : ''
        ].filter(Boolean).join(' · ');
        return { text, children };
      } catch (error) {
        const refused = ['DrmError', 'LiveError'].includes(error.name);
        return { text: refused ? error.message : '', refused, children };
      }
    })());
  }
  return described.get(stream.url);
}

function streamRow(stream, tab, connected) {
  const li = document.createElement('li');
  const text = document.createElement('div');
  const label = document.createElement('div');
  label.className = 'label';
  label.textContent = streamLabel(stream);
  const details = document.createElement('div');
  details.className = 'small';
  const url = document.createElement('div');
  url.className = 'url';
  url.textContent = stream.url.length > 90 ? `${stream.url.slice(0, 87)}...` : stream.url;
  text.append(label, details, url);

  const actions = document.createElement('div');
  actions.className = 'actions';
  const action = (name, browser) => {
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = name;
    button.onclick = () => send({ type: 'sendStream', browser, tabId: tab.id, stream, pageUrl: tab.url, pageTitle: tab.title })
      .catch((error) => showMessage(String(error.message || error), false));
    actions.append(button);
    return button;
  };
  const save = action('Download', true);
  if (connected) action('Send to app', false);
  li.append(text, actions);
  return { li, details, save };
}

const REFERER_RULES = 0x40000000; // far above any tab id, which the downloader tabs use as rule ids

/** Lets the popup read playlists that only answer to the site's own player. */
async function namePlayers(streams) {
  const hosts = new Map(); // site → media servers
  for (const { referrer, url } of streams) {
    if (referrer) hosts.set(referrer, (hosts.get(referrer) || new Set()).add(new URL(url).hostname));
  }
  const tabId = (await chrome.tabs.getCurrent().catch(() => null))?.id ?? -1; // -1: a popup is no tab
  const ids = [...hosts].map((_, i) => REFERER_RULES + i);
  await Promise.all([...hosts].map(([site, servers], i) => setReferer(ids[i], site, tabId, [...servers])));
  return ids;
}

let streamsVersion = 0;
async function showStreams(tab, connected) {
  const version = ++streamsVersion;
  const { streams } = await chrome.runtime.sendMessage({ type: 'getStreams', tabId: tab.id });
  if (version !== streamsVersion) return;
  $('noStreams').hidden = streams.length > 0;
  const rows = new Map(streams.map((stream) => [stream, streamRow(stream, tab, connected)]));
  $('streams').replaceChildren(...[...rows.values()].map((r) => r.li));

  const manifests = streams.filter((s) => s.type === 'hls' || s.type === 'dash').slice(0, 8);
  const rules = await namePlayers(manifests);
  addEventListener('pagehide', () => clearReferer(rules));
  await Promise.all(manifests.map(async (stream) => {
    const { text, refused, children } = await describe(stream);
    if (version !== streamsVersion) return;
    const row = rows.get(stream);
    row.details.textContent = text;
    if (refused) row.save.disabled = true;
    // The qualities of a listed stream need no rows of their own.
    for (const [other, { li }] of rows) if (other !== stream && children.has(other.url)) li.hidden = true;
  }));
  if (version === streamsVersion) await clearReferer(rules);
}

// ---- app connection ------------------------------------------------------------------------------

function showConnection({ status, settings, link }, tab) {
  $('status').textContent = status ? `Connected · app ${status.version}` : 'Browser mode · works without the app';
  $('status').className = status ? 'ok' : 'muted';
  $('offline').hidden = !!status;
  $('appOff').hidden = !status || status.interceptEnabled;
  $('sendPage').hidden = !status || !tab || !/^https?:/i.test(tab.url || '');
  $('nativeBridge').checked = settings.nativeBridge;
  $('hostMissing').hidden = !link?.command;
  $('hostCommand').textContent = link?.command || '';
  $('startApp').hidden = !!status || !settings.nativeBridge || !!link?.command;
}

const NATIVE = { permissions: ['nativeMessaging'] };

async function setNativeBridge(on) {
  if (!on) {
    await chrome.storage.local.set({ nativeBridge: false });
    await chrome.permissions.remove(NATIVE).catch(() => {});
    return;
  }
  // Must be the first thing after the click, or the browser won't show its question.
  const allowed = await chrome.permissions.request(NATIVE);
  await chrome.storage.local.set({ nativeBridge: allowed });
}

async function init() {
  $('downloadForm').onsubmit = async event => {
    event.preventDefault();
    const button = event.currentTarget.querySelector('button');
    button.disabled = true;
    try {
      await send({ type: 'downloadLink', url: $('link').value.trim() });
      $('link').value = '';
    } catch (error) { showMessage(error.message, false); }
    finally { button.disabled = false; }
  };
  refreshDownloads();
  setInterval(refreshDownloads, 1000);
  const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
  const refresh = async () => {
    const state = await chrome.runtime.sendMessage({ type: 'status' });
    if (state.error) throw new Error(state.error);
    showConnection(state, tab);
    return state;
  };
  const { status, settings } = await refresh();

  $('interceptEnabled').checked = settings.interceptEnabled;
  $('videoButton').checked = settings.videoButton;
  $('socialButton').checked = settings.socialButton;
  $('minSizeMB').value = settings.minSizeMB;

  $('nativeBridge').addEventListener('change', async (event) => {
    try {
      await setNativeBridge(event.target.checked);
      await refresh();
    } catch (error) {
      event.target.checked = false;
      showMessage(String(error.message || error), false);
    }
  });
  $('copyCommand').addEventListener('click', async () => {
    await navigator.clipboard.writeText($('hostCommand').textContent);
    $('copyCommand').textContent = 'Copied';
  });
  $('startApp').addEventListener('click', async () => {
    $('startApp').disabled = true;
    showMessage('Starting DownloadMaster…', true);
    try {
      const response = await chrome.runtime.sendMessage({ type: 'startApp' });
      if (!response?.ok) throw new Error(response?.error || 'DownloadMaster could not be started.');
      showMessage('DownloadMaster is running.', true);
    } catch (error) {
      showMessage(String(error.message || error), false);
    }
    $('startApp').disabled = false;
    const state = await refresh();
    if (tab) await showStreams(tab, !!state.status);
  });

  $('interceptEnabled').addEventListener('change', (e) => chrome.storage.local.set({ interceptEnabled: e.target.checked }));
  $('videoButton').addEventListener('change', (e) => chrome.storage.local.set({ videoButton: e.target.checked }));
  $('socialButton').addEventListener('change', (e) => chrome.storage.local.set({ socialButton: e.target.checked }));
  $('minSizeMB').addEventListener('change', (e) => {
    const value = Math.max(0, Number(e.target.value) || 0);
    chrome.storage.local.set({ minSizeMB: value });
  });

  $('sendPage').addEventListener('click', async () => {
    try {
      await send({ type: 'sendPage', tabId: tab.id, pageUrl: tab.url, pageTitle: tab.title });
    } catch (error) {
      showMessage(String(error.message || error), false);
    }
  });

  removeLeftovers().catch(() => {});
  if (!tab) return;
  await showStreams(tab, !!status);
  // Keep the list current while the popup is open.
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'session' && changes[`tab:${tab.id}`]) showStreams(tab, !$('sendPage').hidden).catch(() => {});
  });
}

init().catch((error) => showMessage(String(error.message || error), false));
