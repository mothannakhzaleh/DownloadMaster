/** Resolves a manifest reference and refuses anything that isn't plain http(s). */
export function resolveUrl(reference, base) {
  let url;
  try {
    url = new URL(String(reference).trim(), base);
  } catch {
    throw new Error('The stream contains an invalid address.');
  }
  if (url.protocol !== 'http:' && url.protocol !== 'https:') {
    throw new Error(`The stream points to an unsupported address (${url.protocol}).`);
  }
  return url.href;
}
