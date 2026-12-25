// DownloadMaster — runs inside instagram.com's and facebook.com's own page (world: MAIN). Reads the photo
// and video addresses out of the responses the page loads anyway and hands them to social.js in the same
// tab. Makes no requests of its own; nothing leaves the page unless the user clicks Download.
(() => {
  if (window !== window.top || window.__downloadMasterSocialHook) return;
  window.__downloadMasterSocialHook = true;

  const parser = window.__downloadMasterSocial;
  const instagram = /(^|\.)instagram\.com$/i.test(location.hostname) ? window.__downloadMasterInstagram : null;
  if (!parser || (!instagram && !/(^|\.)facebook\.com$/i.test(location.hostname))) return;

  let on = true;
  // social.js starts later than this script: keep what was found until it says it is listening.
  let waiting = [];
  let listening = false;

  window.addEventListener('message', (event) => {
    if (event.source !== window || !event.data || event.data.source !== 'downloadmaster-social-control') return;
    on = event.data.on !== false;
    listening = true;
    if (on && waiting.length) post(waiting);
    waiting = [];
  });

  function post(items) {
    window.postMessage({ source: 'downloadmaster-social', items }, location.origin);
  }

  function report(text) {
    if (!on) return;
    try {
      const items = parser.extractText(text, instagram);
      if (!items.length) return;
      if (listening) post(items);
      else if (waiting.length < 2000) waiting.push(...items);
    } catch {
      // never break the page
    }
  }

  const watched = (url) => /\/(api\/graphql|graphql\/query|api\/v1\/|ajax\/)/.test(url || '');

  const XHR = XMLHttpRequest.prototype;
  const { open, send } = XHR;
  const urls = new WeakMap();
  XHR.open = function (method, url, ...rest) {
    try { urls.set(this, String(url)); } catch {}
    return open.call(this, method, url, ...rest);
  };
  XHR.send = function (...args) {
    try {
      if (on && watched(urls.get(this))) {
        this.addEventListener('load', () => {
          try {
            if (this.responseType === '' || this.responseType === 'text') report(this.responseText);
            else if (this.responseType === 'json' && this.response) report(JSON.stringify(this.response));
          } catch {}
        });
      }
    } catch {}
    return send.apply(this, args);
  };

  const originalFetch = window.fetch;
  window.fetch = function (...args) {
    const promise = originalFetch.apply(this, args);
    try {
      if (on && watched(String((args[0] && args[0].url) || args[0] || ''))) {
        promise.then((response) => response.clone().text()).then(report).catch(() => {});
      }
    } catch {}
    return promise;
  };

  // The first posts arrive inside the HTML.
  function readScripts() {
    for (const script of document.querySelectorAll('script[type="application/json"]')) report(script.textContent || '');
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', readScripts);
  else readScripts();
})();
