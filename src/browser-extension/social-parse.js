// DownloadMaster — finds the photos and videos in the data Facebook's and Instagram's own web pages
// receive, for the download button of social.js. Pure functions: loaded into the page by social-hook.js,
// into social.js, and by tests under node. Instagram's data is read by instagram-parse.js.
(function (root) {
  'use strict';

  const MAX_DEPTH = 80;
  const MEDIA_HOST = /(^|\.)(cdninstagram\.com|fbcdn\.net)$/i;
  // Anything without one of these has no media and is not worth parsing.
  const HINT = /image_versions2|video_versions|playable_url|browser_native_|progressive_url|"__typename":"Photo"/;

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

  // ---- Facebook ----------------------------------------------------------------------------------

  function videoVersions(o) {
    const found = [];
    const add = (url, quality) => {
      if (isMediaUrl(url) && !found.some((f) => f.url === url)) found.push({ url, quality });
    };
    add(o.browser_native_hd_url, 'HD');
    add(o.playable_url_quality_hd, 'HD');
    if (Array.isArray(o.progressive_urls)) {
      for (const p of o.progressive_urls) add(p && p.progressive_url, p && p.metadata && p.metadata.quality === 'HD' ? 'HD' : 'SD');
    }
    add(o.browser_native_sd_url, 'SD');
    add(o.playable_url, 'SD');
    return found.sort((a, b) => (b.quality === 'HD') - (a.quality === 'HD'));
  }

  const PHOTO_FIELDS = ['viewer_image', 'photo_image', 'full_image', 'image', 'large_share_image', 'massive_image'];

  function bestPhoto(o) {
    let best = null;
    for (const field of PHOTO_FIELDS) {
      const p = o[field];
      if (p && isMediaUrl(p.uri)) {
        const candidate = { url: p.uri, width: p.width || 0, height: p.height || 0 };
        if (!best || area(candidate) > area(best)) best = candidate;
      }
    }
    return best;
  }

  function extractFacebook(json) {
    const items = new Map(); // "video|photo:id" -> item

    function put(type, id, change) {
      const key = `${type}:${id}`;
      let item = items.get(key);
      if (!item) items.set(key, item = { site: 'facebook', id: String(id), code: '', group: '', username: '', files: [], keys: [] });
      change(item);
    }

    // context: the video whose fields may be spread over child objects, the owner and the post.
    function visit(o, videoId, owner, group, depth) {
      if (!o || typeof o !== 'object' || depth > MAX_DEPTH) return;
      if (Array.isArray(o)) {
        for (const v of o) visit(v, videoId, owner, group, depth + 1);
        return;
      }

      const name = (o.owner && o.owner.name) || (Array.isArray(o.actors) && o.actors[0] && o.actors[0].name)
        || (o.story_bucket_owner && o.story_bucket_owner.name);
      if (typeof name === 'string') owner = name;
      if (typeof o.post_id === 'string') group = o.post_id;

      if (o.__typename === 'Video' && isId(o.id)) videoId = o.id;
      else if (isId(o.video_id)) videoId = o.video_id;
      else if (isId(o.videoId)) videoId = o.videoId;

      const versions = videoVersions(o);
      const id = isId(o.id) && !videoId ? o.id : videoId;
      if (versions.length && id) {
        put('video', id, (item) => {
          const file = item.files[0] || (item.files[0] = { type: 'video', url: '', width: 0, height: 0, versions: [] });
          for (const v of versions) if (!file.versions.some((x) => x.url === v.url)) file.versions.push(v);
          file.versions.sort((a, b) => (b.quality === 'HD') - (a.quality === 'HD'));
          file.url = file.versions[0].url;
          item.username = item.username || owner;
          item.group = item.group || group;
        });
      }
      if (videoId && o.__typename === 'Video') {
        // The preview picture tells which video a player on the page shows.
        for (const p of [o.preferred_thumbnail && o.preferred_thumbnail.image, o.thumbnailImage, o.previewImage, o.image]) {
          const key = p && fileKey(p.uri);
          if (key) put('video', videoId, (item) => { if (!item.keys.includes(key)) item.keys.push(key); });
        }
      }

      if (o.__typename === 'Photo' && isId(o.id)) {
        const photo = bestPhoto(o);
        if (photo) {
          put('photo', o.id, (item) => {
            if (!item.files[0] || area(photo) > area(item.files[0])) item.files[0] = { type: 'image', ...photo };
            const key = fileKey(photo.url);
            if (key && !item.keys.includes(key)) item.keys.push(key);
            item.username = item.username || owner;
            item.group = item.group || group;
          });
        }
      }

      for (const k of Object.keys(o)) visit(o[k], videoId, owner, group, depth + 1);
    }

    visit(json, '', '', '', 0);
    return [...items.values()].filter((i) => i.files.length);
  }

  // ---- Instagram -----------------------------------------------------------------------------------

  function fromInstagram(items) {
    return items.map((i) => {
      const files = i.media.filter((m) => isMediaUrl(m.url)).map((m) => ({ type: m.type, url: m.url, width: m.width, height: m.height }));
      return {
        site: 'instagram',
        id: i.pk,
        code: i.code,
        group: i.section === 'posts' ? '' : `${i.section}:${i.username}`,
        username: i.username,
        files,
        keys: [...new Set([...files.map((f) => fileKey(f.url)), fileKey(i.thumbnail)].filter(Boolean))]
      };
    }).filter((i) => i.files.length);
  }

  // ---- text → items ----------------------------------------------------------------------------------

  /** Items in a response or an embedded JSON script. `instagram` is the api of instagram-parse.js, on instagram.com. */
  function extractText(text, instagram) {
    if (typeof text !== 'string' || !HINT.test(text)) return [];
    if (instagram) return fromInstagram(instagram.extractText(text).items);

    const out = [];
    let parsed = 0;
    const read = (part) => {
      const json = JSON.parse(part.trim().replace(/^for \(;;\);/, ''));
      parsed++;
      out.push(...extractFacebook(json));
    };
    for (const line of text.split('\n')) {
      if (!line.trim()) continue;
      try { read(line); } catch { /* not one document per line */ }
    }
    if (!parsed) try { read(text); } catch { /* not JSON */ }
    return out;
  }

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

  const api = { extractFacebook, fromInstagram, extractText, Library, idsInUrl, fileName, fileKey, isMediaUrl };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.__downloadMasterSocial = api;
})(typeof globalThis !== 'undefined' ? globalThis : this);
