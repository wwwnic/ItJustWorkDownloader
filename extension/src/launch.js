// Start on demand: when the Extension needs the App and it isn't answering, Chrome starts it through the
// Native Host (the App's own exe, registered with Chrome every time the App starts).

/** Native Host name; the same in the App (NativeHost.Name). */
export const HOST_NAME = 'com.itjustwork.downloadmanager';

/** The Native Host waits up to 30 s for the App to answer. */
export const START_TIMEOUT_MS = 40_000;

export const NOT_SET_UP_TEXT = "The App isn't running. Start it once yourself; after that, Chrome starts it when you need it.";
export const STARTING_TEXT = 'Starting the App…';

/**
 * What came of asking the Native Host. Pure.
 * @param {{reply?: any, error?: unknown}} r
 * @returns {{kind: 'started'|'running'|'not-set-up'|'failed', message?: string}}
 */
export function startOutcome(r) {
  if (r?.error !== undefined) {
    const text = String(r.error?.message ?? r.error);
    // Not registered with Chrome yet, or this Extension's id isn't in the manifest (it hasn't paired with
    // the App since the App was updated).
    if (/not found|forbidden/i.test(text)) return { kind: 'not-set-up', message: NOT_SET_UP_TEXT };
    return { kind: 'failed', message: `The App could not start: ${text}` };
  }
  const status = r?.reply?.status;
  if (status === 'started' || status === 'running') return { kind: status };
  return { kind: 'failed', message: `The App could not start: ${r?.reply?.message || 'no answer from the App.'}` };
}

/** Ask Chrome to run the Native Host, which starts the App if needed. Never throws. */
export async function startApp({ chromeApi = chrome, timeoutMs = START_TIMEOUT_MS } = {}) {
  let timer;
  const timeout = new Promise((_, reject) => {
    timer = setTimeout(() => reject(new Error('no answer in time.')), timeoutMs);
  });
  try {
    const reply = await Promise.race([chromeApi.runtime.sendNativeMessage(HOST_NAME, { type: 'start' }), timeout]);
    return startOutcome({ reply });
  } catch (error) {
    return startOutcome({ error });
  } finally {
    clearTimeout(timer);
  }
}

/** fn, but a call while one is running gets the running call's promise (one start at a time). */
export function oneAtATime(fn) {
  let running = null;
  return (...args) => {
    if (!running) running = Promise.resolve().then(() => fn(...args)).finally(() => { running = null; });
    return running;
  };
}

/** The status line when the App still isn't answering after a start was tried. */
export function offlineText(start, fallback) {
  return start && start.kind !== 'started' && start.kind !== 'running' ? start.message : fallback;
}
