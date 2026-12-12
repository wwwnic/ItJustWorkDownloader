// Background service worker: spots Detected Videos in each tab's network responses, keeps them per tab,
// keeps the badge in sync, checks App Health periodically, and takes over Chrome downloads (Captured Downloads).
// All listeners are registered synchronously at top level (MV3 requirement).

import { detectedVideoKind } from './detection.js';
import { pageChanged, pageLoaded, tabUpdated, videoDetected, tabClosed, videosFor } from './tabs.js';
import { badgeFor } from './health.js';
import { noteSentHeaders, sentHeadersFor } from './player.js';
import { checkHealth, createFileDownload, getSettings } from './api.js';
import { openList, OFFLINE_TEXT } from './applist.js';
import { shouldCapture, fileBody, captureOutcome, capturedMessage, notePost, wasPosted, CAPTURE_DEFAULT } from './capture.js';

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

async function getHealth() {
  const { health = 'offline' } = await chrome.storage.session.get('health');
  return health;
}

// ---- badge ----

async function paintBadge(tabId, state, health) {
  const { text, color } = badgeFor(health, videosFor(state, tabId).length);
  try {
    await chrome.action.setBadgeText({ tabId, text });
    await chrome.action.setBadgeBackgroundColor({ tabId, color });
  } catch {
    // tab vanished
  }
}

async function paintAll() {
  const [{ tabs: state = {} }, health, allTabs] = await Promise.all([
    chrome.storage.session.get('tabs'),
    getHealth(),
    chrome.tabs.query({}),
  ]);
  await Promise.all(allTabs.map((t) => paintBadge(t.id, state, health)));
}

async function changeTab(tabId, fn) {
  const state = await update(fn);
  await paintBadge(tabId, state, await getHealth());
}

// ---- health ----

async function refreshHealth() {
  const health = await checkHealth();
  await chrome.storage.session.set({ health });
  await paintAll(); // cheap; also fixes badges after a worker restart
  return health;
}

chrome.alarms.onAlarm.addListener((a) => {
  if (a.name === HEALTH_ALARM) refreshHealth();
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && (changes.token || changes.port)) refreshHealth();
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

chrome.runtime.onInstalled.addListener(() => {
  ensureAlarm();
  seedTabs();
});
chrome.runtime.onStartup.addListener(() => {
  ensureAlarm();
  seedTabs();
});

// ---- navigation: a new page resets the tab's Detected Videos ----

const onNavigated = (change) => ({ tabId, frameId, url }) => {
  if (frameId !== 0 || tabId < 0) return;
  changeTab(tabId, (s) => change(s, tabId, { url }));
};
chrome.webNavigation.onCommitted.addListener(onNavigated(pageLoaded));
chrome.webNavigation.onHistoryStateUpdated.addListener(onNavigated(pageChanged)); // SPA (YouTube)

chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  // A new URL resets the tab (also error pages, which fire no onCommitted); a new title relabels it.
  // Chrome may reset per-tab badge on navigation; changeTab repaints it, also once loading settles.
  if (info.url || info.status === 'complete' || info.title) changeTab(tabId, (s) => tabUpdated(s, tabId, info, tab));
});

chrome.tabs.onRemoved.addListener((tabId) => {
  update((s) => tabClosed(s, tabId));
});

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
    const kind = detectedVideoKind({
      url: details.url,
      contentType: headerValue(details.responseHeaders, 'content-type'),
      disposition: headerValue(details.responseHeaders, 'content-disposition'),
    });
    if (!kind) return;
    const { tabId } = details;
    const { referrer, origin } = sentHeadersFor(sentHeaders, details);
    sentHeaders.delete(details.requestId);
    changeTab(tabId, async (s) => {
      let state = s;
      if (!state[tabId]) {
        // worker learned about this tab only now: anchor it to the tab's page first
        const tab = await chrome.tabs.get(tabId).catch(() => null);
        if (!tab) return s;
        state = pageChanged(state, tabId, { url: tab.url, title: tab.title });
      }
      return videoDetected(state, tabId, { url: details.url, kind, referrer, origin });
    });
  },
  { urls: ['<all_urls>'], types: MEDIA_REQUEST_TYPES },
  ['responseHeaders'],
);

// ---- popup ----

chrome.runtime.onMessage.addListener((msg, _sender, reply) => {
  if (msg?.type === 'popup-opened') {
    (async () => {
      const health = await refreshHealth();
      const { tabs: state = {} } = await chrome.storage.session.get('tabs');
      reply({ health, videos: videosFor(state, msg.tabId) });
    })();
    return true; // async reply
  }
  return false;
});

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
    const [{ captureEnabled = CAPTURE_DEFAULT }, health] = await Promise.all([
      chrome.storage.local.get('captureEnabled'),
      getHealth(),
    ]);
    const posted = wasPosted(posts, item.url, Date.now());
    if (!shouldCapture(item, { enabled: captureEnabled, health, extensionId: chrome.runtime.id, posted })) {
      suggest();
      return;
    }
    const out = await offerToApp(item);
    if (out.kind !== 'created') {
      console.warn('App could not take the download, Chrome keeps it:', out.reason);
      suggest();
      return;
    }
    try {
      await chrome.downloads.cancel(item.id);
      await chrome.downloads.erase({ id: item.id });
    } catch (e) {
      console.warn('could not remove Chrome\'s copy of a download the App has', e);
    }
    try { suggest(); } catch { /* the item is gone */ }
    notify(`${NOTIFICATION_PREFIX}${out.download?.id ?? Date.now()}`, 'Taken over by the App', capturedMessage(out.download));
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
  return captureOutcome(await createFileDownload(fileBody(item, cookies, navigator.userAgent)));
}

function notify(id, title, message) {
  chrome.notifications
    .create(id, { type: 'basic', iconUrl: chrome.runtime.getURL('icons/icon128.png'), title, message })
    .catch((e) => console.warn('notification failed', e));
}

chrome.notifications.onClicked.addListener(async (id) => {
  if (!id.startsWith(NOTIFICATION_PREFIX)) return;
  chrome.notifications.clear(id);
  await showList();
});

// ---- download list: keyboard shortcut (manifest "commands") ----

/** Bring the App's page forward (or open it); a notification says so when the App isn't running. */
async function showList() {
  const { port } = await getSettings();
  const win = await chrome.windows.getLastFocused().catch(() => null);
  if ((await openList({ port, windowId: win?.id })) === 'offline') notify(`list-offline-${Date.now()}`, 'Download list', OFFLINE_TEXT);
}

chrome.commands.onCommand.addListener((command) => {
  if (command === 'open-download-list') showList().catch((e) => console.error('could not open the download list', e));
});

ensureAlarm();
