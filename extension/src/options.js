import { getSettings, checkHealth, DEFAULT_PORT } from './api.js';
import { HEALTH_TEXT } from './health.js';
import { openList, OFFLINE_TEXT } from './applist.js';
import { PREPARE_DEFAULT } from './prepare.js';
import { offlineText } from './launch.js';
import { openListView } from './panel.js';
import { autoPair, PAIRING_TEXT } from './pairing.js';
import { knownTheme } from './theme.js';

const tokenEl = document.getElementById('token');
const portEl = document.getElementById('port');
const pairingEl = document.getElementById('pairing');

const pairNote = document.getElementById('pair-note');

async function showPairing() {
  pairingEl.className = '';
  pairingEl.textContent = 'Checking…';
  const [health, { pairedBy }] = await Promise.all([checkHealth(), chrome.storage.local.get('pairedBy')]);
  pairingEl.className = health === 'paired' ? 'paired' : health === 'offline' ? '' : 'bad';
  pairingEl.textContent = health === 'paired' && pairedBy === 'auto' ? 'Paired with the App (automatically).' : HEALTH_TEXT[health];
}

// "Pair with the App": the App's token and port through Chrome (the App doesn't have to be running).
const pairButton = document.getElementById('pair');
pairButton.addEventListener('click', async () => {
  pairButton.disabled = true;
  pairNote.textContent = PAIRING_TEXT;
  try {
    const out = await autoPair();
    pairNote.textContent = out.kind === 'paired' ? '' : out.message;
    if (out.kind === 'paired') {
      const { token, port } = await getSettings();
      tokenEl.value = token;
      portEl.value = port;
    }
    await showPairing();
  } finally {
    pairButton.disabled = false;
  }
});

document.getElementById('form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const port = Number(portEl.value) || DEFAULT_PORT;
  portEl.value = port;
  await chrome.storage.local.set({ token: tokenEl.value.trim(), port, pairedBy: 'manual' });
  pairNote.textContent = '';
  await showPairing();
});

// "Open download list": the side panel (it starts the App itself), else the App's page in a tab.
let pageWindowId = null; // known before any click: sidePanel.open must be called at once, within the click
chrome.windows.getCurrent().then((w) => { pageWindowId = w.id; }).catch(() => {});
document.getElementById('open-list').addEventListener('click', (e) => {
  e.preventDefault();
  openListView({ windowId: pageWindowId, fallback: openListInTab });
});

async function openListInTab() {
  const note = document.getElementById('open-list-note');
  note.textContent = '';
  const { start } = await chrome.runtime.sendMessage({ type: 'start-app' }).catch(() => ({}));
  const { port } = await getSettings();
  const { id: windowId } = await chrome.windows.getCurrent();
  if ((await openList({ port, windowId })) === 'offline') note.textContent = offlineText(start, OFFLINE_TEXT);
}

chrome.commands
  .getAll()
  .then((cmds) => {
    const key = cmds.find((c) => c.name === 'open-download-list')?.shortcut;
    document.getElementById('shortcut-note').textContent = key
      ? `Keyboard shortcut for the download list: ${key} (change it at chrome://extensions/shortcuts).`
      : 'You can set a keyboard shortcut for the download list at chrome://extensions/shortcuts.';
  })
  .catch(() => {});

// "Prepare video info in advance" (Prepared Formats), saved at once.
const prepareBox = document.getElementById('prepare');
const { prepareEnabled = PREPARE_DEFAULT } = await chrome.storage.local.get('prepareEnabled');
prepareBox.checked = prepareEnabled;
prepareBox.addEventListener('change', () => chrome.storage.local.set({ prepareEnabled: prepareBox.checked }));

// The "Download" button on videos (video-button.content.js); on unless turned off here.
const videoButtonBox = document.getElementById('video-button');
const { videoButton = true } = await chrome.storage.local.get('videoButton');
videoButtonBox.checked = videoButton;
videoButtonBox.addEventListener('change', () => chrome.storage.local.set({ videoButton: videoButtonBox.checked }));

// Theme (theme.js): shown at once here (theme-boot.js), and given to the App so its page matches.
const themeBoxes = [...document.querySelectorAll('input[name="theme"]')];
const { theme: chosenTheme } = await chrome.storage.local.get('theme');
const shownTheme = knownTheme(chosenTheme) ?? 'system';
for (const box of themeBoxes) {
  box.checked = box.value === shownTheme;
  box.addEventListener('change', async () => {
    if (!box.checked) return;
    await chrome.storage.local.set({ theme: box.value, themePending: true });
    chrome.runtime.sendMessage({ type: 'sync-theme' }).catch(() => {});
  });
}
// Changed on the App's page while this page is open (copied at a Health check).
chrome.storage.onChanged.addListener((changes, area) => {
  if (area !== 'local' || !changes.theme) return;
  const now = knownTheme(changes.theme.newValue) ?? 'system';
  for (const box of themeBoxes) box.checked = box.value === now;
});

const { token, port } = await getSettings();
tokenEl.value = token;
portEl.value = port;
await showPairing();
