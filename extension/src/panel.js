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

const FRAME_MESSAGES = { 'dm-panel-ready': 'ready', 'dm-open-tab': 'open-tab', 'dm-unreachable': 'unreachable' };

/**
 * A message from the App's page in the panel's frame, or null for anything else (another frame, another
 * origin, an unknown message): 'ready' (send the token), 'open-tab', 'unreachable'.
 */
export function frameMessage(event, frameWindow, port) {
  if (!frameWindow || event?.source !== frameWindow || event.origin !== appOrigin(port)) return null;
  return FRAME_MESSAGES[event.data?.type] ?? null;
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
