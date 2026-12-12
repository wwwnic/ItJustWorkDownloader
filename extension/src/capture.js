// Captured Downloads: which Chrome downloads the Extension takes over, and what it sends the App. Pure.
//
// item: a chrome.downloads.DownloadItem (url, finalUrl, referrer, filename, totalBytes, fileSize,
// incognito, byExtensionId, state).

/** Capture switch default (popup): on. */
export const CAPTURE_DEFAULT = true;

function webUrl(item) {
  const url = item.finalUrl || item.url || '';
  return /^https?:\/\//i.test(url) ? url : null;
}

/**
 * Should the Extension take this Chrome download over?
 * @param {object} item DownloadItem
 * @param {{enabled?: boolean, health: string, extensionId: string, posted?: boolean}} ctx
 *   posted: the download answers a form POST (see wasPosted); the App can only GET, so Chrome keeps it.
 * @returns {boolean}
 */
export function shouldCapture(item, { enabled = CAPTURE_DEFAULT, health, extensionId, posted = false }) {
  if (!enabled) return false;
  if (posted) return false;
  if (health !== 'paired') return false; // App offline or not paired: Chrome keeps it
  if (!item || item.state === 'complete' || item.state === 'interrupted') return false;
  if (item.incognito) return false; // incognito cookies never reach the App
  if (item.byExtensionId && item.byExtensionId === extensionId) return false; // started by this Extension
  return webUrl(item) !== null; // blob:, data:, file:, filesystem: stay in Chrome
}

/** How long a form POST is remembered: its download starts right after it. */
export const POST_MEMORY_MS = 60_000;

/**
 * Records a page or frame request sent as POST (webRequest.onBeforeRequest details) in `posts`
 * (Map url -> time), and forgets entries older than POST_MEMORY_MS.
 */
export function notePost(posts, details, now) {
  for (const [url, at] of posts) if (now - at > POST_MEMORY_MS) posts.delete(url);
  if (details?.method === 'POST' && /^https?:\/\//i.test(details.url ?? '')) posts.set(details.url, now);
}

/** Did this download's request (item.url, before redirects) come from a recent form POST? */
export function wasPosted(posts, url, now) {
  const at = posts.get(url);
  return at !== undefined && now - at <= POST_MEMORY_MS;
}

/** Cookie header from chrome.cookies.getAll() results; null when none. */
export function cookieHeader(cookies) {
  const parts = (cookies ?? []).filter((c) => c && c.name).map((c) => `${c.name}=${c.value ?? ''}`);
  return parts.length > 0 ? parts.join('; ') : null;
}

/** File name part of Chrome's suggested path (either separator); null when empty. */
export function baseName(path) {
  const name = (path ?? '').split(/[\\/]/).pop().trim();
  return name.length > 0 ? name : null;
}

/** Create File Download body for the App. */
export function fileBody(item, cookies, userAgent) {
  const size = item.totalBytes > 0 ? item.totalBytes : item.fileSize > 0 ? item.fileSize : null;
  const link = /^https?:\/\//i.test(item.url ?? '') ? item.url : null;
  return {
    url: webUrl(item),
    linkUrl: link, // before redirects: the App's duplicate key (signed final addresses change at every click)
    pageUrl: item.referrer || null,
    referrer: item.referrer || null,
    cookies: cookieHeader(cookies),
    userAgent: userAgent || null,
    fileName: baseName(item.filename),
    size,
  };
}

/**
 * What to do after Create File Download.
 * duplicate: already downloaded (the App's one check); Chrome's copy goes, a notification offers Download anyway.
 * @param {{status?: number, body?: any, error?: unknown}} r
 * @returns {{kind: 'created', download: any} | {kind: 'duplicate', previous: any, download: any}
 *   | {kind: 'chrome-keeps', reason: string}}
 */
export function captureOutcome(r) {
  if (r.status === 201) return { kind: 'created', download: r.body };
  if (r.status === 409 && r.body?.error === 'duplicate')
    return { kind: 'duplicate', previous: r.body.previous ?? null, download: r.body.download ?? null };
  if (r.status === 422) return { kind: 'chrome-keeps', reason: r.body?.message ?? 'The App could not reach the file' };
  if (r.error) return { kind: 'chrome-keeps', reason: 'The App did not answer' };
  return { kind: 'chrome-keeps', reason: `The App answered ${r.status}` };
}

/** Notification text once the App has it. */
export function capturedMessage(download) {
  return `${download?.title || 'The file'} is downloading in the App.`;
}
