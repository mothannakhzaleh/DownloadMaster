// Small XML reader for DASH manifests: elements, attributes and text. It exists because DOMParser is
// missing in service workers and in node, and a manifest needs nothing more. No DTDs, no entities
// beyond the predefined ones and character references, so there is nothing to expand or fetch.

// Starts only where a name can start: otherwise a long run without "=" is tried again from every letter.
const ATTRIBUTE = /(?<![^\s\/"'])([^\s=\/"']+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
const ENTITIES = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" };

const localName = (name) => name.slice(name.indexOf(':') + 1);

function decode(text) {
  return text.replace(/&(?:#x([0-9a-f]{1,6})|#(\d{1,7})|(amp|lt|gt|quot|apos));/gi, (all, hex, dec, name) => {
    if (name) return ENTITIES[name.toLowerCase()];
    const code = hex ? parseInt(hex, 16) : Number(dec);
    return code <= 0x10ffff ? String.fromCodePoint(code) : all;
  });
}

const invalid = () => new Error('The manifest is not valid XML.');

/** Position of the ">" that ends the tag starting at `from`; one inside quotes does not count. */
function tagEnd(source, from) {
  let end = -1;
  for (let at = from; ;) {
    // Only when a quoted part ran past it: searching again after every quote takes far too long for many quotes.
    if (end < at) end = source.indexOf('>', at);
    if (end < 0) throw invalid();
    let quote = -1;
    for (let i = at; i < end; i++) {
      const c = source[i];
      if (c === '"' || c === "'") { quote = i; break; }
    }
    if (quote < 0) return end;
    const close = source.indexOf(source[quote], quote + 1);
    if (close < 0) throw invalid();
    at = close + 1;
  }
}

/**
 * Returns the root element: { name, attrs, children, text }. Namespace prefixes are dropped. Walks through
 * the text once: manifests come from any website, and must not be able to keep the browser busy.
 */
export function parseXml(input) {
  const source = String(input);
  const root = { name: '', attrs: {}, children: [], text: '' };
  const stack = [root];
  const skipTo = (mark, from) => {
    const at = source.indexOf(mark, from);
    if (at < 0) throw invalid();
    return at;
  };

  for (let at = 0; at < source.length;) {
    const parent = stack[stack.length - 1];
    if (source[at] !== '<') {
      const next = source.indexOf('<', at);
      const end = next < 0 ? source.length : next;
      parent.text += decode(source.slice(at, end));
      at = end;
    } else if (source.startsWith('<!--', at)) {
      at = skipTo('-->', at + 4) + 3;
    } else if (source.startsWith('<![CDATA[', at)) {
      const end = skipTo(']]>', at + 9);
      parent.text += source.slice(at + 9, end);
      at = end + 3;
    } else if (source.startsWith('<?', at)) {
      at = skipTo('?>', at + 2) + 2;
    } else if (source.startsWith('<!', at)) {
      at = skipTo('>', at) + 1;
    } else if (source[at + 1] === '/') {
      const end = skipTo('>', at);
      if (stack.length < 2 || parent.name !== localName(source.slice(at + 2, end).trim())) throw invalid();
      stack.pop();
      at = end + 1;
    } else {
      const end = tagEnd(source, at + 1);
      const tag = source.slice(at + 1, end);
      const name = /^[^\s\/<>"'=]+/.exec(tag)?.[0];
      if (!name) throw invalid();
      const element = { name: localName(name), attrs: {}, children: [], text: '' };
      for (const [, key, double, single] of tag.slice(name.length).matchAll(ATTRIBUTE)) {
        // xmlns:x / xlink:href keep their prefix; everything DASH itself uses has none.
        element.attrs[key] = decode(double ?? single);
      }
      parent.children.push(element);
      if (!tag.endsWith('/')) stack.push(element);
      at = end + 1;
    }
  }

  if (stack.length !== 1 || !root.children.length) throw invalid();
  return root.children[0];
}

export const childrenOf = (element, name) => (element ? element.children.filter((c) => c.name === name) : []);
export const childOf = (element, name) => (element ? element.children.find((c) => c.name === name) : undefined);
