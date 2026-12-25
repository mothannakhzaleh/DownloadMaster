/** A name every desktop file system accepts, from a page title. */
export function safeFileName(title, fallback = 'video') {
  const clean = String(title || '')
    .replace(/[\u0000-\u001f\u007f-\u009f\u200b-\u200f\u202a-\u202e\u2060-\u2069\ufeff]/g, '')
    .replace(/[\\/:*?"<>|~%]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  const short = Array.from(clean).slice(0, 120).join('').replace(/^[.\s]+|[.\s]+$/g, '');
  if (!short) return fallback;
  return /^(con|prn|aux|nul|com\d|lpt\d)(\.|$)/i.test(short) ? `_${short}` : short;
}
