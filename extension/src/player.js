// Headers a hosting site's player sends with its media requests (Referer, Origin), so the App can fetch the
// stream the same way: those sites' servers refuse requests without them. Pure: no chrome.* use.

/** How long a request's headers are remembered while waiting for its response. */
export const HEADER_MEMORY_MS = 60_000;
const MAX_REMEMBERED = 500;

function headerValue(headers, name) {
  return headers?.find((h) => h.name?.toLowerCase() === name)?.value ?? null;
}

/**
 * Records the Referer and Origin of a sent request (webRequest.onSendHeaders details with requestHeaders,
 * 'extraHeaders' so Chrome shows them) in `sent` (Map requestId -> {referrer, origin, at}), and forgets old ones.
 */
export function noteSentHeaders(sent, details, now) {
  for (const [id, h] of sent) if (now - h.at > HEADER_MEMORY_MS) sent.delete(id);
  if (!details?.requestId) return;
  const referrer = headerValue(details.requestHeaders, 'referer');
  const origin = headerValue(details.requestHeaders, 'origin');
  if (!referrer && !origin) return;
  if (sent.size >= MAX_REMEMBERED) sent.delete(sent.keys().next().value);
  sent.set(details.requestId, { referrer, origin, at: now });
}

const webOrigin = (s) => (/^https?:\/\/[^/]+$/i.test(s ?? '') ? s : null);

/**
 * Referer and Origin a media response was requested with (webRequest.onResponseStarted details). Falls back to
 * the request's initiator (origin of the frame that asked, usually the player's iframe) when none were seen.
 * @returns {{referrer: string|null, origin: string|null}}
 */
export function sentHeadersFor(sent, details) {
  const h = sent.get(details?.requestId);
  if (h) return { referrer: h.referrer ?? null, origin: h.origin === 'null' ? null : h.origin ?? null };
  const initiator = webOrigin(details?.initiator);
  return { referrer: initiator ? `${initiator}/` : null, origin: null };
}

/**
 * Player headers for the App (List Formats / Create Download bodies) for a Detected Video: its Referer and Origin,
 * Chrome's user agent and the Cookie header for its media URL. Empty for the page entry (no media URL).
 * @param {{mediaUrl?: string|null, referrer?: string|null, origin?: string|null}} video
 * @param {{cookies?: string|null, userAgent?: string|null}} browser
 */
export function playerHeaders(video, { cookies = null, userAgent = null } = {}) {
  if (!video?.mediaUrl) return {};
  const out = {};
  if (video.referrer) out.referrer = video.referrer;
  if (video.origin) out.origin = video.origin;
  if (userAgent) out.userAgent = userAgent;
  if (cookies) out.cookies = cookies;
  return out;
}
