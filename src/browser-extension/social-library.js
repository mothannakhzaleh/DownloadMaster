// DownloadMaster — what the Instagram and Facebook button (social.js) looks things up in. Loaded next to
// social.js, and by tests under node. Not merged with social-parse.js: Chrome loads one file only once per
// page, so a file used in the page's own world would be missing here. isMediaUrl and fileKey are in both.
(function (root) {
  'use strict';

  const MEDIA_HOST = /(^|\.)(cdninstagram\.com|fbcdn\.net)$/i;

  function isMediaUrl(url) {
    try {
      const u = new URL(url);
      return u.protocol === 'https:' && !u.port && !u.username && !u.password && MEDIA_HOST.test(u.hostname);
    } catch {
      return false;
    }
  }

  /** The file name in a CDN address: the same for every size of one picture. */
  function fileKey(url) {
    try {
      const u = new URL(url);
      if (!MEDIA_HOST.test(u.hostname)) return '';
      const name = u.pathname.split('/').pop();
      return name.length > 8 ? name : '';
    } catch {
      return '';
    }
  }

  const area = (f) => (f.width || 0) * (f.height || 0);
  const isId = (v) => /^\d{5,}$/.test(String(v || ''));

  // ---- what social.js looks up ------------------------------------------------------------------------

  /** Everything the page has loaded so far, found by post code, id, or picture file name. */
  class Library {
    constructor(limit = 3000) {
      this.limit = limit;
      this.items = new Map();
      this.byKey = new Map();
    }

    add(item) {
      const id = `${item.site}:${item.files[0].type}:${item.id || item.code}`;
      const old = this.items.get(id);
      // The same post comes several times with more or less detail: keep the fullest version.
      if (old) {
        this.items.delete(id);
        const better = item.files.length > old.files.length || (item.files.length === old.files.length
          && (item.files[0].versions || []).length >= (old.files[0].versions || []).length && area(item.files[0]) >= area(old.files[0]));
        const [main, other] = better ? [item, old] : [old, item];
        item = {
          ...main,
          code: main.code || other.code,
          group: main.group || other.group,
          username: main.username || other.username,
          keys: [...new Set([...main.keys, ...other.keys])]
        };
      }
      this.items.set(id, item);
      for (const key of item.keys) this.byKey.set(key, id);
      while (this.items.size > this.limit) {
        const [oldest, gone] = this.items.entries().next().value;
        this.items.delete(oldest);
        for (const key of gone.keys) if (this.byKey.get(key) === oldest) this.byKey.delete(key);
      }
    }

    byFile(url) {
      const key = fileKey(url);
      return key ? this.items.get(this.byKey.get(key)) || null : null;
    }

    byCode(code) {
      return code ? this.find((i) => i.code === code) : null;
    }

    byId(id, type) {
      return id ? this.find((i) => i.id === String(id) && (!type || i.files[0].type === type)) : null;
    }

    inGroup(group) {
      return group ? [...this.items.values()].filter((i) => i.group === group) : [];
    }

    find(test) {
      for (const item of this.items.values()) if (test(item)) return item;
      return null;
    }
  }

  /** Post code or id in an Instagram or Facebook address: { code } or { id } or { story }. */
  function idsInUrl(href) {
    let u;
    try { u = new URL(href, 'https://www.instagram.com/'); } catch { return {}; }
    const path = u.pathname;
    if (/(^|\.)instagram\.com$/i.test(u.hostname)) {
      const highlight = /^\/stories\/highlights\/(\d+)/.exec(path);
      if (highlight) return { story: `highlight:${highlight[1]}` };
      const story = /^\/stories\/([^/]+)(?:\/(\d+))?/.exec(path);
      if (story) return { story: 'stories', user: story[1], id: story[2] || '' };
      const post = /\/(?:p|tv|reels?)\/([\w-]{5,})/.exec(path);
      return post && post[1] !== 'audio' ? { code: post[1] } : {};
    }
    const id = u.searchParams.get('v') || u.searchParams.get('fbid')
      || (/\/(?:reel|videos|posts|photos)\/(?:[^/]+\/)*?(\d{5,})/.exec(path) || [])[1];
    return isId(id) ? { id } : {};
  }

  /** "account_code_2.jpg", with the ending the address has. */
  function fileName(item, file, index) {
    const clean = (s) => String(s || '').normalize('NFC').replace(/[^\p{L}\p{N}._-]+/gu, '_').replace(/^[._]+|[._]+$/g, '').slice(0, 60);
    const ext = (/\.(jpe?g|png|webp|gif|heic|mp4|mov|webm)$/i.exec(fileKey(file.url)) || [])[1]
      || (file.type === 'video' ? 'mp4' : 'jpg');
    const parts = [clean(item.username) || item.site, clean(item.code || item.id)];
    if (item.files.length > 1) parts.push(String(index + 1));
    return `${parts.filter(Boolean).join('_')}.${ext.toLowerCase()}`;
  }

  const api = { Library, idsInUrl, fileName, fileKey, isMediaUrl };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.__downloadMasterSocialLibrary = api;
})(typeof globalThis !== 'undefined' ? globalThis : this);
