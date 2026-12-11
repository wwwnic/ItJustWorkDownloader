// Per-tab Detected Video bookkeeping. Pure and JSON-serialisable, so the
// background worker can keep it in chrome.storage.session across restarts.
//
// State shape: { [tabId]: { pageUrl, title, media: [{ mediaUrl, kind }] } }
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

function put(state, tabId, tab) {
  return { ...state, [tabId]: tab };
}

export function pageChanged(state, tabId, { url, title }) {
  const tab = state[tabId];
  if (tab && withoutHash(tab.pageUrl) === withoutHash(url)) {
    return title ? put(state, tabId, { ...tab, title }) : state;
  }
  return put(state, tabId, { pageUrl: url, title: title ?? '', media: [] });
}

export function titleChanged(state, tabId, title) {
  const tab = state[tabId];
  return tab ? put(state, tabId, { ...tab, title }) : state;
}

export function mediaDetected(state, tabId, { url, kind }) {
  const tab = state[tabId] ?? { pageUrl: null, title: '', media: [] };
  const key = withoutHash(url);
  const known =
    (isWebUrl(tab.pageUrl) && withoutHash(tab.pageUrl) === key) ||
    tab.media.some((m) => withoutHash(m.mediaUrl) === key);
  if (known || videosFor(state, tabId).length >= MAX_PER_TAB) return state;
  return put(state, tabId, { ...tab, media: [...tab.media, { mediaUrl: url, kind }] });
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
  for (const m of tab.media) {
    videos.push({ pageUrl: tab.pageUrl, mediaUrl: m.mediaUrl, kind: m.kind, label: fileLabel(m.mediaUrl) });
  }
  return videos;
}
