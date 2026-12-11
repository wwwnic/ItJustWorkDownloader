// Per-tab Detected Video bookkeeping. Pure and JSON-serialisable, so the
// background worker can keep it in chrome.storage.session across restarts.
//
// State shape: { [tabId]: { pageUrl, title, videos: [{ mediaUrl, kind }] } }
//   videos = Detected Videos spotted in the tab's network responses (the page itself is added by videosFor).
//
// A Detected Video (what videosFor returns, and what the popup / ticket 10 use):
//   { pageUrl, mediaUrl, kind, label }
//   kind 'page' = the tab's own URL (mediaUrl null); else 'mp4'|'webm'|'hls'|'video'.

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

export function pageChanged(state, tabId, { url, title }) {
  const tab = state[tabId];
  if (tab && withoutHash(tab.pageUrl) === withoutHash(url)) {
    return title ? put(state, tabId, { ...tab, title }) : state;
  }
  return put(state, tabId, { pageUrl: url, title: title ?? '', videos: [] });
}

export function titleChanged(state, tabId, title) {
  const tab = state[tabId];
  return tab ? put(state, tabId, { ...tab, title }) : state;
}

export function videoDetected(state, tabId, { url, kind }) {
  const tab = state[tabId] ?? { pageUrl: null, title: '', videos: [] };
  const videos = spotted(tab);
  const key = withoutHash(url);
  const known =
    (isWebUrl(tab.pageUrl) && withoutHash(tab.pageUrl) === key) ||
    videos.some((v) => withoutHash(v.mediaUrl) === key);
  if (known || videosFor(state, tabId).length >= MAX_PER_TAB) return state;
  return put(state, tabId, { ...tab, videos: [...videos, { mediaUrl: url, kind }] });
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
    videos.push({ pageUrl: tab.pageUrl, mediaUrl: null, kind: 'page', label: tab.title || tab.pageUrl });
  }
  for (const v of spotted(tab)) {
    videos.push({ pageUrl: tab.pageUrl, mediaUrl: v.mediaUrl, kind: v.kind, label: fileLabel(v.mediaUrl) });
  }
  return videos;
}
