// Talks to the App over http://127.0.0.1:<port>/api. Every request carries X-Token.
// Ticket 10: add listFormats / createDownload here on top of apiFetch.

import { healthFromResponse } from './health.js';

export const DEFAULT_PORT = 5179; // AppSettings.DefaultPort in the App

/** @returns {Promise<{token: string, port: number}>} */
export async function getSettings() {
  const { token = '', port = DEFAULT_PORT } = await chrome.storage.local.get(['token', 'port']);
  return { token: token.trim(), port: Number(port) || DEFAULT_PORT };
}

export function baseUrl(port) {
  return `http://127.0.0.1:${port}/api`;
}

/**
 * fetch() against the App with the token header and a timeout.
 * Throws on network error / timeout; returns the Response otherwise (check .status).
 */
export async function apiFetch(path, { timeoutMs = 3000, headers, ...init } = {}) {
  const { token, port } = await getSettings();
  const ctrl = new AbortController();
  const timer = setTimeout(() => ctrl.abort(), timeoutMs);
  try {
    return await fetch(baseUrl(port) + path, {
      ...init,
      headers: { ...headers, 'X-Token': token },
      signal: ctrl.signal,
    });
  } finally {
    clearTimeout(timer);
  }
}

/** @returns {Promise<'paired'|'bad-token'|'unpaired'|'offline'>} */
export async function checkHealth() {
  const { token } = await getSettings();
  if (!token) return healthFromResponse({ noToken: true });
  try {
    const res = await apiFetch('/health');
    return healthFromResponse({ status: res.status });
  } catch (error) {
    return healthFromResponse({ error });
  }
}
