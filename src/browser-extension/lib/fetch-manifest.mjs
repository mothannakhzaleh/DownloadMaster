/** Fetches a manifest as text; resolves to { text, url } with the address after redirects. */
export async function fetchManifest(url, { signal, cache = 'no-store' } = {}) {
  const timeout = AbortSignal.timeout(20000);
  const response = await fetch(url, {
    credentials: 'include', cache, signal: signal ? AbortSignal.any([signal, timeout]) : timeout
  });
  if (!response.ok) {
    response.body?.cancel().catch(() => {});
    throw new Error(response.status === 401 || response.status === 403
      ? `The site refused access to this stream (HTTP ${response.status}). Reload the page and try again.`
      : `The site answered HTTP ${response.status} for this stream.`);
  }
  return { text: await response.text(), url: response.url || url };
}
