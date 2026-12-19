// Opening the App's download list (its own web page at http://127.0.0.1:<port>/) from the Extension.
// Reuses a tab already showing the list instead of opening a new one each time.

/** Title of the App's page (web/index.html); a tab with another title shows an error page and is reloaded. */
export const LIST_TITLE = 'Download Manager';

const LOOPBACK = new Set(['127.0.0.1', 'localhost', '[::1]']);

export function listUrl(port) {
  return `http://127.0.0.1:${port}/`;
}

/** Is this tab showing the App's download list on this port? */
export function isListTab(tab, port) {
  let url;
  try {
    url = new URL(tab.pendingUrl || tab.url || '');
  } catch {
    return false;
  }
  return (
    url.protocol === 'http:' &&
    LOOPBACK.has(url.hostname) &&
    url.port === String(port) &&
    (url.pathname === '/' || url.pathname === '/index.html')
  );
}

/** The list tab to bring forward: one in the current window first, then the most recently used. */
export function pickListTab(tabs, port, windowId) {
  const found = tabs.filter((t) => isListTab(t, port));
  found.sort(
    (a, b) =>
      Number(b.windowId === windowId) - Number(a.windowId === windowId) ||
      (b.lastAccessed ?? 0) - (a.lastAccessed ?? 0),
  );
  return found[0] ?? null;
}

/** A loaded list tab whose title isn't the App's shows Chrome's error page (App was down): reload it. */
export function needsReload(tab) {
  return tab.status === 'complete' && tab.title !== LIST_TITLE;
}

/** Is the App answering on this port? Any HTTP answer counts (no token needed). */
export async function appRunning(port, { fetchFn = fetch, timeoutMs = 2000 } = {}) {
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    await fetchFn(`http://127.0.0.1:${port}/api/health`, { signal: ctrl.signal, cache: 'no-store' });
    return true;
  } catch {
    return false;
  } finally {
    clearTimeout(timer);
  }
}

/** Text shown when the list can't be opened because the App isn't answering. */
export const OFFLINE_TEXT = "The App isn't running, so the download list can't open. Start the App, then try again.";

/**
 * Open the download list: focus a tab already showing it, otherwise open a new tab.
 * Opened through the tabs API, so the App sees a direct navigation and puts the token in the page.
 * @returns {Promise<'opened'|'focused'|'offline'>}
 */
export async function openList({ chromeApi = chrome, port, windowId, fetchFn, query } = {}) {
  if (!(await appRunning(port, { fetchFn }))) return 'offline';
  const tab = pickListTab(await chromeApi.tabs.query({}), port, windowId);
  const target = new URL(listUrl(port));
  if (typeof query === 'string') target.search = query;
  if (!tab) {
    await chromeApi.tabs.create({ url: target.href, ...(windowId != null ? { windowId } : {}) });
    return 'opened';
  }
  const navigate = typeof query === 'string' && target.href !== (tab.pendingUrl || tab.url);
  await chromeApi.tabs.update(tab.id, { active: true, ...(navigate ? { url: target.href } : {}) });
  if (!navigate && needsReload(tab)) await chromeApi.tabs.reload(tab.id);
  await chromeApi.windows.update(tab.windowId, { focused: true });
  return 'focused';
}
