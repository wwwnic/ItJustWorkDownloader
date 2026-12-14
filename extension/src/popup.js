import { HEALTH_TEXT } from './health.js';
import { listFormats, createDownload, playDownload, getSettings } from './api.js';
import { openList, OFFLINE_TEXT } from './applist.js';
import { openListView } from './panel.js';
import { formatsOutcome, createOutcome, playOutcome, createBody, listText, sizeText, duplicateText } from './picker.js';
import { CAPTURE_DEFAULT, cookieHeader } from './capture.js';
import { playerHeaders } from './player.js';
import { entryKey, isFresh, preparedText } from './prepare.js';
import { offlineText, STARTING_TEXT } from './launch.js';
import { withPlayers, rowFacts } from './players.js';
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
const rows = new Map(); // key -> { detail, base, pic, video }
// The tab's Players ({ players, hits }, see players.js), and whether its page plays an unlisted stream (YouTube).
let tabPlayers;
let pagePlayer = false;
let listed = []; // the videos as the worker listed them (spotted order)
let chosen = null; // the video chosen with the "Download" button on the page: first, its picker open

function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children);
  return node;
}

// The format picker opens right under the row clicked, so a long list needs no scrolling to reach it.
const panel = document.getElementById('format-panel');
const panelRow = el('li', { className: 'panel-row' });
let selectedKey = null; // the row whose picker is open

function showPanel(...children) {
  panel.hidden = false;
  panel.replaceChildren(...children);
  keepInView();
}

/** Puts the picker under the selected row (after a new render too), or back under the list when the row is gone. */
function placePanel() {
  for (const li of document.querySelectorAll('#videos li.selected')) li.classList.remove('selected');
  const row = selectedKey && rows.get(selectedKey)?.li;
  if (!row) {
    panelRow.remove();
    document.getElementById('empty').after(panel);
    return;
  }
  row.classList.add('selected');
  panelRow.append(panel);
  row.after(panelRow);
}

/** Scrolls so the picker shows in full, keeping its row in sight (the row wins when both don't fit). */
function keepInView() {
  const row = rows.get(selectedKey)?.li;
  if (!row?.isConnected || panel.hidden) return;
  const top = row.getBoundingClientRect().top;
  const bottom = panel.getBoundingClientRect().bottom;
  if (top < 0) window.scrollBy(0, top - 4);
  else if (bottom > window.innerHeight) window.scrollBy(0, Math.min(bottom - window.innerHeight + 4, top - 4));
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
  selectedKey = entryKey(video);
  placePanel();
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
  if (seq !== pickSeq) return;
  if (out.kind === 'created') {
    if (andWatch) return play(out.download, seq);
    showAdded(out.download);
  } else if (out.kind === 'duplicate') {
    const again = el('button', { type: 'button', textContent: 'Download anyway' });
    again.addEventListener('click', () => {
      again.disabled = true;
      send({ ...body, force: true }, buttons, result, seq, andWatch);
    });
    const actions = [again];
    if (out.download?.id != null) { // still in the list
      const watchIt = el('button', { type: 'button', className: andWatch ? 'primary' : '', textContent: 'Watch it' });
      watchIt.addEventListener('click', () => play(out.download, seq));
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

/** Play the Download in VLC (it keeps downloading); shows the link to copy when VLC can't be started. */
async function play(download, seq) {
  showPanel(spinner(`Starting "${download.title}" in VLC…`));
  const out = playOutcome(await playDownload(download.id));
  if (seq !== pickSeq) return;
  if (out.kind === 'playing') showMessage(`${out.message} You can close this popup.`, 'note ok');
  else if (out.kind === 'link') {
    const link = el('input', { type: 'text', readOnly: true, value: out.url, className: 'play-link' });
    const copy = el('button', { type: 'button', textContent: 'Copy link' });
    copy.addEventListener('click', async () => {
      link.select();
      await navigator.clipboard.writeText(out.url).catch(() => document.execCommand('copy'));
      copy.textContent = 'Copied';
    });
    showPanel(
      el('p', { className: 'note warn', textContent: out.message }),
      el('p', { className: 'muted', textContent: 'The Download is going. Open this link in a player while it downloads:' }),
      link,
      copy,
    );
  } else if (out.kind === 'not-yet') showMessage(`Download accepted. ${out.message}.`, 'note warn');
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

const UNMATCHED_TEXT = {
  now: "The video playing now isn't matched to a row yet.",
  last: "The video you played last isn't matched to a row.",
};

/**
 * The tab's Detected Videos, the video playing now (or played last) first and marked, each with a picture, its
 * length and quality where known. The order is set here, when the popup opens; later changes only update the facts.
 */
function renderVideos(videos) {
  listed = videos;
  const list = document.getElementById('videos');
  list.replaceChildren();
  rows.clear();
  const { videos: found, unmatched } = withPlayers(videos, tabPlayers, Date.now(), { pagePlayer });
  const ordered = chosen ? [{ ...chosen, seen: null }, ...found.filter((v) => entryKey(v) !== entryKey(chosen))] : found;
  document.getElementById('empty').hidden = ordered.length > 0;
  const note = document.getElementById('unmatched');
  note.hidden = !unmatched || videos.length === 0;
  note.textContent = unmatched ? UNMATCHED_TEXT[unmatched] : '';
  for (const { seen, ...video } of ordered) {
    const isChosen = chosen && entryKey(video) === entryKey(chosen);
    const { name, detail } = isChosen ? chosenText(chosen) : listText(video);
    const li = document.createElement('li');
    li.title = `${name}\n${video.mediaUrl ?? video.pageUrl}`;
    const pic = el('div', { className: 'pic' });
    const detailNode = el('div', { className: 'detail muted' });
    const text = el('div', { className: 'video-text' });
    const pinned = seen?.pinned;
    if (isChosen) {
      li.classList.add('chosen');
      text.append(el('div', { className: 'chosen-label', textContent: '⬇ Chosen on the page' }));
    } else if (pinned) {
      li.classList.add('pinned');
      text.append(el('div', { className: 'pinned-label', textContent: pinned === 'now' ? '▶ Playing now' : 'Played last' }));
    }
    text.append(el('div', { className: 'name', textContent: name }), detailNode);
    rows.set(entryKey(video), { li, detail: detailNode, base: detail, pic, video });
    li.append(pic, text);
    li.addEventListener('click', () => onDetectedVideoClick(video));
    list.append(li);
  }
  placePanel();
  renderFacts();
}

/** The chosen video's lines: the page's title, and where it downloads from (its own link, the page, its file). */
function chosenText(video) {
  if (video.how !== 'link') return listText(video);
  let where = video.pageUrl;
  try {
    const u = new URL(video.pageUrl);
    where = u.pathname + u.search;
  } catch {
    // keep the whole address
  }
  return { name: video.label, detail: `Its own link · ${where}` };
}

/** The picture box: the video's picture with its length over the corner, else its kind ("MP4"). */
function renderPic(pic, video, facts) {
  const want = `${facts.picture}|${facts.length}`;
  if (pic.dataset.shown === want) return; // unchanged: no flicker
  pic.dataset.shown = want;
  const parts = [];
  if (facts.picture) {
    const img = el('img', { src: facts.picture, alt: '', referrerPolicy: 'no-referrer' });
    img.addEventListener('error', () => { img.remove(); pic.classList.remove('has-picture'); pic.prepend(KIND_TEXT[video.kind] ?? video.kind); });
    parts.push(img);
  } else {
    parts.push(KIND_TEXT[video.kind] ?? video.kind);
  }
  if (facts.length) parts.push(el('span', { className: 'length', textContent: facts.length }));
  pic.classList.toggle('has-picture', !!facts.picture);
  pic.replaceChildren(...parts);
}

/**
 * Each row's picture and length, and its detail line with what's known of its Formats ("Stream · master.m3u8 · up
 * to 720p"), or the height the page plays it at when they don't name one or aren't known yet ("· 720p").
 */
function renderFacts() {
  const now = Date.now();
  const seen = new Map(withPlayers(listed, tabPlayers, now, { pagePlayer }).videos.map((v) => [entryKey(v), v.seen]));
  for (const [key, row] of rows) {
    const facts = rowFacts({ ...row.video, seen: seen.get(key) ?? null }, isFresh(prepared[key], now) ? prepared[key].response : undefined);
    renderPic(row.pic, row.video, facts);
    // The Formats' best height ("up to 720p"); where they name none ("Original (mp4)"), the height the page plays.
    const known = preparedText(prepared[key], now);
    const extra = facts.quality && (!known || (prepared[key]?.state === 'ready' && !/\d+p\b/.test(known))) ? facts.quality : known;
    row.detail.textContent = extra ? `${row.base} · ${extra}` : row.base;
    row.detail.classList.toggle('ready', prepared[key]?.state === 'ready' && !!known);
  }
}

chrome.storage.onChanged.addListener((changes, area) => {
  if (area !== 'session') return;
  if (changes.prepared) prepared = changes.prepared.newValue?.[tabId] ?? {};
  const players = changes[`players:${tabId}`]; // the worker keeps one key per tab
  if (players) tabPlayers = players.newValue;
  if (changes.prepared || players) renderFacts();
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
tabPlayers = (await chrome.storage.session.get(`players:${tabId}`))[`players:${tabId}`];
const opened = await chrome.runtime.sendMessage({ type: 'popup-opened', tabId });
pagePlayer = !!opened.pagePlayer;
chosen = opened.chosen ?? null;
renderStatus(opened.health);
renderVideos(opened.videos);
if (opened.health !== 'paired') {
  // Pair and start on demand: Chrome pairs and starts the App; the list shows what the tab found meanwhile.
  renderStarting(opened.health === 'offline' ? STARTING_TEXT : PAIRING_TEXT);
  const { health, start, pair, videos } = await startApp();
  renderStatus(health, start, pair);
  renderVideos(videos ?? opened.videos);
}
// Chosen with the button on the page: its qualities right away (once the App answers).
if (chosen && selectedKey == null) onDetectedVideoClick(chosen);
