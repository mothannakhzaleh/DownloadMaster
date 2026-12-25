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

  // Facebook streams its answers line by line, for up to half a minute, and then often cuts them off
  // itself: read every finished line as it comes instead of waiting for the end.
  function lineReader() {
    let done = 0; // how much of the text was reported
    return (text, ended) => {
      if (!on || typeof text !== 'string') return;
      const end = ended ? text.length : text.lastIndexOf('\n') + 1;
      if (end <= done) return;
      const part = text.slice(done, end);
      done = end;
      report(part);
    };
  }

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
        const read = lineReader();
        const onData = (event) => {
          try {
            const ended = event.type === 'load';
            if (this.responseType === '' || this.responseType === 'text') read(this.responseText, ended);
            else if (ended && this.responseType === 'json' && this.response) report(JSON.stringify(this.response));
          } catch {}
        };
        this.addEventListener('progress', onData);
        this.addEventListener('load', onData);
      }
    } catch {}
    return send.apply(this, args);
  };

  async function readBody(response) {
    const read = lineReader();
    const reader = response.body.getReader();
    const decoder = new TextDecoder();
    let text = '';
    for (;;) {
      const { done, value } = await reader.read();
      text += done ? decoder.decode() : decoder.decode(value, { stream: true });
      read(text, done);
      if (done) return;
    }
  }

  const originalFetch = window.fetch;
  window.fetch = function (...args) {
    const promise = originalFetch.apply(this, args);
    try {
      if (on && watched(String((args[0] && args[0].url) || args[0] || ''))) {
        promise.then((response) => { if (response.body) return readBody(response.clone()); }).catch(() => {});
      }
    } catch {}
    return promise;
  };

  // The first posts arrive inside the HTML, which can also take a minute to finish.
  const seen = new WeakSet();
  let waitingScripts = new Set();
  function readScripts(all) {
    for (const script of document.querySelectorAll('script[type="application/json"]')) {
      if (!seen.has(script)) { seen.add(script); waitingScripts.add(script); }
    }
    for (const script of waitingScripts) {
      // Something after it in the page means the browser has read it to its end.
      const complete = all || !script.isConnected || script.nextSibling || script.parentNode.nextSibling;
      if (!complete) continue;
      waitingScripts.delete(script);
      report(script.textContent || '');
    }
  }

  let timer = 0;
  const observer = new MutationObserver(() => { timer ||= setTimeout(() => { timer = 0; readScripts(false); }, 250); });
  function finish() {
    observer.disconnect();
    clearTimeout(timer);
    readScripts(true);
    waitingScripts = new Set();
  }
  if (document.readyState === 'loading') {
    observer.observe(document, { childList: true, subtree: true });
    document.addEventListener('DOMContentLoaded', finish);
  } else finish();
})();
