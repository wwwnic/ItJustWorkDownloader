// Pairing without typing: the Native Host (the App's own exe, started by Chrome) gives this Extension the
// App's token and port from the App's settings file. Chrome only lets in Extensions whose id the App registered
// (our fixed id, or one that paired by hand before), and the Native Host checks the caller's id again.

import { HOST_NAME, recentlyFailed } from './launch.js';

/** Reading a file takes the Native Host well under a second; Chrome starting the exe can take a few. */
export const PAIR_TIMEOUT_MS = 10_000;

/** After a pair that didn't work, the Extension waits this long before trying by itself again. */
export const PAIR_RETRY_MS = 60_000;

export const PAIRING_TEXT = 'Pairing with the App…';
export const PAIR_NOT_SET_UP_TEXT =
  "The App isn't set up yet. Start it once yourself (it registers itself with Chrome), then pair again.";

/**
 * What came of asking the Native Host to pair. Pure.
 * @param {{reply?: any, error?: unknown}} r
 * @returns {{kind: 'paired', token: string, port: number} | {kind: 'not-set-up'|'failed', message: string}}
 */
export function pairOutcome(r) {
  if (r?.error !== undefined) {
    const text = String(r.error?.message ?? r.error);
    // Not registered with Chrome yet (the App never ran), or this Extension isn't allowed.
    if (/not found|forbidden/i.test(text)) return { kind: 'not-set-up', message: PAIR_NOT_SET_UP_TEXT };
    return { kind: 'failed', message: `Could not pair with the App: ${text}` };
  }
  const reply = r?.reply;
  if (reply?.status === 'paired' && typeof reply.token === 'string' && reply.token && validPort(reply.port))
    return { kind: 'paired', token: reply.token, port: reply.port };
  return { kind: 'failed', message: reply?.message || 'Could not pair with the App: no answer from the App.' };
}

export function validPort(port) {
  return Number.isInteger(port) && port > 0 && port <= 65535;
}

/**
 * Asks the Native Host for the token and port; when it gives them, saves them (pairedBy 'auto'). Never throws.
 * The token never leaves this function except into storage: the result says only how it went and the port.
 */
export async function autoPair({ chromeApi = chrome, timeoutMs = PAIR_TIMEOUT_MS } = {}) {
  let timer;
  const timeout = new Promise((_, reject) => {
    timer = setTimeout(() => reject(new Error('no answer in time.')), timeoutMs);
  });
  let out;
  try {
    const reply = await Promise.race([chromeApi.runtime.sendNativeMessage(HOST_NAME, { type: 'pair' }), timeout]);
    out = pairOutcome({ reply });
  } catch (error) {
    out = pairOutcome({ error });
  } finally {
    clearTimeout(timer);
  }
  if (out.kind !== 'paired') return out;
  try {
    await chromeApi.storage.local.set({ token: out.token, port: out.port, pairedBy: 'auto' });
  } catch (e) {
    return { kind: 'failed', message: `Could not save the pairing: ${e?.message ?? e}` };
  }
  return { kind: 'paired', port: out.port };
}

/** The port to store from a Native Host reply, or null when it is missing or already the one in use. Pure. */
export function newPort(replyPort, current) {
  return validPort(replyPort) && replyPort !== current ? replyPort : null;
}

/**
 * The steps when the Extension needs the App now: Health; not paired (or the token was refused) → pair,
 * then Health again; App not answering → start it, Health again, and pair if its token is now refused (the
 * App was offline, so the old token couldn't be checked before). No pair by itself less than PAIR_RETRY_MS
 * after one that didn't work. Dependencies are passed in (tests).
 * @returns {() => Promise<{health: string, pair?: object, start?: object}>}
 */
export function makeEnsureApp({ refreshHealth, pair, start, now = Date.now }) {
  let pairFailedAt = 0;
  const needsPair = (health) => health === 'unpaired' || health === 'bad-token';
  return async () => {
    const out = {};
    let health = await refreshHealth();
    const tryPair = async () => {
      if (recentlyFailed(pairFailedAt, now(), PAIR_RETRY_MS)) return;
      out.pair = await pair();
      pairFailedAt = out.pair.kind === 'paired' ? 0 : now();
      if (out.pair.kind === 'paired') health = await refreshHealth();
    };
    if (needsPair(health)) await tryPair();
    if (health === 'offline') {
      out.start = await start();
      health = await refreshHealth();
      if (needsPair(health) && !out.pair) await tryPair();
    }
    return { health, ...out };
  };
}
