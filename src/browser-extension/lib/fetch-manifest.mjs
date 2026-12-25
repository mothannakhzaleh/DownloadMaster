const MAX_BYTES = 32 * 1024 * 1024; // a whole day of two-second segments is about 10 MB

async function readText(response, maxBytes) {
  const decoder = new TextDecoder();
  let text = '';
  let bytes = 0;
  for (const reader = response.body.getReader(); ;) {
    const { value, done } = await reader.read();
    if (done) return text + decoder.decode();
    bytes += value.length;
    if (bytes > maxBytes) {
      reader.cancel().catch(() => {});
      throw new Error('The playlist is too large.');
    }
    text += decoder.decode(value, { stream: true });
  }
}

/**
 * Fetches a manifest as text; resolves to { text, url } with the address after redirects.
 * cookies: false for looks the user did not ask for, so that a page can't have requests made with logins.
 */
export async function fetchManifest(url, { signal, cache = 'no-store', cookies = true, maxBytes = MAX_BYTES } = {}) {
  const timeout = AbortSignal.timeout(20000);
  const response = await fetch(url, {
    credentials: cookies ? 'include' : 'omit', cache, signal: signal ? AbortSignal.any([signal, timeout]) : timeout
  });
  if (!response.ok) {
    response.body?.cancel().catch(() => {});
    throw new Error(response.status === 401 || response.status === 403
      ? `The site refused access to this stream (HTTP ${response.status}). Reload the page and try again.`
      : `The site answered HTTP ${response.status} for this stream.`);
  }
  return { text: response.body ? await readText(response, maxBytes) : '', url: response.url || url };
}
