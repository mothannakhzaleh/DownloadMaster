// Temporary files in the extension's private storage (OPFS), so a long video doesn't sit in memory.
// Every transfer holds a Web Lock named after its id. The browser drops the lock when the tab closes or
// crashes, so any file whose lock is free is a leftover and can go.

const FOLDER = 'transfers';
const LOCK = 'dm-transfer-';

const folder = async () => (await navigator.storage.getDirectory()).getDirectoryHandle(FOLDER, { create: true });

/** Takes the lock for this page's lifetime and returns the transfer id. */
export async function claimTransfer() {
  const id = crypto.randomUUID().replaceAll('-', '');
  if (navigator.locks) {
    await new Promise((resolve) => {
      navigator.locks.request(LOCK + id, () => { resolve(); return new Promise(() => {}); }).catch(resolve);
    });
  }
  return id;
}

/** Deletes files left by tabs that are gone. */
export async function removeLeftovers() {
  if (!navigator.storage?.getDirectory || !navigator.locks) return 0;
  const { held } = await navigator.locks.query();
  const active = new Set(held.map((l) => l.name));
  const directory = await folder();
  let removed = 0;
  for await (const name of directory.keys()) {
    if (active.has(LOCK + name.slice(0, 32))) continue;
    await directory.removeEntry(name).then(() => removed++, () => {});
  }
  return removed;
}

/** For browsers and private windows without OPFS: keeps the file in memory. */
class MemorySink {
  #parts = [];
  async write(bytes) { this.#parts.push(bytes.slice()); }
  async patch(at, bytes) {
    for (const part of this.#parts) {
      if (at < part.length) { part.set(bytes, at); return; }
      at -= part.length;
    }
  }
  async close() {}
  async discard() { this.#parts = []; }
  async file() { return new Blob(this.#parts); }
}

class DiskSink {
  #length = 0;
  constructor(directory, name, handle, writable) { Object.assign(this, { directory, name, handle, writable }); }
  async write(bytes) {
    await this.writable.write(bytes);
    this.#length += bytes.length;
  }
  async patch(position, data) {
    await this.writable.write({ type: 'write', position, data });
    await this.writable.seek(this.#length);
  }
  async close() { await this.writable.close(); }
  async discard() {
    await this.writable.abort().catch(() => {});
    await this.directory.removeEntry(this.name).catch(() => {});
  }
  async file() { return this.handle.getFile(); }
}

let counter = 0;
export async function openSink(transferId) {
  let directory;
  try {
    directory = await folder();
  } catch {
    return new MemorySink();
  }
  const name = `${transferId}-${++counter}`;
  const handle = await directory.getFileHandle(name, { create: true });
  if (!handle.createWritable) {
    await directory.removeEntry(name);
    return new MemorySink();
  }
  return new DiskSink(directory, name, handle, await handle.createWritable());
}
