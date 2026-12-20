import { HEALTH_TEXT } from './health.js';
import { savedVideos, openFolder, listFormats, createDownload, playDownload, getSettings } from './api.js';
import { openList, OFFLINE_TEXT } from './applist.js';
import { openListView } from './panel.js';
import { savedSource, savedDetails, formatsOutcome, createOutcome, playOutcome, createBody, listText, sizeText, duplicateText } from './picker.js';
import { CAPTURE_DEFAULT, cookieHeader } from './capture.js';
import { showPickerNotice } from './captureNotice.js';
import { playerHeaders } from './player.js';
import { entryKey, isFresh, preparedText } from './prepare.js';
import { offlineText, STARTING_TEXT } from './launch.js';
import { PAIRING_TEXT } from './pairing.js';

const KIND_TEXT = { page: 'page', mp4: 'mp4', webm: 'webm', hls: 'hls', dash: 'dash', video: 'video' };

/** Player headers for a Detected Video: its Referer / Origin, Chrome's user agent, the cookies for its media URL. */
async function headersFor(video) {
  if (!video.mediaUrl) return {};
  const cookies = await chrome.cookies.getAll({ url: video.mediaUrl }).catch(() => []);
  return playerHeaders(video, { cookies: cookieHeader(cookies), userAgent: navigator.userAgent });
}

// Bumped on every click so a slow answer for an earlier Detected Video is ignored.
let pickSeq = 0;

// The tab's Prepared Formats ({ [key]: Prepared }, see prepare.js), kept up to date while the popup is open.
let tabId;
let prepared = {};
const detailLines = new Map(); // key -> { node, base }

function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children);
  return node;
}

function showPanel(...children) {
  const panel = document.getElementById('format-panel');
  panel.hidden = false;
  panel.replaceChildren(...children);
}

function showMessage(text, className = 'note') {
  showPanel(el('p', { className, textContent: text }));
}

/**
 * List Formats for a click: the answer the worker prepared, the one it's getting, or a new request it starts at once.
 * If the worker can't be reached, the popup asks the App itself.
 */
async function formatsFor(video, headers) {
  try {
    const r = await chrome.runtime.sendMessage({ type: 'formats', tabId, video });
    if (r) return r;
  } catch (e) {
    console.warn('worker unreachable, asking the App directly', e);
  }
  return listFormats(video, headers);
}

/** Clicked Detected Video ({ pageUrl, mediaUrl, kind, label }) → List Formats → picker. */
async function onDetectedVideoClick(video) {
  const seq = ++pickSeq;
  const kept = prepared[entryKey(video)];
  const ready = isFresh(kept, Date.now());
  if (!ready) showPanel(el('p', { className: 'loading' }, el('span', { className: 'spinner' }), 'Asking the App for Formats…'));
  const headers = await headersFor(video);
  const out = formatsOutcome(ready ? kept.response : await formatsFor(video, headers), video);
  if (seq !== pickSeq) return;
  if (out.kind === 'formats') renderPicker(out.listed, seq, headers);
  else if (out.kind === 'not-supported')
    showPanel(
      el('p', { className: 'note error', textContent: 'No Formats found: this video is not supported.' }),
      el('p', { className: 'muted', textContent: out.message }),
    );
  else showMessage(out.message, 'note error');
}

function renderPicker(listed, seq, headers) {
  const options = listed.formats.map((f, i) =>
    el(
      'label',
      { className: 'format' },
      el('input', { type: 'radio', name: 'format', value: String(i), checked: i === 0 }),
      el('span', { className: 'label', textContent: f.label }),
      el('span', { className: 'muted', textContent: sizeText(f.approxSizeBytes) }),
    ),
  );
  const button = el('button', { type: 'submit', value: 'download', textContent: 'Download' });
  const watch = el('button', { type: 'submit', value: 'watch', className: 'primary', textContent: 'Download & watch' });
  const buttons = [button, watch];
  const result = el('div');
  const form = el(
    'form',
    {},
    el('p', { className: 'title', textContent: listed.title }),
    ...options,
    el('div', { className: 'actions' }, button, watch),
    result,
  );
  form.addEventListener('submit', (e) => {
    e.preventDefault();
    const chosen = listed.formats[Number(new FormData(form).get('format'))];
    send(createBody(listed, chosen, false, headers), buttons, result, seq, e.submitter === watch);
  });
  showPanel(form);
}

function spinner(text) {
  return el('p', { className: 'loading' }, el('span', { className: 'spinner' }), text);
}

async function send(body, buttons, result, seq, andWatch) {
  for (const b of buttons) b.disabled = true;
  result.replaceChildren(spinner('Sending to the App…'));
  const out = createOutcome(await createDownload(body));
  const notice = showPickerNotice(out, tab).catch(() => false);
  if (seq !== pickSeq) return;
  if (out.kind === 'created') {
    return finishDownload(out.download, seq, andWatch, notice);
  } else if (out.kind === 'duplicate') {
    const again = el('button', { type: 'button', textContent: 'Download anyway' });
    again.addEventListener('click', () => {
      again.disabled = true;
      send({ ...body, force: true }, buttons, result, seq, andWatch);
    });
    const actions = [again];
    if (out.download?.id != null) { // still in the list
      const watchIt = el('button', { type: 'button', className: andWatch ? 'primary' : '', textContent: 'Watch it' });
      watchIt.addEventListener('click', () => finishDownload(out.download, seq, true, false));
      actions.unshift(watchIt);
    }
    result.replaceChildren(
      el('p', { className: 'note warn', textContent: duplicateText(out.previous, out.download, Date.now()) }),
      el('div', { className: 'actions' }, ...actions),
    );
  } else {
    for (const b of buttons) b.disabled = false;
    result.replaceChildren(el('p', { className: 'note error', textContent: out.message }));
  }
}

/** The clear sign it started: what was added, and a way to see it in the list. */
function showAdded(download) {
  const open = el('button', { type: 'button', className: 'primary', textContent: 'Open download list' });
  open.addEventListener('click', () => openListFromPopup(open));
  showPanel(
    el('p', { className: 'note ok added', textContent: `Added to your downloads: "${download.title}"` }),
    el('p', { className: 'muted', textContent: `${download.state === 'Waiting' ? 'It starts when a place is free' : 'It is downloading now'}. You can close this popup.` }),
    el('div', { className: 'actions' }, open),
  );
}

/** Start VLC without waiting for the card. Keep the popup open for playback problems. */
async function finishDownload(download, seq, andWatch, notice) {
  if (andWatch) showPanel(spinner(`Starting "${download.title}" in VLC…`));
  const [shown, response] = await Promise.all([notice, andWatch ? playDownload(download.id) : null]);
  if (seq !== pickSeq) return;
  const finished = download.state === 'Done';
  const out = andWatch ? playOutcome(response, shown || finished) : null;
  if (shown && (!out || out.kind === 'playing')) return window.close();
  if (!out) return showAdded(download);
  if (out.kind === 'playing') {
    showMessage(finished ? 'VLC is starting.' : `${out.message} You can close this popup.`, 'note ok');
    return response.body?.download;
  } else if (out.kind === 'link') {
    const link = el('input', { type: 'text', readOnly: true, value: out.url, className: 'play-link' });
    const copy = el('button', { type: 'button', textContent: 'Copy player link' });
    copy.addEventListener('click', async () => {
      link.select();
      await navigator.clipboard.writeText(out.url).catch(() => document.execCommand('copy'));
      copy.textContent = 'Copied';
    });
    showPanel(
      el('p', { className: 'note warn', textContent: out.message }),
      el('p', { className: 'muted', textContent: shown || finished ? 'Open this link in a player.' : 'The download is running. Open this link in a player.' }),
      link,
      copy,
    );
  } else if (out.kind === 'not-yet') showMessage(shown ? out.message : `Download accepted. ${out.message}.`, 'note warn');
  else showMessage(out.message, 'note error');
}

function renderStatus(health, start, pair) {
  const node = document.getElementById('status');
  if (health === 'paired') {
    node.className = 'status'; // .starting sets display: flex, which would keep it showing
    node.hidden = true;
    return;
  }
  node.hidden = false;
  node.className = health === 'offline' ? 'status offline' : 'status';
  // A pair that was tried and didn't work says why (e.g. the App never ran); else the usual Health text.
  const pairText = pair && pair.kind !== 'paired' ? pair.message : null;
  node.textContent = health === 'offline' ? offlineText(start, HEALTH_TEXT.offline) : pairText ?? HEALTH_TEXT[health];
}

function renderStarting(text = STARTING_TEXT) {
  const node = document.getElementById('status');
  node.hidden = false;
  node.className = 'status starting';
  node.replaceChildren(el('span', { className: 'spinner' }), text);
}

/** Starts the App through the worker if it isn't answering. Resolves with { health, start?, videos }. */
function startApp() {
  return chrome.runtime.sendMessage({ type: 'start-app', tabId }).catch((e) => ({
    health: 'offline',
    start: { kind: 'failed', message: `The App could not start: ${e?.message ?? e}` },
  }));
}

function savedCard(download, video) {
  const details = el('div', { textContent: savedDetails(download) });
  const formats = el('button', { type: 'button', textContent: 'Choose another format' });
  formats.addEventListener('click', () => onDetectedVideoClick(video));
  const play = el('button', { type: 'button', className: 'primary', textContent: download.resumeSeconds > 0 && download.trackPlayback ? 'Resume' : 'Play' });
  const folder = el('button', { type: 'button', textContent: 'Show in folder' });
  const card = el('div', { className: 'note ok saved' },
    el('strong', { textContent: 'Already downloaded' }),
    el('div', { className: 'name', textContent: download.title }),
    details,
    el('div', { className: 'actions' }, play, folder, formats));
  card.addEventListener('click', e => e.stopPropagation());
  play.addEventListener('click', async () => {
    play.disabled = true;
    const updated = await finishDownload({ ...download, state: 'Done' }, ++pickSeq, true, false);
    if (updated) details.textContent = savedDetails(updated);
    play.disabled = false;
  });
  folder.addEventListener('click', async () => {
    folder.disabled = true;
    const result = await openFolder(download.id);
    folder.disabled = false;
    if (result.status !== 204) showMessage(result.body?.message || 'Could not show the saved file.', 'note error');
  });
  return card;
}

function renderVideos(videos, health) {
  const list = document.getElementById('videos');
  list.replaceChildren();
  detailLines.clear();
  const targets = [];
  document.getElementById('empty').hidden = videos.length > 0;
  for (const video of videos) {
    const { name, detail } = listText(video);
    const li = document.createElement('li');
    li.title = `${name}\n${video.mediaUrl ?? video.pageUrl}`;
    const kind = document.createElement('span');
    kind.className = 'kind';
    kind.textContent = KIND_TEXT[video.kind] ?? video.kind;
    const detailNode = el('div', { className: 'detail muted' });
    detailLines.set(entryKey(video), { node: detailNode, base: detail });
    const text = el('div', { className: 'video-text' }, el('div', { className: 'name', textContent: name }), detailNode);
    li.append(kind, text);
    targets.push(text);
    li.addEventListener('click', () => onDetectedVideoClick(video));
    list.append(li);
  }
  renderPrepared();
  if (health === 'paired' && videos.length) {
    savedVideos(videos.map(savedSource)).then(({ status, body }) => {
      if (status !== 200 || !Array.isArray(body)) return;
      body.forEach((download, i) => {
        if (download?.id && targets[i]?.isConnected) targets[i].append(savedCard(download, videos[i]));
      });
    });
  }
}

/** Each entry's detail line with what's known of its Formats: "Stream · master.m3u8 · up to 720p". */
function renderPrepared() {
  for (const [key, { node, base }] of detailLines) {
    const extra = preparedText(prepared[key], Date.now());
    node.textContent = extra ? `${base} · ${extra}` : base;
    node.classList.toggle('ready', prepared[key]?.state === 'ready' && !!extra);
  }
}

chrome.storage.onChanged.addListener((changes, area) => {
  if (area !== 'session' || !changes.prepared) return;
  prepared = changes.prepared.newValue?.[tabId] ?? {};
  renderPrepared();
});

// "Open download list": the side panel (it starts the App itself). Without one: brings the App's page forward
// in a tab (or opens it), and says so here when the App isn't running.
const openListButton = document.getElementById('open-list');
let popupWindowId = null; // known before any click: sidePanel.open must be called at once, within the click
chrome.windows.getCurrent().then((w) => { popupWindowId = w.id; }).catch(() => {});
chrome.commands
  .getAll()
  .then((cmds) => {
    const key = cmds.find((c) => c.name === 'open-download-list')?.shortcut;
    if (key) openListButton.title = `Shortcut: ${key}`;
  })
  .catch(() => {});
openListButton.addEventListener('click', () => openListFromPopup(openListButton));

function openListFromPopup(button) {
  openListView({ windowId: popupWindowId, fallback: () => openListInTab(button) })
    .then((shown) => shown === 'panel' && window.close());
}

async function openListInTab(button) {
  button.disabled = true;
  const { start } = await startApp();
  const { port } = await getSettings();
  const { id: windowId } = await chrome.windows.getCurrent();
  const out = await openList({ port, windowId });
  if (out !== 'offline') return window.close();
  button.disabled = false;
  const status = document.getElementById('status');
  status.hidden = false;
  status.className = 'status offline';
  status.textContent = offlineText(start, OFFLINE_TEXT);
}

document.getElementById('open-settings').addEventListener('click', (e) => {
  e.preventDefault();
  chrome.runtime.openOptionsPage();
});

// "Take over Chrome downloads" switch (Captured Downloads), remembered in extension storage.
const captureBox = document.getElementById('capture');
const { captureEnabled = CAPTURE_DEFAULT } = await chrome.storage.local.get('captureEnabled');
captureBox.checked = captureEnabled;
captureBox.addEventListener('change', () => chrome.storage.local.set({ captureEnabled: captureBox.checked }));

const [tab] = await chrome.tabs.query({ active: true, currentWindow: true });
tabId = tab?.id;
({ prepared = {} } = await chrome.storage.session.get('prepared'));
prepared = prepared[tabId] ?? {};
const opened = await chrome.runtime.sendMessage({ type: 'popup-opened', tabId });
renderStatus(opened.health);
renderVideos(opened.videos, opened.health);
if (opened.health !== 'paired') {
  // Pair and start on demand: Chrome pairs and starts the App; the list shows what the tab found meanwhile.
  renderStarting(opened.health === 'offline' ? STARTING_TEXT : PAIRING_TEXT);
  const { health, start, pair, videos } = await startApp();
  renderStatus(health, start, pair);
  renderVideos(videos ?? opened.videos, health);
}
