// The theme the Extension shows (popup, settings, side panel): "system" (the system's light or dark mode), "light"
// or "dark". One choice with the App's page: the App keeps it (its settings file), the Extension keeps a copy in
// chrome.storage.local `theme` so its pages have it at once, even when the App isn't running.
//
// Kept in step on each Health check while paired: a choice made in the Extension's settings is sent to the App
// (`themePending` until the App has it, so a choice made while the App is stopped isn't lost); otherwise the App's
// choice (made on its page) is copied here.

export const THEMES = ['system', 'light', 'dark'];

/** A known theme, or null. */
export function knownTheme(value) {
  return THEMES.includes(value) ? value : null;
}

/**
 * What to do to keep the Extension's theme and the App's in step.
 * @param {{local?: string, pending?: boolean, appTheme?: string}} s appTheme: from the App's settings (undefined: an
 *   older App without a theme, or the App didn't answer)
 * @returns {{send: string} | {adopt: string} | null}
 */
export function themeStep({ local, pending = false, appTheme }) {
  const mine = knownTheme(local) ?? 'system';
  if (pending) return { send: mine };
  const theirs = knownTheme(appTheme);
  if (theirs && theirs !== mine) return { adopt: theirs };
  return null;
}

/**
 * After the App answered a sent theme: whether `themePending` can be cleared. Only for the theme that was sent (a
 * newer choice made meanwhile is sent at the next check), and only once the App took it (2xx) or refused it as a
 * bad value (400: it would refuse it every time).
 */
export function sentDone({ sent, now, status }) {
  return sent === now && ((status >= 200 && status < 300) || status === 400);
}
