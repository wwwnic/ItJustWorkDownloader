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
 * @param {{enabled?: boolean, health: string, extensionId: string}} ctx
 * @returns {boolean}
 */
export function shouldCapture(item, { enabled = CAPTURE_DEFAULT, health, extensionId }) {
  if (!enabled) return false;
  if (health !== 'paired') return false; // App offline or not paired: Chrome keeps it
  if (!item || item.state === 'complete' || item.state === 'interrupted') return false;
  if (item.incognito) return false; // incognito cookies never reach the App
  if (item.byExtensionId && item.byExtensionId === extensionId) return false; // ours: a download handed back to Chrome
  return webUrl(item) !== null; // blob:, data:, file:, filesystem: stay in Chrome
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
  return {
    url: webUrl(item),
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
 * @param {{status?: number, body?: any, error?: unknown}} r
 * @returns {{kind: 'created', download: any} | {kind: 'give-back', reason: string}}
 */
export function captureOutcome(r) {
  if (r.status === 201) return { kind: 'created', download: r.body };
  if (r.status === 422) return { kind: 'give-back', reason: r.body?.message ?? 'The App could not reach the file' };
  if (r.error) return { kind: 'give-back', reason: 'The App did not answer' };
  return { kind: 'give-back', reason: `The App answered ${r.status}` };
}

/** Notification text once the App has it. */
export function capturedMessage(download) {
  return `${download?.title || 'The file'} is downloading in the App.`;
}
