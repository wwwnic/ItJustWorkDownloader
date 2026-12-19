// The download list in the browser's side panel: the App's own page (GET /panel, served without the token) in
// a frame; the panel hands the token to that frame only, at the App's origin. Pure parts here, tested;
// sidepanel.js wires them up. Uses nothing Chrome-only, so Firefox's sidebar can show the same page later.

import { offlineText } from './launch.js';
import { OFFLINE_TEXT } from './applist.js';
import { HEALTH_TEXT } from './health.js';

/** Shown when the App stops while the panel is open. */
export const STOPPED_TEXT = 'The App stopped, so the list no longer updates.';

export const appOrigin = (port) => `http://127.0.0.1:${port}`;
export const panelUrl = (port) => `${appOrigin(port)}/panel`;

/**
 * What the panel shows for a Health and the start that was tried (ensureApp's answer).
 * @returns {{kind: 'frame'} | {kind: 'message', text: string, action: 'retry'|'settings', label?: string}}
 */
export function panelView(health, start, { stopped = false } = {}) {
  if (health === 'paired') return { kind: 'frame' };
  if (health === 'bad-token' || health === 'unpaired') return { kind: 'message', text: HEALTH_TEXT[health], action: 'settings' };
  if (stopped) return { kind: 'message', text: STOPPED_TEXT, action: 'retry', label: 'Start the App' };
  return { kind: 'message', text: offlineText(start, OFFLINE_TEXT), action: 'retry' };
}

const FRAME_MESSAGES = { 'dm-panel-ready': 'ready', 'dm-open-tab': 'open-tab', 'dm-close-panel': 'close-panel', 'dm-unreachable': 'unreachable' };

/**
 * A message from the App's page in the panel's frame, or null for anything else (another frame, another
 * origin, an unknown message): 'ready' (send the token), 'open-tab', 'close-panel', 'unreachable'.
 */
export function frameMessage(event, frameWindow, port) {
  if (!frameWindow || event?.source !== frameWindow || event.origin !== appOrigin(port)) return null;
  return FRAME_MESSAGES[event.data?.type] ?? null;
}

// Match the window-scoped panel opened by openListView.
export async function closeListView(chromeApi = globalThis.chrome) {
  const { id } = await chromeApi.windows.getCurrent();
  await chromeApi.sidePanel.close({ windowId: id });
}

/** How long the App's page in the frame has to ask for the token before the panel says the list didn't load. */
export const PANEL_LOAD_MS = 8000;

export const OLD_APP_TEXT = "The App running now is an older version without the side panel page. Close the App, rebuild it, then press Try again.";
export const NOT_BUILT_TEXT = "The App's web page isn't built. Run npm run build in the web folder, then press Try again.";
export const OLD_PAGE_TEXT = "The App's web page is an older build. Run npm run build in the web folder, restart the App, then press Try again.";
export const NO_LIST_TEXT = "The download list didn't load in the panel.";

/**
 * Why the frame stayed blank (the page never asked for the token), from the panel's own request for /panel:
 * its status and body, or no status when the request failed. Without this the panel would stay blank.
 */
export function stuckText(status, body = '') {
  if (status === 404) return /npm run build/.test(body) ? NOT_BUILT_TEXT : OLD_APP_TEXT;
  if (status === 200) return OLD_PAGE_TEXT;
  return status ? `${NO_LIST_TEXT} The App answered ${status}.` : NO_LIST_TEXT;
}

/**
 * One run of fn at a time. A call while one runs isn't lost: fn runs once more when it ends (any number of
 * calls meanwhile make one more run), so a Settings change during a load is still applied.
 * @returns {() => Promise<void>} resolves when the runs it caused are done
 */
export function latestWins(fn) {
  let running = null;
  let again = false;
  const run = () => {
    if (running) { again = true; return running; }
    running = (async () => {
      do {
        again = false;
        try { await fn(); } catch (e) { console.error(e); }
      } while (again);
    })().finally(() => { running = null; });
    return running;
  };
  return run;
}

/**
 * "Open download list": the side panel where the browser has one, else today's tab (fallback).
 * Called straight from the click or shortcut: sidePanel.open needs the user's gesture, so nothing is awaited first.
 * @returns {Promise<'panel'|'tab'>}
 */
export async function openListView({ chromeApi = globalThis.chrome, windowId, fallback }) {
  if (chromeApi?.sidePanel?.open && windowId != null) {
    try {
      await chromeApi.sidePanel.open({ windowId });
      return 'panel';
    } catch (e) {
      console.warn('side panel did not open, opening a tab', e);
    }
  }
  await fallback();
  return 'tab';
}
