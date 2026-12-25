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

/** An address of this computer or a local network. Names that only resolve to one can't be recognised here. */
export function isLocalAddress(address) {
  let host;
  try { host = new URL(address).hostname.toLowerCase().replace(/\.$/, ''); } catch { return true; }
  if (host.startsWith('[')) {
    const v6 = host.slice(1, -1);
    return v6 === '::' || v6 === '::1' || /^(f[cd]|fe[89ab]|::ffff:)/.test(v6);
  }
  const v4 = /^(\d+)\.(\d+)\.\d+\.\d+$/.exec(host); // URL already turned 0x7f.1 and 2130706433 into this form
  if (v4) {
    const [a, b] = [Number(v4[1]), Number(v4[2])];
    return a === 0 || a === 10 || a === 127 || (a === 169 && b === 254) || (a === 172 && b >= 16 && b <= 31)
      || (a === 192 && b === 168) || (a === 100 && b >= 64 && b <= 127);
  }
  return !host.includes('.') || /\.(localhost|local|lan|internal|home|home\.arpa)$/.test(host);
}

/** A playlist from the internet must not send the browser to the user's router or own programs. */
export function checkReach(address, from) {
  if (isLocalAddress(address) && !isLocalAddress(from)) throw new Error('The stream points to an address on your local network, so it was refused.');
  return address;
}
