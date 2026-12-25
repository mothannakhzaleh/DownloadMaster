// The downloader tab: quality choice, progress, and the transfer itself. It lives in a page because a
// background worker is stopped after a short idle time, which would cut long downloads off.
import { loadManifest } from '../lib/plan.mjs';
import { Transfer } from '../lib/transfer.mjs';
import { runPlan } from '../lib/engine.mjs';
import { fetchManifest } from '../lib/fetch-manifest.mjs';
import { claimTransfer, openSink, removeLeftovers } from '../lib/storage.mjs';
import { safeFileName } from '../lib/filename.mjs';
import { formatDuration, formatSize } from '../lib/format.mjs';
import { clearReferer, setReferer } from '../lib/referer.mjs';

const $ = (id) => document.getElementById(id);
const MIME = { mp4: 'video/mp4', m4a: 'audio/mp4', ts: 'video/mp2t', webm: 'video/webm', aac: 'audio/aac', mp3: 'audio/mpeg', ac3: 'audio/ac3' };

let job;
let manifest;
let tabId;
let transferId;
let cancel = null; // AbortController while a transfer runs

function setState(text, kind = '') {
  $('state').textContent = text;
  $('state').className = kind;
}

function showNotes(notes) {
  $('notes').replaceChildren(...notes.map((text) => Object.assign(document.createElement('li'), { textContent: text })));
  $('notes').hidden = !notes.length;
}

// ---- options ------------------------------------------------------------------------------------

function fill(select, choices) {
  select.replaceChildren(...choices.map((c) => new Option(c.label, c.id)));
}

let factsVersion = 0;
async function showFacts() {
  const version = ++factsVersion;
  $('facts').textContent = 'Checking…';
  $('start').disabled = true;
  try {
    const plan = await manifest.select($('quality').value, $('audio').value || undefined);
    if (version !== factsVersion) return;
    $('facts').textContent = [
      formatDuration(plan.duration),
      plan.estimatedBytes ? `about ${formatSize(plan.estimatedBytes)}` : '',
      `${plan.parts} part${plan.parts === 1 ? '' : 's'}`
    ].filter(Boolean).join(' · ');
    $('start').disabled = false;
    setState('');
  } catch (error) {
    if (version !== factsVersion) return;
    $('facts').textContent = '';
    setState(message(error), 'bad');
  }
}

function showAudios() {
  const audios = manifest.audiosFor($('quality').value);
  fill($('audio'), audios);
  $('audioRow').hidden = audios.length < 2;
}

async function readStream() {
  $('again').hidden = true;
  $('work').hidden = true;
  $('options').hidden = true;
  showNotes([]);
  setState('Reading the stream…');
  try {
    await setReferer(tabId, job.referrer, tabId);
    manifest = await loadManifest(job.url, fetchManifest);
    fill($('quality'), manifest.videos);
    showAudios();
    $('options').hidden = false;
    await showFacts();
  } catch (error) {
    setState(message(error), 'bad');
    $('again').hidden = ['DrmError', 'LiveError'].includes(error.name);
  }
}

function message(error) {
  if (error?.name === 'QuotaExceededError') return 'There is not enough free disk space for this video.';
  if (error?.name === 'TimeoutError') return 'The site did not answer in time.';
  if (error instanceof TypeError) return 'The site could not be reached. Check your connection and try again.';
  const text = String(error?.message || error);
  return text.charAt(0).toUpperCase() + text.slice(1);
}

// ---- transfer -----------------------------------------------------------------------------------

function progressView(plan, transfer) {
  const samples = [];
  let last = 0;
  return (force) => {
    const now = performance.now();
    if (!force && now - last < 250) return;
    last = now;
    samples.push([now, transfer.bytes]);
    while (samples.length > 2 && now - samples[0][0] > 5000) samples.shift();
    const [then, before] = samples[0];
    const speed = now > then ? Math.max(0, (transfer.bytes - before) / ((now - then) / 1000)) : 0;

    // Parts say how far we are; a single big file only has bytes to go by.
    const whole = plan.tracks.every((t) => t.items.every((i) => i.whole));
    const done = whole && plan.estimatedBytes
      ? Math.min(0.99, transfer.bytes / plan.estimatedBytes)
      : (transfer.doneParts + transfer.missing) / plan.parts;
    if (whole && !plan.estimatedBytes) $('bar').removeAttribute('value');
    else $('bar').value = done;
    const left = speed > 0 && done > 0.02 ? (transfer.bytes / done - transfer.bytes) / speed : 0;
    $('numbers').textContent = [
      formatSize(transfer.bytes) || '0 B',
      whole ? '' : `${transfer.doneParts} of ${plan.parts} parts`,
      speed ? `${formatSize(speed)}/s` : '',
      left > 1 ? `about ${formatDuration(left)} left` : ''
    ].filter(Boolean).join(' · ');
    document.title = `${Math.floor(done * 100)}% · ${job.title || 'DownloadMaster'}`;
  };
}

/** Failed parts wait here together until the user decides once for all of them. */
function stuckView() {
  let waiting = [];
  const answer = (choice) => {
    const all = waiting;
    waiting = [];
    $('stuck').hidden = true;
    for (const w of all) w.resolve(choice === 'skip' && !w.optional ? 'retry' : choice);
  };
  $('retry').onclick = () => answer('retry');
  $('skip').onclick = () => answer('skip');
  return (error, item) => new Promise((resolve) => {
    waiting.push({ resolve, optional: !item.init && !item.required });
    $('skip').hidden = !waiting.some((w) => w.optional);
    $('stuckText').textContent = `${waiting.length} part${waiting.length === 1 ? '' : 's'} could not be downloaded: ${message(error)}`;
    $('stuck').hidden = false;
  });
}

/** Hands the finished file to the browser's own downloads and waits until it has a copy. */
async function save(sink, name, type) {
  const file = await sink.file();
  const url = URL.createObjectURL(file.slice(0, file.size, type));
  try {
    await new Promise((resolve, reject) => {
      let id = null;
      const check = async () => {
        const [item] = id === null ? [] : await chrome.downloads.search({ id });
        if (item?.state === 'complete') settle(resolve);
        else if (item?.state === 'interrupted') {
          settle(reject, new Error(item.error === 'USER_CANCELED' ? 'Saving was cancelled.' : `The browser could not save the file (${item.error}).`));
        }
      };
      const settle = (done, value) => { chrome.downloads.onChanged.removeListener(check); clearInterval(timer); done(value); };
      const timer = setInterval(check, 2000);
      chrome.downloads.onChanged.addListener(check);
      chrome.downloads.download({ url, filename: name, conflictAction: 'uniquify' })
        .then((started) => { id = started; return check(); })
        .catch((error) => settle(reject, error));
    });
  } finally {
    URL.revokeObjectURL(url);
  }
}

async function run() {
  const quality = manifest.videos.find((v) => v.id === $('quality').value);
  const plan = await manifest.select($('quality').value, $('audio').value || undefined);
  const controller = cancel = new AbortController();
  $('options').hidden = true;
  $('work').hidden = false;
  $('cancel').disabled = false;
  $('stuck').hidden = true;
  showNotes([]);
  setState('Downloading…');

  const files = [];
  let update = () => {};
  const transfer = new Transfer({ signal: controller.signal, onProgress: () => update(), onStuck: stuckView() });
  update = progressView(plan, transfer);
  update(true);
  const ticking = setInterval(update, 500); // the speed and the last parts, when nothing arrives

  try {
    const work = runPlan(plan, transfer, async ({ extension, label }) => {
      const sink = await openSink(transferId);
      files.push({ sink, extension, label });
      const discard = sink.discard.bind(sink);
      sink.discard = async () => { files.splice(files.findIndex((f) => f.sink === sink), 1); await discard(); };
      return sink;
    });
    // A cancelled transfer may be waiting for the user's answer about failed parts.
    const cancelled = new Promise((_, reject) => controller.signal.addEventListener('abort', () => reject(controller.signal.reason)));
    const { notes } = await Promise.race([work, cancelled]);
    update(true);

    $('cancel').disabled = true;
    $('bar').value = 1;
    setState('Saving the file…');
    const base = safeFileName(job.title) + (quality?.height ? ` ${quality.height}p` : '');
    for (const { sink, extension, label } of files) {
      await save(sink, `${base}${label ? ` ${label}` : ''}.${extension}`, MIME[extension] || 'application/octet-stream');
    }
    if (transfer.missing) notes.unshift(`${transfer.missing} part${transfer.missing === 1 ? ' is' : 's are'} missing, so the video skips there.`);
    showNotes(notes);
    setState(files.length > 1 ? `Saved ${files.length} files to your downloads.` : 'Saved to your downloads.', 'ok');
    document.title = `Done · ${job.title || 'DownloadMaster'}`;
  } catch (error) {
    if (controller.signal.aborted) setState('Cancelled.');
    else setState(message(error), 'bad');
    document.title = 'DownloadMaster';
    controller.abort();
  } finally {
    cancel = null;
    clearInterval(ticking);
    await Promise.allSettled([...files].map((f) => f.sink.discard())); // discard takes itself off the list
    $('work').hidden = true;
    $('again').hidden = false;
  }
}

// ---- start --------------------------------------------------------------------------------------

async function init() {
  const key = `job:${location.hash.slice(1)}`;
  job = (await chrome.storage.session.get(key))[key];
  if (!job) {
    setState('This download is no longer available. Start it again from the page with the video.', 'bad');
    return;
  }
  $('title').textContent = job.title || 'Download stream';
  $('source').textContent = new URL(job.url).hostname;
  document.title = job.title || 'DownloadMaster';

  tabId = (await chrome.tabs.getCurrent()).id;
  try { await chrome.tabs.update(tabId, { autoDiscardable: false }); } catch { /* not in every browser */ }
  removeLeftovers().catch(() => {});
  transferId = await claimTransfer();

  $('quality').onchange = () => { showAudios(); showFacts(); };
  $('audio').onchange = showFacts;
  $('options').onsubmit = (event) => {
    event.preventDefault();
    if (!cancel) run().catch((error) => setState(message(error), 'bad'));
  };
  $('cancel').onclick = () => cancel?.abort();
  $('again').onclick = readStream;
  addEventListener('beforeunload', (event) => { if (cancel) event.preventDefault(); });
  addEventListener('pagehide', () => clearReferer([tabId]));
  await readStream();
}

init().catch((error) => setState(message(error), 'bad'));
