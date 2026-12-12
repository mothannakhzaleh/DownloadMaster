// Extension popup: connection status, settings, and the current tab's detected streams.
const $ = (id) => document.getElementById(id);

function formatSize(bytes) {
  if (!bytes) return '';
  const units = ['B', 'KB', 'MB', 'GB'];
  let i = 0;
  let n = bytes;
  while (n >= 1024 && i < units.length - 1) { n /= 1024; i++; }
  return `${n.toFixed(n >= 10 || i === 0 ? 0 : 1)} ${units[i]}`;
}

function streamLabel(stream) {
  const kind = { hls: 'HLS stream', dash: 'DASH stream', video: 'Video file', audio: 'Audio file' }[stream.type] || stream.type;
  return [kind, stream.quality, formatSize(stream.size)].filter(Boolean).join(' · ');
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
  showMessage(response.browser ? 'Started in browser.' : 'Sent to DownloadMaster.', true);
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
  const { status, settings } = await chrome.runtime.sendMessage({ type: 'status' });

  $('status').textContent = status ? `Connected · app ${status.version}` : 'Browser mode · desktop app offline';
  $('status').className = status ? 'ok' : 'muted';
  $('sendPage').hidden = !status;
  $('offline').hidden = !!status;
  $('appOff').hidden = !status || status.interceptEnabled;
  $('sendPage').disabled = !status || !tab || !/^https?:/i.test(tab.url || '');

  $('interceptEnabled').checked = settings.interceptEnabled;
  $('videoButton').checked = settings.videoButton;
  $('minSizeMB').value = settings.minSizeMB;

  $('interceptEnabled').addEventListener('change', (e) => chrome.storage.local.set({ interceptEnabled: e.target.checked }));
  $('videoButton').addEventListener('change', (e) => chrome.storage.local.set({ videoButton: e.target.checked }));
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

  if (!tab) return;
  const { streams } = await chrome.runtime.sendMessage({ type: 'getStreams', tabId: tab.id });
  $('noStreams').hidden = streams.length > 0;
  const list = $('streams');
  for (const stream of streams) {
    const li = document.createElement('li');
    const text = document.createElement('div');
    const label = document.createElement('div');
    label.className = 'label';
    label.textContent = streamLabel(stream);
    const url = document.createElement('div');
    url.className = 'url';
    url.textContent = stream.url.length > 90 ? `${stream.url.slice(0, 87)}...` : stream.url;
    text.append(label, url);

    const button = document.createElement('button');
    button.type = 'button';
    const direct = ['audio', 'video'].includes(stream.type);
    button.textContent = direct ? 'Download' : status ? 'Send' : 'App required';
    button.disabled = !status && !direct;
    button.addEventListener('click', async () => {
      try {
        await send({ type: 'sendStream', browser: direct, tabId: tab.id, stream, pageUrl: tab.url, pageTitle: tab.title });
      } catch (error) {
        showMessage(String(error.message || error), false);
      }
    });

    li.append(text, button);
    if (direct && status) {
      const app = document.createElement('button');
      app.textContent = 'Send';
      app.onclick = () => send({ type: 'sendStream', tabId: tab.id, stream, pageUrl: tab.url, pageTitle: tab.title })
        .catch(error => showMessage(error.message, false));
      li.append(app);
    }
    list.appendChild(li);
  }
}

init().catch((error) => showMessage(String(error.message || error), false));
