// Per-tab Detected Video bookkeeping. Pure and JSON-serialisable, so the
// background worker can keep it in chrome.storage.session across restarts.
//
// State shape: { [tabId]: { pageUrl, loadedUrl, title, pagePlayer?, videos: [{ mediaUrl, kind, referrer, origin, pageUrl?, pageTitle? }] } }
//   pagePlayer = the page played a stream the Extension doesn't list (YouTube's): its page entry is the video.
//   loadedUrl = last URL that really loaded a page (pageUrl also follows history API changes).
//   A video's own pageUrl / pageTitle are only set once the tab's query changed after it was spotted.
//   videos = Detected Videos spotted in the tab's network responses (the page itself is added by videosFor),
//   with the Referer / Origin Chrome sent for them (a hosting site's player; null when unknown).
//
// A Detected Video (what videosFor returns, and what the popup / ticket 10 use):
//   { pageUrl, mediaUrl, kind, label, pageTitle, referrer, origin }
//   kind 'page' = the tab's own URL (mediaUrl null, no referrer/origin); else see detection.js.

const MAX_PER_TAB = 50;

const withoutHash = (url) => (url ? url.split('#')[0] : url);
const isWebUrl = (url) => /^https?:\/\//i.test(url ?? '');

function fileLabel(mediaUrl) {
  const u = new URL(mediaUrl);
  const last = u.pathname.split('/').filter(Boolean).pop();
  if (!last) return u.hostname;
  try {
    return decodeURIComponent(last);
  } catch {
    return last;
  }
}

// Session state saved by an older version (key `media`) has no `videos` yet.
const spotted = (tab) => tab.videos ?? [];

function put(state, tabId, tab) {
  return { ...state, [tabId]: tab };
}

const newPage = (url, title) => ({ pageUrl: url, loadedUrl: url, title: title ?? '', videos: [] });

/** Same address apart from the query and hash. */
function samePath(a, b) {
  if (!isWebUrl(a) || !isWebUrl(b)) return false;
  const [x, y] = [new URL(a), new URL(b)];
  return x.origin === y.origin && x.pathname === y.pathname;
}

/**
 * The tab's URL changed, maybe without loading a page (history API). When only the query differs, its Detected
 * Videos stay: players change it while playing (?t=5) and never ask for the stream again. They keep the page they
 * were spotted on, as the query may also mean another video (?v=2). If a page was loaded, pageLoaded clears them.
 */
export function pageChanged(state, tabId, { url, title }) {
  const tab = state[tabId];
  if (tab && withoutHash(tab.pageUrl) === withoutHash(url)) {
    return title ? put(state, tabId, { ...tab, title }) : state;
  }
  if (tab && samePath(tab.pageUrl, url)) {
    const videos = spotted(tab).map((v) => (v.pageUrl ? v : { ...v, pageUrl: tab.pageUrl, pageTitle: tab.title }));
    return put(state, tabId, { pageUrl: url, loadedUrl: tab.loadedUrl ?? tab.pageUrl, title: title || tab.title, videos });
  }
  return put(state, tabId, newPage(url, title));
}

/**
 * webNavigation.onCommitted: the tab loaded a page. Any other URL than the one loaded before starts over, query
 * included. Compared with loadedUrl, since chrome.tabs.onUpdated may have reported the new URL first.
 */
export function pageLoaded(state, tabId, { url }) {
  const tab = state[tabId];
  const same = (u) => withoutHash(u) === withoutHash(url);
  if (tab && same(tab.pageUrl) && same(tab.loadedUrl ?? tab.pageUrl)) return state; // reload
  return put(state, tabId, newPage(url, tab && same(tab.pageUrl) ? tab.title : ''));
}

export function titleChanged(state, tabId, title) {
  const tab = state[tabId];
  return tab ? put(state, tabId, { ...tab, title }) : state;
}

/**
 * chrome.tabs.onUpdated → new state. A tab URL that differs from the recorded page (hash aside) starts a new
 * page: Chrome error pages (404 with no body, connection refused) fire no webNavigation.onCommitted, so without
 * this the previous page's Detected Videos would stay listed.
 */
export function tabUpdated(state, tabId, info, tab) {
  if ((info.url || info.status === 'complete') && tab?.url) return pageChanged(state, tabId, { url: tab.url, title: tab.title });
  if (info.title) return titleChanged(state, tabId, info.title);
  return state;
}

export function videoDetected(state, tabId, { url, kind, referrer = null, origin = null }) {
  const tab = state[tabId] ?? { pageUrl: null, title: '', videos: [] };
  const videos = spotted(tab);
  const key = withoutHash(url);
  const known =
    (isWebUrl(tab.pageUrl) && withoutHash(tab.pageUrl) === key) ||
    videos.some((v) => withoutHash(v.mediaUrl) === key);
  if (known) return state;
  let kept = videos;
  if (videosFor(state, tabId).length >= MAX_PER_TAB) {
    const old = videos.findIndex((v) => v.pageUrl); // spotted before the query changed: makes room first
    if (old < 0) return state;
    kept = videos.filter((_, i) => i !== old);
  }
  return put(state, tabId, { ...tab, videos: [...kept, { mediaUrl: url, kind, referrer, origin }] });
}

/** The tab's page played a stream from YouTube's servers (prepare.isPagePlayerUrl). Kept until the page changes. */
export function pagePlayerSeen(state, tabId) {
  const tab = state[tabId];
  if (!tab || tab.pagePlayer) return state;
  return put(state, tabId, { ...tab, pagePlayer: true });
}

export function tabClosed(state, tabId) {
  const { [tabId]: _gone, ...rest } = state;
  return rest;
}

export function videosFor(state, tabId) {
  const tab = state[tabId];
  if (!tab) return [];
  const videos = [];
  if (isWebUrl(tab.pageUrl)) {
    videos.push({
      pageUrl: tab.pageUrl, mediaUrl: null, kind: 'page', label: tab.title || tab.pageUrl, pageTitle: tab.title, referrer: null, origin: null,
    });
  }
  for (const v of spotted(tab)) {
    videos.push({
      pageUrl: v.pageUrl ?? tab.pageUrl, mediaUrl: v.mediaUrl, kind: v.kind, label: fileLabel(v.mediaUrl), pageTitle: v.pageTitle || tab.title,
      referrer: v.referrer ?? null, origin: v.origin ?? null,
    });
  }
  return videos;
}
