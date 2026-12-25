// DownloadMaster — floating "Download" button on HTML5 video players.
// Runs in every frame; the button lives in a shadow root so page CSS can't touch it.
(() => {
  if (window.__downloadMasterOverlay) return;
  window.__downloadMasterOverlay = true;

  // "Sync from browser" in the app opens instagram.com#downloadmaster-sync: hand the login over.
  if (window === window.top && /(^|\.)instagram\.com$/i.test(location.hostname)
      && location.hash === '#downloadmaster-sync') {
    history.replaceState(null, '', location.pathname + location.search);
    chrome.runtime.sendMessage({ type: 'syncCookies' })
      .then((r) => syncNotice(r && r.ok
        ? (r.loggedIn ? 'Instagram login sent to DownloadMaster. You can close this tab.'
                      : 'Log in to Instagram here; DownloadMaster picks it up automatically.')
        : 'DownloadMaster: ' + ((r && r.error) || 'could not send the login.')))
      .catch(() => syncNotice('DownloadMaster: could not reach the extension.'));
  }

  function syncNotice(text) {
    const note = document.createElement('div');
    note.textContent = text;
    note.style.cssText = 'position:fixed;z-index:2147483647;top:16px;left:50%;transform:translateX(-50%);'
      + 'background:#1f2430;color:#fff;font:14px system-ui,sans-serif;padding:10px 16px;border-radius:8px;'
      + 'box-shadow:0 4px 16px rgba(0,0,0,.3)';
    (document.body || document.documentElement).appendChild(note);
    setTimeout(() => note.remove(), 6000);
  }

  const MIN_WIDTH = 250;
  const MIN_HEIGHT = 140;
  const HIDE_DELAY_MS = 1800;
  const badges = new Map(); // video element -> badge
  let enabled = false;

  // Instagram and Facebook have their own button (social.js), which knows the posts.
  const SETTINGS = { videoButton: true, socialButton: true };
  const socialPage = window === window.top && /^(www|web)\.(instagram|facebook)\.com$/i.test(location.hostname);

  function readSettings() {
    chrome.storage.local.get(SETTINGS).then((s) => {
      enabled = s.videoButton && !(socialPage && s.socialButton);
      if (!enabled) removeAll();
      scan();
    });
  }
  readSettings();

  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && (changes.videoButton || changes.socialButton)) readSettings();
  });

  function removeAll() {
    for (const badge of badges.values()) badge.host.remove();
    badges.clear();
  }

  function isBigEnough(video) {
    const rect = video.getBoundingClientRect();
    return rect.width >= MIN_WIDTH && rect.height >= MIN_HEIGHT;
  }

  let overlayCssPromise = null;
  function overlayCss() {
    overlayCssPromise ??= fetch(chrome.runtime.getURL('overlay.css'))
      .then((r) => (r.ok ? r.text() : ''))
      .catch(() => '');
    return overlayCssPromise;
  }

  function createBadge(video) {
    const host = document.createElement('div');
    host.style.cssText = 'position:fixed;top:0;left:0;z-index:2147483646;display:none;';
    const shadow = host.attachShadow({ mode: 'closed' });

    // Inline the CSS: a <link> to chrome-extension:// is refused on some sites ("Unsafe attempt to
    // load URL ... Domains, protocols and ports must match"), e.g. YouTube.
    const style = document.createElement('style');
    overlayCss().then((css) => { style.textContent = css; });
    shadow.appendChild(style);

    const wrap = document.createElement('div');
    wrap.className = 'dm-wrap';
    wrap.innerHTML = `
      <button class="dm-button" type="button" title="Download with DownloadMaster">
        <span class="dm-icon">&#x2B07;</span><span class="dm-label">Download</span>
      </button>
      <div class="dm-menu" hidden></div>
      <div class="dm-toast" hidden></div>`;
    shadow.appendChild(wrap);

    const badge = {
      host,
      button: wrap.querySelector('.dm-button'),
      menu: wrap.querySelector('.dm-menu'),
      toast: wrap.querySelector('.dm-toast'),
      hideTimer: 0,
      hovered: false
    };

    badge.button.addEventListener('click', (event) => {
      event.preventDefault();
      event.stopPropagation();
      if (badge.menu.hidden) openMenu(badge, video);
      else badge.menu.hidden = true;
    });

    host.addEventListener('mouseenter', () => { badge.hovered = true; show(badge); });
    host.addEventListener('mouseleave', () => { badge.hovered = false; scheduleHide(badge); });

    (document.body || document.documentElement).appendChild(host);
    badges.set(video, badge);
    return badge;
  }

  function show(badge) {
    clearTimeout(badge.hideTimer);
    badge.host.style.display = 'block';
  }

  function scheduleHide(badge) {
    clearTimeout(badge.hideTimer);
    badge.hideTimer = setTimeout(() => {
      if (!badge.hovered && badge.menu.hidden) badge.host.style.display = 'none';
    }, HIDE_DELAY_MS);
  }

  function position(video, badge) {
    const rect = video.getBoundingClientRect();
    const visible = rect.bottom > 0 && rect.right > 0 && rect.top < innerHeight && rect.left < innerWidth;
    if (!visible || !isBigEnough(video)) {
      badge.host.style.display = 'none';
      return;
    }
    const top = Math.max(4, rect.top + 10);
    const right = Math.min(innerWidth - 4, rect.right - 10);
    badge.host.style.top = `${top}px`;
    badge.host.style.left = `${right}px`;
    badge.host.style.transform = 'translateX(-100%)';
  }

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
    return [kind, stream.quality, formatSize(stream.size), stream.earlier && 'found earlier'].filter(Boolean).join(' · ');
  }

  async function openMenu(badge, video) {
    const request = badge.request = Symbol();
    badge.menu.innerHTML = '';
    badge.menu.hidden = false;
    show(badge);

    const add = (label, hint, onClick) => {
      const item = document.createElement('button');
      item.type = 'button';
      item.className = 'dm-item';
      item.innerHTML = '<span class="dm-item-label"></span><span class="dm-item-hint"></span>';
      item.querySelector('.dm-item-label').textContent = label;
      item.querySelector('.dm-item-hint').textContent = hint || '';
      item.disabled = !onClick;
      item.addEventListener('click', async (event) => {
        if (!event.isTrusted || !onClick) return;
        event.preventDefault();
        event.stopPropagation();
        badge.menu.hidden = true;
        await onClick();
      });
      badge.menu.appendChild(item);
    };

    add('Checking available downloads…');
    let streams, status;
    try {
      [{ streams }, { status }] = await Promise.all([
        chrome.runtime.sendMessage({ type: 'getStreams' }),
        chrome.runtime.sendMessage({ type: 'status' })
      ]);
    } catch {
      badge.menu.replaceChildren();
      add('Refresh the page to reconnect the extension.');
      return;
    }
    if (badge.request !== request) return;
    badge.menu.replaceChildren();
    if (status) {
      add('This video (best quality)', 'Let DownloadMaster read the page', () =>
        send(badge, { type: 'sendPage', pageUrl: location.href, pageTitle: document.title }));
    }
    // Small files and responses without Content-Length can miss the network filter.
    const src = video.currentSrc;
    if (/^https?:/i.test(src) && !/\.(m3u8|mpd|m4s|ts)(?:[?#]|$)/i.test(src)
        && !streams.some(s => s.url === src)) {
      streams.unshift({ url: src, type: 'video' });
    }
    for (const stream of streams) {
      add('Download in browser · ' + streamLabel(stream), shorten(stream.url), () =>
        send(badge, { type: 'sendStream', stream, browser: true, pageUrl: location.href, pageTitle: document.title }));
      if (status) add('Send to app · ' + streamLabel(stream), shorten(stream.url), () =>
        send(badge, { type: 'sendStream', stream, pageUrl: location.href, pageTitle: document.title }));
    }
    if (!status && !badge.menu.children.length)
      add('No video found yet', 'Play the video, then open this menu again.');
  }

  function shorten(url) {
    try {
      const u = new URL(url);
      const name = u.pathname.split('/').pop() || u.hostname;
      return name.length > 42 ? `${name.slice(0, 39)}...` : name;
    } catch {
      return '';
    }
  }

  async function send(badge, message) {
    try {
      const response = await chrome.runtime.sendMessage(message);
      if (!response?.ok) throw new Error(response?.error || 'Download failed');
      toast(badge, response.downloader ? 'Opened in a new tab' : response.browser ? 'Started in browser' : 'Sent to DownloadMaster');
    } catch (error) {
      toast(badge, String(error?.message || error), true);
    }
  }

  function toast(badge, text, isError = false) {
    badge.toast.textContent = text;
    badge.toast.classList.toggle('dm-error', isError);
    badge.toast.hidden = false;
    show(badge);
    setTimeout(() => { badge.toast.hidden = true; scheduleHide(badge); }, 2600);
  }

  function scan() {
    if (!enabled) return;
    for (const video of document.querySelectorAll('video')) {
      if (!badges.has(video) && isBigEnough(video)) createBadge(video);
    }
    for (const [video, badge] of badges) {
      if (!video.isConnected) {
        badge.host.remove();
        badges.delete(video);
      }
    }
  }

  function refreshPositions() {
    for (const [video, badge] of badges) {
      if (badge.host.style.display !== 'none') position(video, badge);
    }
  }

  // Show the button while the pointer is over a video (like IDM), hide shortly after.
  document.addEventListener('mousemove', (event) => {
    if (!enabled) return;
    for (const [video, badge] of badges) {
      const rect = video.getBoundingClientRect();
      const inside = event.clientX >= rect.left && event.clientX <= rect.right
        && event.clientY >= rect.top && event.clientY <= rect.bottom;
      if (inside && isBigEnough(video)) {
        position(video, badge);
        show(badge);
        scheduleHide(badge);
      }
    }
  }, { passive: true, capture: true });

  document.addEventListener('click', (event) => {
    for (const badge of badges.values()) {
      if (event.target === badge.host || badge.menu.hidden) continue; // the button toggles its own menu
      badge.menu.hidden = true;
      scheduleHide(badge);
    }
  }, true);

  addEventListener('scroll', refreshPositions, { passive: true, capture: true });
  addEventListener('resize', refreshPositions, { passive: true });

  // Busy pages change many times per second: look for new videos at most twice a second.
  let scanTimer = 0;
  new MutationObserver(() => {
    scanTimer ||= setTimeout(() => { scanTimer = 0; scan(); }, 500);
  }).observe(document.documentElement, { childList: true, subtree: true });
  setInterval(scan, 3000);

  chrome.runtime.onMessage.addListener((message) => {
    if (message?.type === 'streamsChanged') scan();
    if (message?.type === 'notice' && window === window.top) syncNotice(message.text);
  });
})();
