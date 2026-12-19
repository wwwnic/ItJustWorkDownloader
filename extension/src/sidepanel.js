// The side panel: starts the App if needed (start on demand, through the background), then shows the App's
// own page in a frame and hands it the token. A message with Try again / Settings when the App can't be used.

import { getSettings } from './api.js';
import { STARTING_TEXT } from './launch.js';
import { panelView, panelUrl, appOrigin, closeListView, frameMessage, latestWins, stuckText, PANEL_LOAD_MS } from './panel.js';

const frame = document.getElementById('frame');
const message = document.getElementById('message');
const text = document.getElementById('text');
const retry = document.getElementById('retry');
const settings = document.getElementById('settings');

const canClosePanel = typeof chrome.sidePanel?.close === 'function';
async function closePanel() {
  if (!canClosePanel) return;
  try {
    await closeListView();
  } catch {
    window.alert('Could not close the side panel. Use Chrome’s side panel button to close it.');
  }
}

let port = null;
let loading = false;

// The App's page must ask for the token soon after the frame is set; if it never does (an App or web page older
// than the Extension, a page that failed), say why instead of leaving the panel blank.
let watch = null;
let frameAsked = false;
async function checkStuck() {
  if (frame.hidden || frameAsked) return;
  let status = 0, body = '';
  try {
    const res = await fetch(panelUrl(port), { cache: 'no-store' });
    status = res.status;
    body = await res.text();
  } catch {}
  if (frame.hidden || frameAsked) return;
  showMessage(stuckText(status, body), { action: 'retry' });
}

function showMessage(words, { busy = false, action = null, label = 'Try again' } = {}) {
  clearTimeout(watch);
  frame.hidden = true;
  frame.removeAttribute('src'); // a stopped App's page would only show its own error
  message.hidden = false;
  text.className = `text ${busy ? 'busy' : 'problem'}`;
  text.replaceChildren(...(busy ? [Object.assign(document.createElement('span'), { className: 'spinner' })] : []), words);
  retry.hidden = action !== 'retry';
  retry.textContent = label;
  settings.hidden = action !== 'settings';
}

function showFrame() {
  message.hidden = true;
  frame.hidden = false;
  if (frame.getAttribute('src') === panelUrl(port)) return;
  frameAsked = false;
  clearTimeout(watch);
  watch = setTimeout(checkStuck, PANEL_LOAD_MS);
  frame.src = panelUrl(port);
}

function render(view) {
  if (view.kind === 'frame') showFrame();
  else showMessage(view.text, { action: view.action, label: view.label });
}

/**
 * Start the App if it isn't answering (same as the popup), then show the list. One load at a time; a token or
 * port saved in Settings during a load makes one more load after it, so the change isn't missed.
 */
const load = latestWins(async () => {
  loading = true;
  try {
    ({ port } = await getSettings());
    const { health = 'offline' } = await chrome.storage.session.get('health');
    showMessage(health === 'offline' ? STARTING_TEXT : 'Connecting…', { busy: true });
    const out = await chrome.runtime.sendMessage({ type: 'start-app' });
    render(panelView(out?.health ?? 'offline', out?.start));
  } catch (e) {
    showMessage(`The download list could not open: ${e?.message ?? e}`, { action: 'retry' });
  } finally {
    loading = false;
  }
});

let lastCheck = 0;
window.addEventListener('message', async (event) => {
  switch (frameMessage(event, frame.contentWindow, port)) {
    case 'ready': {
      frameAsked = true;
      clearTimeout(watch);
      // Only to the App's origin: if the frame went anywhere else, the token isn't delivered.
      const { token } = await getSettings();
      frame.contentWindow?.postMessage({ type: 'dm-token', token, canClosePanel }, appOrigin(port));
      break;
    }
    case 'close-panel':
      await closePanel();
      break;
    case 'open-tab':
      chrome.runtime.sendMessage({ type: 'open-list-tab', query: event.data.query });
      break;
    case 'unreachable':
      // The page can't reach the App: check Health now rather than at the next 30 s check (at most every 3 s).
      if (Date.now() - lastCheck > 3000) {
        lastCheck = Date.now();
        chrome.runtime.sendMessage({ type: 'check-health' });
      }
      break;
  }
});

chrome.storage.onChanged.addListener((changes, area) => {
  if (area === 'local' && (changes.token || changes.port)) return load();
  if (area !== 'session' || !changes.health || loading) return;
  const health = changes.health.newValue;
  if (health === 'paired' && frame.hidden) load(); // the App is back (started elsewhere): show the list again
  else if (health !== 'paired' && !frame.hidden) render(panelView(health, null, { stopped: true }));
});

const closeButton = document.getElementById('close-panel');
closeButton.hidden = !canClosePanel;
closeButton.addEventListener('click', closePanel);
retry.addEventListener('click', load);
settings.addEventListener('click', () => chrome.runtime.openOptionsPage());

load();
