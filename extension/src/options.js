import { getSettings, checkHealth, DEFAULT_PORT } from './api.js';
import { HEALTH_TEXT } from './health.js';
import { openList, OFFLINE_TEXT } from './applist.js';

const tokenEl = document.getElementById('token');
const portEl = document.getElementById('port');
const pairingEl = document.getElementById('pairing');

async function showPairing() {
  pairingEl.className = '';
  pairingEl.textContent = 'Checking…';
  const health = await checkHealth();
  pairingEl.className = health === 'paired' ? 'paired' : health === 'offline' ? '' : 'bad';
  pairingEl.textContent = HEALTH_TEXT[health];
}

document.getElementById('form').addEventListener('submit', async (e) => {
  e.preventDefault();
  const port = Number(portEl.value) || DEFAULT_PORT;
  portEl.value = port;
  await chrome.storage.local.set({ token: tokenEl.value.trim(), port });
  await showPairing();
});

document.getElementById('open-list').addEventListener('click', async (e) => {
  e.preventDefault();
  const note = document.getElementById('open-list-note');
  note.textContent = '';
  const { port } = await getSettings();
  const { id: windowId } = await chrome.windows.getCurrent();
  if ((await openList({ port, windowId })) === 'offline') note.textContent = OFFLINE_TEXT;
});

chrome.commands
  .getAll()
  .then((cmds) => {
    const key = cmds.find((c) => c.name === 'open-download-list')?.shortcut;
    document.getElementById('shortcut-note').textContent = key
      ? `Keyboard shortcut for the download list: ${key} (change it at chrome://extensions/shortcuts).`
      : 'You can set a keyboard shortcut for the download list at chrome://extensions/shortcuts.';
  })
  .catch(() => {});

const { token, port } = await getSettings();
tokenEl.value = token;
portEl.value = port;
await showPairing();
