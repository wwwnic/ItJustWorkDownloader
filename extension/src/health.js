// Pairing / Health status and the badge it implies. Pure.
//
// Health: 'paired' | 'bad-token' | 'unpaired' | 'offline'

/** @param {{status?: number, error?: unknown, noToken?: boolean}} r */
export function healthFromResponse(r) {
  if (r.noToken) return 'unpaired';
  if (r.status === 200) return 'paired';
  if (r.status === 401) return 'bad-token';
  return 'offline';
}

const BLUE = '#1a73e8';
const GREY = '#777777';
const RED = '#d93025';
const GREEN = '#188038';

/**
 * Badge for the tab: its Detected Video count, green once the Formats of one of them are ready (Prepared Formats).
 * @returns {{text: string, color: string}}
 */
export function badgeFor(health, count, ready = 0) {
  if (health === 'offline') return { text: 'off', color: GREY };
  if (health === 'bad-token' || health === 'unpaired') return { text: 'key', color: RED };
  return { text: count > 0 ? String(count) : '', color: ready > 0 ? GREEN : BLUE };
}

/** Human text for popup and settings page. */
export const HEALTH_TEXT = {
  paired: 'Paired with the App.',
  'bad-token': 'The App rejected the token. Paste the token shown by the App in Settings.',
  unpaired: 'Not paired yet. Paste the token shown by the App in Settings.',
  offline: 'App offline. Start the App, then try again.',
};
