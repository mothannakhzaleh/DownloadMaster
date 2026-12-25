// Small XML reader for DASH manifests: elements, attributes and text. It exists because DOMParser is
// missing in service workers and in node, and a manifest needs nothing more. No DTDs, no entities
// beyond the predefined ones and character references, so there is nothing to expand or fetch.

const TOKEN = /<!--[\s\S]*?-->|<!\[CDATA\[([\s\S]*?)\]\]>|<\?[\s\S]*?\?>|<!DOCTYPE[^>]*>|<\/\s*([^\s>]+)\s*>|<([^\s\/>!?]+)((?:"[^"]*"|'[^']*'|[^"'>])*)>|([^<]+)/g;
const ATTRIBUTE = /([^\s=\/"']+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g;
const ENTITIES = { amp: '&', lt: '<', gt: '>', quot: '"', apos: "'" };

const localName = (name) => name.slice(name.indexOf(':') + 1);

function decode(text) {
  return text.replace(/&(?:#x([0-9a-f]{1,6})|#(\d{1,7})|(amp|lt|gt|quot|apos));/gi, (all, hex, dec, name) => {
    if (name) return ENTITIES[name.toLowerCase()];
    const code = hex ? parseInt(hex, 16) : Number(dec);
    return code <= 0x10ffff ? String.fromCodePoint(code) : all;
  });
}

/** Returns the root element: { name, attrs, children, text }. Namespace prefixes are dropped. */
export function parseXml(source) {
  const root = { name: '', attrs: {}, children: [], text: '' };
  const stack = [root];

  for (const [, cdata, close, open, rawAttributes, text] of String(source).matchAll(TOKEN)) {
    const parent = stack[stack.length - 1];
    if (cdata !== undefined) parent.text += cdata;
    else if (text !== undefined) parent.text += decode(text);
    else if (close !== undefined) {
      if (stack.length < 2 || parent.name !== localName(close)) throw new Error('The manifest is not valid XML.');
      stack.pop();
    } else if (open !== undefined) {
      const element = { name: localName(open), attrs: {}, children: [], text: '' };
      for (const [, key, double, single] of rawAttributes.matchAll(ATTRIBUTE)) {
        // xmlns:x / xlink:href keep their prefix; everything DASH itself uses has none.
        element.attrs[key] = decode(double ?? single);
      }
      parent.children.push(element);
      if (!rawAttributes.trimEnd().endsWith('/')) stack.push(element);
    }
  }

  if (stack.length !== 1 || !root.children.length) throw new Error('The manifest is not valid XML.');
  return root.children[0];
}

export const childrenOf = (element, name) => (element ? element.children.filter((c) => c.name === name) : []);
export const childOf = (element, name) => (element ? element.children.find((c) => c.name === name) : undefined);
