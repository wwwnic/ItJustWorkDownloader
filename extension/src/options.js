import { getSettings, checkHealth, DEFAULT_PORT } from './api.js';
import { HEALTH_TEXT } from './health.js';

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

const { token, port } = await getSettings();
tokenEl.value = token;
portEl.value = port;
await showPairing();
