// Background service worker: spots Detected Videos in each tab's network responses, keeps them per tab,
// keeps the badge in sync, checks App Health periodically, asks the App for the active tab's Formats in advance
// (Prepared Formats), and takes over Chrome downloads (Captured Downloads).
// All listeners are registered synchronously at top level (MV3 requirement).

import { detectedVideoKind } from './detection.js';
import { pageChanged, pageLoaded, tabUpdated, videoDetected, tabClosed, videosFor, pagePlayerSeen } from './tabs.js';
import { badgeFor } from './health.js';
import { playerReported, hitSeen, frameGone, tabGone, pinnedFirst } from './players.js';
import './permalink.js'; // globalThis.DMPermalink (shared with the content script)
import { noteSentHeaders, sentHeadersFor, playerHeaders } from './player.js';
import { checkHealth, createFileDownload, getSettings, listFormats, getAppSettings, putAppSettings } from './api.js';
import { themeStep, sentDone } from './theme.js';
import { openList, OFFLINE_TEXT } from './applist.js';
import { openListView } from './panel.js';
import { shouldCapture, fileBody, captureOutcome, capturedMessage, notePost, wasPosted, cookieHeader, CAPTURE_DEFAULT } from './capture.js';
import { duplicateText } from './picker.js';
import { startApp, oneAtATime, offlineText, recentlyFailed, startFailed, downloadStartText } from './launch.js';
import { autoPair, makeEnsureApp, newPort } from './pairing.js';
import {
  entryKey, isPagePlayerUrl, toPrepare, keptFor, isFresh, pickNext, pruneKept, readyCount, PREPARE_DELAY_MS, PREPARE_DEFAULT,
} from './prepare.js';

const HEALTH_ALARM = 'health';

// ---- state in chrome.storage.session (worker can be killed any time) ----

let lastUpdate = Promise.resolve();

/** Serialised read-modify-write of the per-tab state. fn(state) -> new state (sync). */
function update(fn) {
  const next = lastUpdate.then(async () => {
    const { tabs = {} } = await chrome.storage.session.get('tabs');
    const changed = await fn(tabs);
    if (changed !== tabs) await chrome.storage.session.set({ tabs: changed });
    return changed;
  });
  lastUpdate = next.catch((e) => console.error('state update failed', e));
  return next;
}

let lastPreparedUpdate = Promise.resolve();

/** Serialised read-modify-write of the Prepared Formats ({ [tabId]: { [key]: Prepared } }, see prepare.js). */
function updatePrepared(fn) {
  const next = lastPreparedUpdate.then(async () => {
    const { prepared = {} } = await chrome.storage.session.get('prepared');
    const changed = fn(prepared);
    if (changed !== prepared) {
      const out = Object.fromEntries(Object.entries(changed).filter(([, kept]) => Object.keys(kept).length > 0));
      await chrome.storage.session.set({ prepared: out });
      return out;
    }
    return prepared;
  });
  lastPreparedUpdate = next.catch((e) => console.error('prepared update failed', e));
  return next;
}

let lastPlayersUpdate = Promise.resolve();

/** Where one tab's Players and hits live ({ players, hits }, see players.js): one key per tab keeps each write small. */
const playersKey = (tabId) => `players:${tabId}`;

/** Serialised read-modify-write of one tab's Players and hits; fn works on { [tabId]: value } as players.js does. */
function updatePlayers(tabId, fn) {
  const key = playersKey(tabId);
  const next = lastPlayersUpdate.then(async () => {
    const { [key]: value } = await chrome.storage.session.get(key);
    const before = value ? { [tabId]: value } : {};
    const after = fn(before);
    if (after === before) return;
    if (after[tabId]) await chrome.storage.session.set({ [key]: after[tabId] });
    else if (value) await chrome.storage.session.remove(key);
    return after[tabId];
  });
  lastPlayersUpdate = next.catch((e) => console.error('players update failed', e));
  return next;
}

async function getHealth() {
  const { health = 'offline' } = await chrome.storage.session.get('health');
  return health;
}

// ---- badge ----

async function paintBadge(tabId, state, health, prepared) {
  const kept = prepared ?? (await chrome.storage.session.get('prepared')).prepared ?? {};
  const videos = videosFor(state, tabId);
  const { text, color } = badgeFor(health, videos.length, readyCount(kept[tabId], videos, Date.now()));
  try {
    await chrome.action.setBadgeText({ tabId, text });
    await chrome.action.setBadgeBackgroundColor({ tabId, color });
  } catch {
    // tab vanished
  }
}

async function paintAll() {
  const [{ tabs: state = {}, prepared = {} }, health, allTabs] = await Promise.all([
    chrome.storage.session.get(['tabs', 'prepared']),
    getHealth(),
    chrome.tabs.query({}),
  ]);
  await Promise.all(allTabs.map((t) => paintBadge(t.id, state, health, prepared)));
}

async function changeTab(tabId, fn) {
  const state = await update(fn);
  const prepared = await settlePrepared(tabId, state);
  await paintBadge(tabId, state, await getHealth(), prepared);
}

async function repaint(tabId) {
  const [{ tabs: state = {}, prepared = {} }, health] = await Promise.all([chrome.storage.session.get(['tabs', 'prepared']), getHealth()]);
  await paintBadge(tabId, state, health, prepared);
}

// ---- health ----

async function refreshHealth() {
  const [before, health] = await Promise.all([getHealth(), checkHealth()]);
  await chrome.storage.session.set({ health });
  await paintAll(); // cheap; also fixes badges after a worker restart
  if (health === 'paired' && before !== 'paired') scheduleActiveTabs();
  // Not waited for: the popup's first answer doesn't wait on it (its page follows the change when it comes).
  if (health === 'paired') syncTheme().catch((e) => console.warn('could not sync the theme', e));
  return health;
}

/** The theme, one choice with the App's page (theme.js): send the Extension's new choice, or copy the App's. */
let themeSyncing = null;
let themeAgain = false; // asked again during a sync (a new choice): one more after it
function syncTheme() {
  if (themeSyncing) {
    themeAgain = true;
    return themeSyncing;
  }
  themeSyncing = (async () => {
    const { theme, themePending } = await chrome.storage.local.get(['theme', 'themePending']);
    const pending = themeStep({ local: theme, pending: themePending });
    if (pending) {
      const out = await putAppSettings({ theme: pending.send });
      const { theme: now } = await chrome.storage.local.get('theme');
      if (sentDone({ sent: pending.send, now, status: out.status })) await chrome.storage.local.set({ themePending: false });
      return;
    }
    const step = themeStep({ local: theme, appTheme: (await getAppSettings())?.theme });
    if (!step?.adopt) return;
    // Not if a choice was made in the settings meanwhile: that one is sent at the next check.
    const { themePending: madeMeanwhile } = await chrome.storage.local.get('themePending');
    if (!madeMeanwhile) await chrome.storage.local.set({ theme: step.adopt });
  })().finally(() => {
    themeSyncing = null;
    if (themeAgain) {
      themeAgain = false;
      syncTheme().catch((e) => console.warn('could not sync the theme', e));
    }
  });
  return themeSyncing;
}

/**
 * The Extension needs the App now (popup, a download to take over, the download list): if it isn't paired, it
 * pairs through the Native Host; if the App isn't answering, Chrome starts it (Native Host); Health is checked
 * after each. One at a time. Not used by the health alarm or Prepared Formats: a page with a video doesn't
 * start the App or pair.
 * @returns {Promise<{health: string, pair?: {kind: string, message?: string}, start?: {kind: string, message?: string}}>}
 */
/** When the last start ran and failed (0: it didn't); Chrome downloads don't try again for a minute after one. */
let failedStartAt = 0;
const START_FAILED_NOTIFICATION = 'start-failed';

/** Stores the port a Native Host reply gave, when it differs from the one in use. */
async function adoptPort(port) {
  const { port: current } = await getSettings();
  const changed = newPort(port, current);
  if (changed !== null) await chrome.storage.local.set({ port: changed });
}

const ensureSteps = makeEnsureApp({
  refreshHealth,
  pair: async () => {
    const out = await autoPair();
    if (out.kind !== 'paired') console.warn('could not pair with the App:', out.message);
    return out;
  },
  start: async () => {
    const start = await startApp();
    if (startFailed(start)) console.warn('could not start the App:', start.message);
    // Only a start that ran and failed waits or launches an App each time; "not set up" answers at once.
    failedStartAt = start.kind === 'failed' ? Date.now() : 0;
    if (start.port !== undefined) await adoptPort(start.port);
    return start;
  },
});
const ensureApp = oneAtATime(ensureSteps);

/** A Chrome download the App would take: the App's Health now, starting it unless a start just failed. */
async function healthForDownload() {
  if (recentlyFailed(failedStartAt, Date.now())) return refreshHealth();
  const { health, start } = await ensureApp();
  // Say once why the App didn't take it (one notification id: several downloads at once share it).
  const text = downloadStartText(start);
  if (text) notify(START_FAILED_NOTIFICATION, 'Download Manager', text);
  return health;
}

chrome.alarms.onAlarm.addListener((a) => {
  if (a.name === HEALTH_ALARM) refreshHealth();
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && (changes.token || changes.port)) refreshHealth();
  if (area === 'local' && changes.prepareEnabled) {
    if (changes.prepareEnabled.newValue === false) stopPreparing();
    else scheduleActiveTabs();
  }
});

function ensureAlarm() {
  chrome.alarms.get(HEALTH_ALARM).then((a) => {
    if (!a) chrome.alarms.create(HEALTH_ALARM, { periodInMinutes: 0.5 });
  });
}

// ---- seeding tabs that existed before the worker knew about them ----

async function seedTabs() {
  const allTabs = await chrome.tabs.query({});
  await update((state) => {
    let s = state;
    for (const t of allTabs) if (!s[t.id] && t.url) s = pageChanged(s, t.id, { url: t.url, title: t.title });
    return s;
  });
  await refreshHealth();
  await paintAll();
}

/** Installed or Chrome started without a token: pair now (the App doesn't have to be running). */
async function pairIfNoToken() {
  const { token } = await getSettings();
  if (token) return;
  const out = await autoPair();
  if (out.kind !== 'paired') console.info('not paired yet:', out.message);
}

chrome.runtime.onInstalled.addListener(() => {
  ensureAlarm();
  pairIfNoToken().catch((e) => console.warn('pairing failed', e)).finally(seedTabs);
});
chrome.runtime.onStartup.addListener(() => {
  ensureAlarm();
  pairIfNoToken().catch((e) => console.warn('pairing failed', e)).finally(seedTabs);
});

// ---- navigation: a new page resets the tab's Detected Videos ----

const onNavigated = (change) => ({ tabId, frameId, url }) => {
  if (tabId < 0) return;
  // A frame's new document has new Players; a new page in the tab starts over (Players and hits).
  if (change === pageLoaded) updatePlayers(tabId, (s) => (frameId === 0 ? tabGone(s, tabId) : frameGone(s, tabId, frameId)));
  if (frameId !== 0) return;
  pagePlayerTabs.delete(tabId);
  changeTab(tabId, (s) => change(s, tabId, { url }));
};
chrome.webNavigation.onCommitted.addListener(onNavigated(pageLoaded));
chrome.webNavigation.onHistoryStateUpdated.addListener(onNavigated(pageChanged)); // SPA (YouTube)

chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  // A new URL resets the tab (also error pages, which fire no onCommitted); a new title relabels it.
  // Chrome may reset per-tab badge on navigation; changeTab repaints it, also once loading settles.
  if (info.url) pagePlayerTabs.delete(tabId);
  if (info.url || info.status === 'complete' || info.title) changeTab(tabId, (s) => tabUpdated(s, tabId, info, tab));
});

chrome.tabs.onRemoved.addListener(async (tabId) => {
  pagePlayerTabs.delete(tabId);
  clearTimeout(timers.get(tabId));
  timers.delete(tabId);
  updatePlayers(tabId, (s) => tabGone(s, tabId));
  chrome.storage.session.remove(chosenKey(tabId)).catch(() => {});
  await settlePrepared(tabId, await update((s) => tabClosed(s, tabId)));
});

chrome.tabs.onActivated.addListener(({ tabId }) => schedule(tabId));

// ---- Detected Videos from network responses ----

function headerValue(headers, name) {
  const h = headers?.find((x) => x.name.toLowerCase() === name);
  return h?.value;
}

const MEDIA_REQUEST_TYPES = ['media', 'xmlhttprequest', 'object', 'other'];

/** Referer / Origin of recent media requests (requestId -> headers), read back when their response starts. In memory. */
const sentHeaders = new Map();
chrome.webRequest.onSendHeaders.addListener(
  (details) => {
    if (details.tabId >= 0) noteSentHeaders(sentHeaders, details, Date.now());
  },
  { urls: ['<all_urls>'], types: MEDIA_REQUEST_TYPES },
  ['requestHeaders', 'extraHeaders'], // extraHeaders: Chrome hides Referer / Origin otherwise
);

chrome.webRequest.onResponseStarted.addListener(
  (details) => {
    if (details.tabId < 0) return;
    if (isPagePlayerUrl(details.url)) {
      notePagePlayer(details.tabId);
      return;
    }
    const kind = detectedVideoKind({
      url: details.url,
      contentType: headerValue(details.responseHeaders, 'content-type'),
      disposition: headerValue(details.responseHeaders, 'content-disposition'),
    });
    if (!kind) return;
    const { tabId } = details;
    // When and from which frame: links the entry to the page's Player that was busy then (players.js).
    // While a video plays, its file may only now be linked to it (players.js): prepare again, unless one is on its way.
    updatePlayers(tabId, (s) => hitSeen(s, tabId, details.frameId, details.url, Date.now()))
      .then((t) => Object.values(t?.players ?? {}).some((p) => p.playing) && !timers.has(tabId) && schedule(tabId))
      .catch(() => {}); // logged by updatePlayers
    const { referrer, origin } = sentHeadersFor(sentHeaders, details);
    sentHeaders.delete(details.requestId);
    let added = false; // players ask for the same file again and again (ranges): only a new video restarts the delay
    changeTab(tabId, async (s) => {
      let state = s;
      if (!state[tabId]) {
        // worker learned about this tab only now: anchor it to the tab's page first
        const tab = await chrome.tabs.get(tabId).catch(() => null);
        if (!tab) return s;
        state = pageChanged(state, tabId, { url: tab.url, title: tab.title });
      }
      const next = videoDetected(state, tabId, { url: details.url, kind, referrer, origin });
      added = next !== s;
      return next;
    }).then(() => added && schedule(tabId));
  },
  { urls: ['<all_urls>'], types: MEDIA_REQUEST_TYPES },
  ['responseHeaders'],
);

// ---- Prepared Formats: the active tab's Formats asked in advance, so the popup's picker shows at once ----

/** Running List Formats requests: `${tabId} ${key}` -> { tabId, key, controller, counted, promise }. In memory. */
const preparing = new Map();
/** Tabs waiting PREPARE_DELAY_MS after their last Detected Video: tabId -> timer. */
const timers = new Map();
/** Tabs whose page was seen playing a stream from YouTube's servers (noted once per page). */
const pagePlayerTabs = new Set();

const runningKeys = (tabId) => new Set([...preparing.values()].filter((r) => r.tabId === tabId).map((r) => r.key));
const countedRunning = () => [...preparing.values()].filter((r) => r.counted).length;

function notePagePlayer(tabId) {
  if (pagePlayerTabs.has(tabId)) return;
  pagePlayerTabs.add(tabId);
  changeTab(tabId, (s) => pagePlayerSeen(s, tabId)).then(() => schedule(tabId));
}

/** Prepare the tab once it has spotted no new video for PREPARE_DELAY_MS. */
function schedule(tabId, delay = PREPARE_DELAY_MS) {
  clearTimeout(timers.get(tabId));
  timers.set(tabId, setTimeout(() => prepareTab(tabId).catch((e) => console.error('prepare failed', e)), delay));
}

async function scheduleActiveTabs() {
  for (const t of await chrome.tabs.query({ active: true })) schedule(t.id);
}

/** A request ended: start the next waiting entries of active tabs that aren't in their delay. */
async function pump() {
  for (const t of await chrome.tabs.query({ active: true })) if (!timers.has(t.id)) prepareTab(t.id).catch((e) => console.error('prepare failed', e));
}

/** Preparing turned off: aborts what was asked in advance, except requests a popup click is waiting for. */
function stopPreparing() {
  const stopped = [];
  for (const [id, r] of preparing) {
    if (!r.counted || r.joined) continue;
    r.controller.abort();
    preparing.delete(id);
    stopped.push(r);
  }
  updatePrepared((all) => {
    let out = all;
    for (const { tabId, key } of stopped) {
      if (out[tabId]?.[key]?.state !== 'preparing') continue;
      const { [key]: _gone, ...rest } = out[tabId];
      out = { ...out, [tabId]: rest };
    }
    return out;
  });
}

/** Ask for the tab's entries (prepare.toPrepare) if it's the active tab, the App is paired and preparing is on. */
async function prepareTab(tabId) {
  timers.delete(tabId);
  const [{ prepareEnabled = PREPARE_DEFAULT }, health, tab, { tabs: state = {}, prepared = {}, [playersKey(tabId)]: players }] = await Promise.all([
    chrome.storage.local.get('prepareEnabled'),
    getHealth(),
    chrome.tabs.get(tabId).catch(() => null),
    chrome.storage.session.get(['tabs', 'prepared', playersKey(tabId)]),
  ]);
  if (!prepareEnabled || health !== 'paired' || !tab?.active || !state[tabId]) return;
  const pagePlayer = !!state[tabId].pagePlayer;
  // The video playing now (or played last) first: its row is the one most likely clicked.
  const candidates = toPrepare(pinnedFirst(videosFor(state, tabId), players, Date.now(), { pagePlayer }), { pagePlayer });
  for (const video of pickNext(candidates, prepared[tabId], runningKeys(tabId), countedRunning(), Date.now())) {
    startPreparing(tabId, video, true);
  }
}

/** Player headers for a Detected Video, as the popup sends them: Referer / Origin, user agent, its cookies. */
async function headersFor(video) {
  if (!video.mediaUrl) return {};
  const cookies = await chrome.cookies.getAll({ url: video.mediaUrl }).catch(() => []);
  return playerHeaders(video, { cookies: cookieHeader(cookies), userAgent: navigator.userAgent });
}

/**
 * List Formats for one entry of a tab, once: a second ask while it runs gets the same answer. counted = a preparing
 * request (MAX_PREPARING applies); a click in the popup isn't. The answer is kept if it's worth keeping and the
 * tab still lists the entry. Resolves with the List Formats result ({ status, body } or { error }).
 */
function startPreparing(tabId, video, counted) {
  const key = entryKey(video);
  const id = `${tabId} ${key}`;
  const running = preparing.get(id);
  if (running) {
    if (!counted) running.joined = true; // a popup click waits for it: turning preparing off leaves it running
    return running.promise;
  }
  const run = { tabId, key, counted, controller: new AbortController() };
  const current = () => preparing.get(id) === run;
  preparing.set(id, run);
  run.promise = (async () => {
    updatePrepared((all) => (current() ? { ...all, [tabId]: { ...all[tabId], [key]: { state: 'preparing', at: Date.now() } } } : all));
    const r = await listFormats(video, await headersFor(video), run.controller.signal);
    if (!current()) return r; // the tab left the page: aborted, nothing kept
    preparing.delete(id);
    const kept = keptFor(r, Date.now()); // a failure is kept too: holds the entry back, no request loop
    await updatePrepared((all) => ({ ...all, [tabId]: { ...all[tabId], [key]: kept } }));
    await repaint(tabId);
    pump();
    return r;
  })();
  run.promise.catch((e) => {
    if (current()) preparing.delete(id);
    console.error('List Formats failed', e);
  });
  return run.promise;
}

/** After the tab's state changed: aborts and drops what it no longer lists (new page, tab closed). */
function settlePrepared(tabId, state) {
  const videos = videosFor(state, tabId);
  const listed = new Set(videos.map(entryKey));
  for (const [id, r] of preparing) {
    if (r.tabId !== tabId || listed.has(r.key)) continue;
    r.controller.abort();
    preparing.delete(id);
  }
  const keys = runningKeys(tabId);
  return updatePrepared((all) => {
    if (!all[tabId]) return all;
    const pruned = pruneKept(all[tabId], videos, keys, Date.now());
    return pruned === all[tabId] ? all : { ...all, [tabId]: pruned };
  });
}

/** The worker was stopped: requests it was running are gone, so are their 'preparing' hints. */
updatePrepared((all) => {
  const out = {};
  let changed = false;
  for (const [tabId, kept] of Object.entries(all)) {
    out[tabId] = Object.fromEntries(Object.entries(kept).filter(([, p]) => p.state !== 'preparing'));
    if (Object.keys(out[tabId]).length !== Object.keys(kept).length) changed = true;
  }
  return changed ? out : all;
});

/** A List Formats result as a message: an Error doesn't survive messaging, its name does (picker.formatsOutcome). */
const asMessage = (r) => (r?.error ? { error: { name: r.error.name ?? 'Error' } } : { status: r?.status, body: r?.body });

// ---- popup ----

chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (msg?.type === 'player') {
    // A content script's report on one of the page's <video> elements (players.content.js).
    const tabId = sender.tab?.id;
    if (tabId == null || tabId < 0 || sender.id !== chrome.runtime.id) return false;
    updatePlayers(tabId, (s) => playerReported(s, tabId, sender.frameId, msg, Date.now()));
    // Prepare the video being watched, unless a prepare is already on its way (it reads the Players then).
    if (msg.event === 'playing' && !timers.has(tabId)) schedule(tabId);
    reply({});
    return false;
  }
  if (msg?.type === 'download-this') {
    // The "Download" button on a video (video-button.content.js): the popup opens with that video's qualities.
    const tab = sender.tab;
    if (sender.id !== chrome.runtime.id || !(tab?.id >= 0)) return false;
    (async () => {
      const { tabs: state = {} } = await chrome.storage.session.get('tabs');
      const chosen = chosenVideo(msg, sender.url, videosFor(state, tab.id), Date.now());
      if (!chosen) return reply({ opened: false, refused: true });
      await chrome.storage.session.set({ [chosenKey(tab.id)]: chosen });
      // Opens only in the focused window; otherwise the video waits for the next click on the icon.
      const opened = await chrome.action.openPopup({ windowId: tab.windowId }).then(() => true, () => false);
      reply({ opened });
    })().catch(() => reply({ opened: false }));
    return true;
  }
  if (msg?.type === 'popup-opened') {
    (async () => {
      const health = await refreshHealth();
      const key = chosenKey(msg.tabId);
      const { tabs: state = {}, [key]: chosen } = await chrome.storage.session.get(['tabs', key]);
      if (chosen) await chrome.storage.session.remove(key);
      reply({
        health, videos: videosFor(state, msg.tabId), pagePlayer: !!state[msg.tabId]?.pagePlayer,
        chosen: chosen && Date.now() - chosen.at < CHOSEN_FOR_MS ? chosen : null,
      });
    })();
    return true; // async reply
  }
  if (msg?.type === 'start-app') {
    // Popup / settings page: start the App if it isn't answering.
    (async () => {
      const out = await ensureApp();
      const { tabs: state = {} } = await chrome.storage.session.get('tabs');
      reply({ ...out, videos: msg.tabId != null ? videosFor(state, msg.tabId) : [], pagePlayer: !!state[msg.tabId]?.pagePlayer });
    })().catch((e) => reply({ health: 'offline', start: { kind: 'failed', message: String(e?.message ?? e) } }));
    return true;
  }
  if (msg?.type === 'open-list-tab') {
    // Side panel's "Open in a tab": the full page in a tab (reuses one already showing it).
    showList().catch((e) => console.error('could not open the download list', e));
    return false;
  }
  if (msg?.type === 'sync-theme') {
    // Settings page: a theme was chosen; give it to the App now when it's running (else at the next check).
    refreshHealth().catch((e) => console.error('could not check the App', e));
    return false;
  }
  if (msg?.type === 'check-health') {
    // Side panel: its page can't reach the App; check now so the panel can say so.
    refreshHealth().catch((e) => console.error('could not check the App', e));
    return false;
  }
  if (msg?.type === 'formats') {
    // A click in the popup: the kept answer, the running request's, or a new request at once.
    (async () => {
      const { prepared = {} } = await chrome.storage.session.get('prepared');
      const kept = prepared[msg.tabId]?.[entryKey(msg.video)];
      reply(asMessage(isFresh(kept, Date.now()) ? kept.response : await startPreparing(msg.tabId, msg.video, false)));
    })().catch((e) => reply({ error: { name: e?.name ?? 'Error' } }));
    return true;
  }
  return false;
});

// ---- The "Download" button on a video ----

/** A video chosen with the button waits this long for the popup (when it couldn't open by itself). */
const CHOSEN_FOR_MS = 2 * 60 * 1000;
const chosenKey = (tabId) => `chosen:${tabId}`;

/**
 * The button's message as a Detected Video for the popup, or null. Its page address must be http(s) and on the site
 * of the frame that sent it (the content script only sends links from there). A video file is taken only when the
 * tab already lists it (listed: the tab's Detected Videos), and then as listed, with its player's headers: the page
 * picks a video's address, and the App fetches it with the site's cookies.
 */
function chosenVideo(msg, frameUrl, listed, now) {
  const { cleanLink } = globalThis.DMPermalink;
  const pageUrl = typeof msg.pageUrl === 'string' && frameUrl ? cleanLink(msg.pageUrl, frameUrl) : null;
  if (!pageUrl) return null;
  const title = typeof msg.title === 'string' ? msg.title.trim().slice(0, 200) : '';
  const file = typeof msg.mediaUrl === 'string' ? listed.find((v) => v.mediaUrl && v.mediaUrl.split('#')[0] === msg.mediaUrl.split('#')[0]) : null;
  if (file) return { ...file, how: 'file', at: now };
  const how = msg.how === 'link' ? 'link' : 'page';
  return { pageUrl, mediaUrl: null, kind: 'page', how, label: title || new URL(pageUrl).hostname, pageTitle: title, referrer: null, origin: null, at: now };
}

// ---- Captured Downloads: Chrome downloads taken over by the App ----

const NOTIFICATION_PREFIX = 'captured-';

/** Recent form POSTs (url -> time): their downloads stay in Chrome. In memory: the download follows at once. */
const posts = new Map();
chrome.webRequest.onBeforeRequest.addListener((d) => notePost(posts, d, Date.now()), {
  urls: ['<all_urls>'],
  types: ['main_frame', 'sub_frame'],
});

/**
 * Chrome knows the final URL and suggested name here, and waits for suggest() before saving the file,
 * while its download keeps going. If capture applies, the App is asked first; only once it has the
 * download is Chrome's cancelled and erased. If the App can't take it, Chrome simply keeps its own
 * download (same request, referrer and name).
 */
chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
  (async () => {
    const [{ captureEnabled = CAPTURE_DEFAULT }, known] = await Promise.all([
      chrome.storage.local.get('captureEnabled'),
      getHealth(),
    ]);
    const posted = wasPosted(posts, item.url, Date.now());
    const ctx = { enabled: captureEnabled, extensionId: chrome.runtime.id, posted };
    let health = known;
    // A download the App would take: check the App now (the last check may be 30 s old), pair if needed and,
    // if it isn't answering, start it first (Chrome keeps downloading meanwhile).
    let waited = false;
    if (shouldCapture(item, { ...ctx, health: 'paired' })) {
      health = await healthForDownload();
      waited = true;
    }
    if (!shouldCapture(item, { ...ctx, health })) {
      suggest();
      return;
    }
    // Chrome stops waiting for us after about 15 s and saves the file itself: a start that took longer must not
    // give the App a second copy.
    if (waited && (await chrome.downloads.search({ id: item.id }))[0]?.state !== 'in_progress') {
      try { suggest(); } catch { /* already answered */ }
      return;
    }
    const { body, out } = await offerToApp(item);
    if (out.kind === 'chrome-keeps') {
      console.warn('App could not take the download, Chrome keeps it:', out.reason);
      suggest();
      return;
    }
    // created: the App has it. duplicate: already downloaded (the App's one check), so Chrome's copy goes too.
    try {
      await chrome.downloads.cancel(item.id);
      await chrome.downloads.erase({ id: item.id });
    } catch (e) {
      console.warn('could not remove Chrome\'s copy of a download the App has', e);
    }
    try { suggest(); } catch { /* the item is gone */ }
    if (out.kind === 'created') told(out.download);
    else await warnAlready(body, out);
  })().catch((e) => {
    console.error('capture failed, Chrome keeps the download', e);
    try { suggest(); } catch { /* already answered */ }
  });
  return true; // suggest() is called asynchronously
});

/** Create File Download in the App with the page's cookies for the final URL. */
async function offerToApp(item) {
  const url = item.finalUrl || item.url;
  const cookies = await chrome.cookies.getAll({ url }).catch(() => []);
  const body = fileBody(item, cookies, navigator.userAgent);
  return { body, out: captureOutcome(await createFileDownload(body)) };
}

/** The clear sign it started: a notification, and a green ✓ on the icon for a moment. */
function told(download) {
  notify(`${NOTIFICATION_PREFIX}${download?.id ?? Date.now()}`, 'Taken over by the App', capturedMessage(download));
  flashBadge('✓', '#188038');
}

const ALREADY_PREFIX = 'already-';

/**
 * Already downloaded: a notification that stays until closed, with Download anyway. The request is kept in
 * session storage (memory only), under the notification's own id, until then, so the button can send it again.
 */
async function warnAlready(body, out) {
  const id = `${ALREADY_PREFIX}${crypto.randomUUID()}`;
  await chrome.storage.session.set({ [id]: body });
  const title = out.previous?.title || body.fileName || 'This file';
  notify(id, 'Already downloaded', `${title}: ${duplicateText(out.previous, out.download, Date.now())}`, {
    buttons: [{ title: 'Download anyway' }],
    requireInteraction: true,
  });
  flashBadge('!', '#e37400');
}

async function takeAlready(id) {
  const { [id]: body } = await chrome.storage.session.get(id);
  await chrome.storage.session.remove(id);
  return body;
}

chrome.notifications.onButtonClicked.addListener(async (id) => {
  if (!id.startsWith(ALREADY_PREFIX)) return;
  const body = await takeAlready(id); // before clear(): onClosed forgets it too
  chrome.notifications.clear(id);
  if (!body) return; // the browser was restarted since
  const out = captureOutcome(await createFileDownload({ ...body, force: true }));
  if (out.kind === 'created') return told(out.download);
  // The App can't fetch it any more (an expired signed address, the App closed...): Chrome downloads it
  // fresh from the link. Started by this Extension, so it isn't taken over again.
  console.warn('App could not take it again, Chrome downloads it from the link:', out.reason);
  try {
    await chrome.downloads.download({ url: body.linkUrl || body.url });
    notify(`${NOTIFICATION_PREFIX}${Date.now()}`, 'Downloading in Chrome', `${body.fileName || 'The file'} is downloading in Chrome: the App could not fetch it again.`);
  } catch (e) {
    notify(`${NOTIFICATION_PREFIX}${Date.now()}`, 'Not downloaded', `${out.reason ?? 'The App could not take it.'}`);
  }
});

chrome.notifications.onClosed.addListener((id) => {
  if (id.startsWith(ALREADY_PREFIX)) takeAlready(id).catch(() => {});
});

function notify(id, title, message, extra = {}) {
  chrome.notifications
    .create(id, { type: 'basic', iconUrl: chrome.runtime.getURL('icons/icon128.png'), title, message, ...extra })
    .catch((e) => console.warn('notification failed', e));
}

/** Shows text on the active tab's icon for a few seconds, then its usual badge again. */
async function flashBadge(text, color) {
  const [tab] = await chrome.tabs.query({ active: true, lastFocusedWindow: true }).catch(() => []);
  if (tab?.id == null) return;
  try {
    await chrome.action.setBadgeText({ tabId: tab.id, text });
    await chrome.action.setBadgeBackgroundColor({ tabId: tab.id, color });
  } catch {
    return; // tab vanished
  }
  setTimeout(() => repaint(tab.id).catch(() => {}), FLASH_MS);
}

const FLASH_MS = 4000;

chrome.notifications.onClicked.addListener(async (id) => {
  if (!id.startsWith(NOTIFICATION_PREFIX) && !id.startsWith(ALREADY_PREFIX)) return;
  chrome.notifications.clear(id);
  await showList();
});

// ---- download list: keyboard shortcut (manifest "commands"), and the full page in a tab ----

/** Bring the App's page forward in a tab (or open it); a notification says so when the App isn't running. */
async function showList() {
  const { start } = await ensureApp();
  const { port } = await getSettings();
  const win = await chrome.windows.getLastFocused().catch(() => null);
  if ((await openList({ port, windowId: win?.id })) === 'offline')
    notify(`list-offline-${Date.now()}`, 'Download list', offlineText(start, OFFLINE_TEXT));
}

// The shortcut opens the side panel (it starts the App itself); a tab where there's no side panel.
// sidePanel.open must be called right away, while Chrome still counts the key press as the user's gesture.
chrome.commands.onCommand.addListener((command, tab) => {
  if (command !== 'open-download-list') return;
  openListView({ windowId: tab?.windowId, fallback: showList }).catch((e) => console.error('could not open the download list', e));
});

ensureAlarm();
