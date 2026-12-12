// Background service worker: spots Detected Videos in each tab's network responses, keeps them per tab,
// keeps the badge in sync, checks App Health periodically, and takes over Chrome downloads (Captured Downloads).
// All listeners are registered synchronously at top level (MV3 requirement).

import { detectedVideoKind } from './detection.js';
import { pageChanged, tabUpdated, videoDetected, tabClosed, videosFor } from './tabs.js';
import { badgeFor } from './health.js';
import { checkHealth, createFileDownload, getSettings } from './api.js';
import { shouldCapture, fileBody, captureOutcome, capturedMessage, CAPTURE_DEFAULT } from './capture.js';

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

function onNavigated({ tabId, frameId, url }) {
  if (frameId !== 0 || tabId < 0) return;
  changeTab(tabId, (s) => pageChanged(s, tabId, { url }));
}
chrome.webNavigation.onCommitted.addListener(onNavigated);
chrome.webNavigation.onHistoryStateUpdated.addListener(onNavigated); // SPA (YouTube)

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

chrome.webRequest.onResponseStarted.addListener(
  (details) => {
    if (details.tabId < 0) return;
    const kind = detectedVideoKind({ url: details.url, contentType: headerValue(details.responseHeaders, 'content-type') });
    if (!kind) return;
    const { tabId } = details;
    changeTab(tabId, async (s) => {
      let state = s;
      if (!state[tabId]) {
        // worker learned about this tab only now: anchor it to the tab's page first
        const tab = await chrome.tabs.get(tabId).catch(() => null);
        if (!tab) return s;
        state = pageChanged(state, tabId, { url: tab.url, title: tab.title });
      }
      return videoDetected(state, tabId, { url: details.url, kind });
    });
  },
  { urls: ['<all_urls>'], types: ['media', 'xmlhttprequest', 'object', 'other'] },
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

/**
 * Chrome knows the final URL and suggested name here, before writing much. If capture applies: cancel and
 * erase Chrome's download, hand it to the App, and give it back to Chrome if the App can't take it.
 */
chrome.downloads.onDeterminingFilename.addListener((item, suggest) => {
  (async () => {
    const [{ captureEnabled = CAPTURE_DEFAULT }, health] = await Promise.all([
      chrome.storage.local.get('captureEnabled'),
      getHealth(),
    ]);
    if (!shouldCapture(item, { enabled: captureEnabled, health, extensionId: chrome.runtime.id })) {
      suggest();
      return;
    }
    try {
      await chrome.downloads.cancel(item.id);
      await chrome.downloads.erase({ id: item.id });
    } catch (e) {
      console.warn('could not cancel the Chrome download, leaving it to Chrome', e);
      suggest();
      return;
    }
    try { suggest(); } catch { /* the item is gone */ }
    await capture(item);
  })().catch((e) => {
    console.error('capture failed', e);
    try { suggest(); } catch { /* already answered */ }
  });
  return true; // suggest() is called asynchronously
});

async function capture(item) {
  const url = item.finalUrl || item.url;
  const cookies = await chrome.cookies.getAll({ url }).catch(() => []);
  const out = captureOutcome(await createFileDownload(fileBody(item, cookies, navigator.userAgent)));
  if (out.kind === 'created') {
    notify(`${NOTIFICATION_PREFIX}${out.download?.id ?? Date.now()}`, 'Taken over by the App', capturedMessage(out.download));
    return;
  }
  // Give it back: Chrome downloads it again (byExtensionId = us, so it is not captured a second time).
  console.warn('App could not take the download, giving it back to Chrome:', out.reason);
  await chrome.downloads.download({ url });
}

function notify(id, title, message) {
  chrome.notifications
    .create(id, { type: 'basic', iconUrl: chrome.runtime.getURL('icons/icon128.png'), title, message })
    .catch((e) => console.warn('notification failed', e));
}

chrome.notifications.onClicked.addListener(async (id) => {
  if (!id.startsWith(NOTIFICATION_PREFIX)) return;
  const { port } = await getSettings();
  await chrome.tabs.create({ url: `http://127.0.0.1:${port}/` });
  chrome.notifications.clear(id);
});

ensureAlarm();
