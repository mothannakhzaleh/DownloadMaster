// DownloadMaster — download button on Instagram and Facebook photos, videos, reels and stories.
// Works without the app. What the page has loaded comes from social-hook.js and stays in this tab.
(() => {
  if (window !== window.top || window.__downloadMasterSocialUi) return;
  window.__downloadMasterSocialUi = true;

  const { Library, idsInUrl, fileName, fileKey, isMediaUrl } = globalThis.__downloadMasterSocialLibrary;
  const MIN_SIZE = 180;
  const HIDE_DELAY_MS = 1500;
  const library = new Library();
  let enabled = false;
  let ui = null;
  let target = null; // the picture or video the button belongs to
  let hideTimer = 0;

  // ---- on / off -------------------------------------------------------------------------------------

  function setEnabled(value) {
    enabled = value;
    window.postMessage({ source: 'downloadmaster-social-control', on: enabled }, location.origin);
    if (!enabled) hide();
  }

  chrome.storage.local.get({ socialButton: true }).then((s) => setEnabled(s.socialButton));
  chrome.storage.onChanged.addListener((changes, area) => {
    if (area === 'local' && changes.socialButton) setEnabled(changes.socialButton.newValue ?? true);
  });

  // The page itself could send this too, so addresses are checked here and again before a download.
  window.addEventListener('message', (event) => {
    if (event.source !== window || event.origin !== location.origin || event.data?.source !== 'downloadmaster-social') return;
    for (const item of Array.isArray(event.data.items) ? event.data.items.slice(0, 2000) : []) {
      if (Array.isArray(item?.files) && item.files.length && Array.isArray(item.keys)
        && item.files.every((f) => f && isMediaUrl(f.url))) library.add(item);
    }
  });

  // ---- which post is this? --------------------------------------------------------------------------

  /** The picture or video under the pointer; sites put invisible layers on top, so compare rectangles. */
  function mediaAt(x, y) {
    const top = document.elementFromPoint(x, y);
    if (!top) return null;
    const dialog = top.closest('[role="dialog"]');
    let best = null;
    for (const el of (dialog || document).querySelectorAll('video, img')) {
      const r = el.getBoundingClientRect();
      if (r.width < MIN_SIZE || r.height < MIN_SIZE || x < r.left || x > r.right || y < r.top || y > r.bottom) continue;
      if (el.tagName === 'IMG' && !isMediaUrl(el.currentSrc || el.src)) continue;
      const rank = (el.tagName === 'VIDEO' ? 2 : 0) + (el === top || top.contains(el) ? 1 : 0);
      const size = r.width * r.height;
      if (!best || rank > best.rank || (rank === best.rank && size < best.size)) best = { el, rank, size };
    }
    return best?.el || null;
  }

  /** Addresses around an element, nearest first: the link it is in, its post's links, then the page. */
  function* nearbyIds(el) {
    const player = el.closest('[data-video-id]');
    if (player) yield { id: player.getAttribute('data-video-id') };
    const link = el.closest('a[href]');
    if (link) {
      const ids = idsInUrl(link.href);
      yield ids;
      // It leads to a certain post: when that one is not loaded, any other would be the wrong one.
      if (!ids.story && (ids.code || ids.id)) return;
    }

    // Climb as long as the surroundings show only this one post.
    for (let node = el.parentElement, i = 0; node && node !== document.body && i < 25; node = node.parentElement, i++) {
      const found = new Map();
      for (const a of node.querySelectorAll('a[href]')) {
        const ids = idsInUrl(a.href);
        const key = ids.code || (!ids.story && ids.id);
        if (key) found.set(key, ids);
      }
      if (found.size) {
        const page = idsInUrl(location.href);
        if (found.size === 1) yield [...found.values()][0];
        if (page.code || (!page.story && page.id)) {
          if (found.has(page.code || page.id)) yield page;
          return;
        }
        break;
      }
    }
    yield idsInUrl(location.href);
  }

  function lookUp(el) {
    const isVideo = el.tagName === 'VIDEO';
    const src = isVideo ? el.poster : el.currentSrc || el.src;
    let item = library.byFile(src);
    // A reel shows its first frame as a picture on top of the player.
    if (!item && isVideo) {
      const box = el.parentElement?.closest('div')?.parentElement;
      for (const img of box?.querySelectorAll('img') || []) item ||= library.byFile(img.currentSrc || img.src);
    }
    if (!item) {
      for (const ids of nearbyIds(el)) {
        item = library.byCode(ids.code) || library.byId(ids.id, isVideo ? 'video' : undefined);
        if (item) break;
      }
    }
    if (item && isVideo && !item.files.some((f) => f.type === 'video')) item = null;

    const here = idsInUrl(location.href);
    const story = here.story ? library.inGroup(here.story === 'stories' ? `stories:${here.user}` : null) : [];
    const highlights = here.story?.startsWith('highlight:')
      ? [...library.items.values()].filter((i) => i.group.startsWith(`${here.story}:`)) : [];
    const set = story.length ? story : highlights.length ? highlights : item?.group ? library.inGroup(item.group) : [];

    // The file shown right now, when the post has several.
    const key = isVideo ? '' : fileKey(src);
    const shown = item && (item.files.length === 1 ? 0 : item.files.findIndex((f) => key && fileKey(f.url) === key));
    const guess = !item && isVideo && /(^|\.)facebook\.com$/i.test(location.hostname) && location.pathname.startsWith('/stories')
      ? [...library.items.values()].filter((i) => i.files[0].type === 'video').pop() : null;
    return { item, shown: shown ?? -1, set, src: isVideo ? '' : src, guess };
  }

  // ---- menu -------------------------------------------------------------------------------------------

  const sizeOf = (f) => (f.width && f.height ? `${f.width} × ${f.height}` : '');
  const kindOf = (f) => (f.type === 'video' ? 'video' : 'photo');
  const entry = (item, file, index, url = file.url) => ({ url, name: fileName(item, file, index) });

  function choices({ item, shown, set, src, guess }) {
    const list = [];
    const single = (it, file, index, label) => {
      if (file.versions?.length > 1) {
        for (const v of file.versions) list.push({ label: `${label} · ${v.quality}`, hint: sizeOf(file), files: [entry(it, file, index, v.url)] });
      } else {
        list.push({ label, hint: sizeOf(file) || file.versions?.[0]?.quality || '', files: [entry(it, file, index)] });
      }
    };

    if (item) {
      if (shown >= 0) single(item, item.files[shown], shown, `This ${kindOf(item.files[shown])}`);
      if (item.files.length > 1) {
        list.push({ label: `All ${item.files.length} files of this post`, hint: '', files: item.files.map((f, i) => entry(item, f, i)) });
        // Which one a player shows is not known: offer them one by one.
        if (shown < 0) item.files.forEach((f, i) => single(item, f, i, `${i + 1}: ${kindOf(f)}`));
      }
    } else if (guess) {
      // Facebook's story player does not say which video it plays; the newest one loaded is the best guess.
      single(guess, guess.files[0], 0, 'Newest story video loaded');
    } else if (src) {
      list.push({ label: 'This photo', hint: 'The size shown on the page', files: [{ url: src, name: '' }] });
    }

    if (set.length > 1) {
      const files = set.flatMap((it) => it.files.map((f, i) => entry(it, f, i)));
      const what = /^(stories|highlight)/.test(set[0].group) ? 'Everything in this story' : 'All of this post';
      list.push({ label: `${what} (${files.length} loaded so far)`, hint: '', files: files.slice(0, 100) });
    }
    return list;
  }

  /** The post's own address, for the app. */
  function postAddress(item) {
    if (item?.site === 'instagram' && item.code && !item.group) return `https://www.instagram.com/p/${item.code}/`;
    if (item?.site === 'facebook' && item.files[0].type === 'video') return `https://www.facebook.com/watch/?v=${item.id}`;
    return location.href;
  }

  async function openMenu() {
    const el = target;
    ui.toast.hidden = true;
    const found = lookUp(el);
    ui.menu.replaceChildren();
    for (const choice of choices(found)) addChoice(choice.label, choice.hint, () => ask({ type: 'saveMedia', files: choice.files }));
    if (!ui.menu.children.length) addChoice('Not loaded yet', 'Open the post itself or play the video, then try again.');
    ui.menu.hidden = false;

    const status = await chrome.runtime.sendMessage({ type: 'status' }).then((r) => r?.status, () => null);
    if (status && target === el && !ui.menu.hidden) {
      addChoice('Send this post to the app', 'DownloadMaster reads it with your login', () =>
        ask({ type: 'sendPage', pageUrl: postAddress(found.item), pageTitle: document.title }));
    }
  }

  function addChoice(label, hint, onClick) {
    const item = document.createElement('button');
    item.type = 'button';
    item.className = 'dm-item';
    item.disabled = !onClick;
    for (const [cls, text] of [['dm-item-label', label], ['dm-item-hint', hint || '']]) {
      const span = document.createElement('span');
      span.className = cls;
      span.textContent = text;
      item.append(span);
    }
    item.addEventListener('click', (event) => {
      stopEvent(event);
      if (!event.isTrusted) return;
      ui.menu.hidden = true;
      onClick();
    });
    ui.menu.append(item);
  }

  async function ask(message) {
    try {
      const response = await chrome.runtime.sendMessage(message);
      if (!response?.ok) throw new Error(response?.error || 'Download failed');
      toast(response.count ? (response.count === 1 ? 'Download started' : `${response.count} downloads started`) : 'Sent to DownloadMaster');
    } catch (error) {
      const text = String(error?.message || error);
      toast(/context invalidated/i.test(text) ? 'Refresh the page to reconnect the extension.' : text, true);
    }
  }

  // ---- button -----------------------------------------------------------------------------------------

  function stopEvent(event) {
    // Or the click would also open the post or skip to the next story.
    event.preventDefault();
    event.stopPropagation();
  }

  function build() {
    const host = document.createElement('div');
    host.style.cssText = 'position:fixed;top:0;left:0;z-index:2147483647;display:none;transform:translateX(-100%);';
    const shadow = host.attachShadow({ mode: 'closed' });
    const style = document.createElement('style');
    fetch(chrome.runtime.getURL('overlay.css')).then((r) => r.text()).then((css) => { style.textContent = css; }, () => {});

    const make = (tag, cls, text) => {
      const e = document.createElement(tag);
      e.className = cls;
      if (text) e.textContent = text;
      return e;
    };
    const wrap = make('div', 'dm-wrap');
    const button = make('button', 'dm-button');
    button.type = 'button';
    button.title = 'Download with DownloadMaster';
    button.append(make('span', 'dm-icon', '\u2B07'), make('span', 'dm-label', 'Download'));
    const menu = make('div', 'dm-menu');
    const toastEl = make('div', 'dm-toast');
    menu.hidden = toastEl.hidden = true;
    wrap.append(button, menu, toastEl);
    shadow.append(style, wrap);

    ui = { host, button, menu, toast: toastEl, hovered: false };
    button.addEventListener('click', (event) => {
      stopEvent(event);
      if (menu.hidden) openMenu();
      else menu.hidden = true;
    });
    for (const type of ['pointerdown', 'mousedown', 'pointerup', 'mouseup', 'touchstart', 'touchend', 'click'])
      host.addEventListener(type, (event) => event.stopPropagation());
    host.addEventListener('mouseenter', () => { ui.hovered = true; clearTimeout(hideTimer); });
    host.addEventListener('mouseleave', () => { ui.hovered = false; scheduleHide(); });
  }

  function place() {
    const r = target.getBoundingClientRect();
    if (!target.isConnected || r.bottom < 0 || r.top > innerHeight || r.width < MIN_SIZE) return hide();
    ui.host.style.top = `${Math.max(4, r.top + 10)}px`;
    ui.host.style.left = `${Math.min(innerWidth - 4, r.right - 10)}px`;
  }

  function show(el) {
    if (!ui) build();
    // An open modal dialog covers everything outside it.
    const parent = el.closest('dialog[open]') || document.body;
    if (ui.host.parentNode !== parent) parent.append(ui.host);
    if (target !== el) ui.menu.hidden = true;
    target = el;
    ui.host.style.display = 'block';
    place();
    scheduleHide();
  }

  function hide() {
    if (!ui) return;
    ui.host.style.display = 'none';
    ui.menu.hidden = true;
  }

  function scheduleHide() {
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => { if (!ui.hovered && ui.menu.hidden && ui.toast.hidden) hide(); }, HIDE_DELAY_MS);
  }

  let toastTimer = 0;
  function toast(text, isError = false) {
    ui.toast.textContent = text;
    ui.toast.classList.toggle('dm-error', isError);
    ui.toast.hidden = false;
    ui.host.style.display = 'block';
    clearTimeout(toastTimer);
    toastTimer = setTimeout(() => { ui.toast.hidden = true; scheduleHide(); }, 2600);
  }

  let lastLook = 0;
  document.addEventListener('mousemove', (event) => {
    if (!enabled || (ui && (event.target === ui.host || !ui.menu.hidden)) || Date.now() - lastLook < 120) return;
    lastLook = Date.now();
    const el = mediaAt(event.clientX, event.clientY);
    if (el) show(el);
  }, { passive: true, capture: true });

  document.addEventListener('click', (event) => {
    if (ui && event.target !== ui.host && !ui.menu.hidden) { ui.menu.hidden = true; scheduleHide(); }
  }, true);
  const follow = () => { if (ui && ui.host.style.display !== 'none') place(); };
  addEventListener('scroll', follow, { passive: true, capture: true });
  addEventListener('resize', follow, { passive: true });
})();
