// Talks to the App over http://127.0.0.1:<port>/api. Every request carries X-Token.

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

/**
 * POST JSON; never throws.
 * @returns {Promise<{status?: number, body?: any, error?: unknown}>}
 */
async function postJson(path, data, timeoutMs) {
  try {
    const res = await apiFetch(path, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(data),
      timeoutMs,
    });
    const body = await res.json().catch(() => undefined);
    return { status: res.status, body };
  } catch (error) {
    return { error };
  }
}

// yt-dlp may take up to 90s per URL, page then media: allow both plus margin.
const FORMATS_TIMEOUT_MS = 190_000;
const CREATE_TIMEOUT_MS = 10_000;

/**
 * List Formats. Feed the result to picker.formatsOutcome.
 * headers: player.playerHeaders for the media URL (the App tries the page URL without them).
 */
export function listFormats({ pageUrl, mediaUrl }, headers = {}) {
  return postJson('/formats', { pageUrl, mediaUrl, ...headers }, FORMATS_TIMEOUT_MS);
}

/** Create Download. Build the body with picker.createBody; feed the result to picker.createOutcome. */
export function createDownload(body) {
  return postJson('/downloads', body, CREATE_TIMEOUT_MS);
}

// The App waits up to 30 s for the first bytes before it starts VLC.
const PLAY_TIMEOUT_MS = 40_000;

/** Play: starts VLC on the Download (it keeps downloading). Feed the result to picker.playOutcome. */
export function playDownload(id) {
  return postJson(`/downloads/${encodeURIComponent(id)}/play`, {}, PLAY_TIMEOUT_MS);
}

// The App probes the file (up to 15 s) before answering.
const CREATE_FILE_TIMEOUT_MS = 20_000;

/** Create File Download (Captured Download). Build the body with capture.fileBody; feed the result to capture.captureOutcome. */
export function createFileDownload(body) {
  return postJson('/downloads/file', body, CREATE_FILE_TIMEOUT_MS);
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
