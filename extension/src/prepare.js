// Prepared Formats: the background worker asks the App for a tab's Formats as soon as its videos are spotted, so the
// popup can draw the picker at once. This module decides what to ask and what to keep. Pure: no chrome.*, no fetch.
//
// Kept per tab in chrome.storage.session as { [tabId]: { [key]: Prepared } }, key = entryKey(video).
// Prepared = { state: 'preparing', at } | { state: 'ready'|'unsupported', at, response: { status, body } } | { state: 'failed', at }
//   'preparing' is only a hint for the popup: the worker's own list of running requests decides.
//   'failed' (App error, timeout, offline) isn't an answer to show: it only keeps the entry from being asked again
//   for RETRY_MS, so an App that keeps failing isn't asked over and over.

/** Wait this long after a tab's last Detected Video before preparing it: players load several files at first. */
export const PREPARE_DELAY_MS = 1500;
/** Preparing requests at once, across all tabs (a click in the popup doesn't count). */
export const MAX_PREPARING = 2;
/** Media entries prepared per tab, in the order spotted (the master playlist usually comes first). */
export const MAX_MEDIA = 3;
/** How long a list of Formats or a "not supported" answer is kept. */
export const KEEP_MS = 10 * 60 * 1000;
/** After a failed request, the entry isn't prepared again for this long (a click in the popup still asks). */
export const RETRY_MS = 60 * 1000;
export const PREPARE_DEFAULT = true;

const VIDEO_ADDRESS = /\.(m3u8|mp4|webm|mkv|mov|avi|flv|wmv|mpg|mpeg|3gp|ogv|m2ts)$/i;

/** Key of a Detected Video: its media URL, or "page:" + the page URL for the page entry. */
export function entryKey(video) {
  return video.mediaUrl ?? `page:${video.pageUrl}`;
}

/** A tab's player streams from YouTube's servers: the Extension doesn't list those, the page is the video. */
export function isPagePlayerUrl(url) {
  try {
    return new URL(url).hostname.endsWith('.googlevideo.com');
  } catch {
    return false;
  }
}

function isVideoAddress(url) {
  try {
    return VIDEO_ADDRESS.test(new URL(url).pathname);
  } catch {
    return false;
  }
}

/**
 * Entries of a tab worth preparing (videosFor's list): its first MAX_MEDIA media entries, plus the page entry when
 * the page played a stream the Extension doesn't list (pagePlayer) or its address is itself a video file or playlist.
 */
export function toPrepare(videos, { pagePlayer = false } = {}) {
  const page = videos.find((v) => !v.mediaUrl);
  const media = videos.filter((v) => v.mediaUrl).slice(0, MAX_MEDIA);
  const withPage = page && (pagePlayer || isVideoAddress(page.pageUrl));
  return withPage ? [page, ...media] : media;
}

/** Only these answers are kept: a list of Formats, or "not supported". Errors (offline, timeout, bad token) aren't. */
export function isKeepable(r) {
  return r?.status === 200 || r?.status === 422;
}

/** What to keep for a List Formats result: the answer, or a 'failed' mark that holds back the next try. */
export function keptFor(r, now) {
  if (!isKeepable(r)) return { state: 'failed', at: now };
  const ready = r.status === 200 && r.body?.formats?.length > 0;
  return { state: ready ? 'ready' : 'unsupported', at: now, response: { status: r.status, body: r.body } };
}

/** A kept answer that can still be used (not 'preparing' or 'failed', not expired). */
export function isFresh(prepared, now) {
  return !!prepared && !!prepared.response && now - prepared.at < KEEP_MS;
}

/** A recent failure: don't prepare the entry again yet. */
export function isHeldBack(prepared, now) {
  return prepared?.state === 'failed' && now - prepared.at < RETRY_MS;
}

/**
 * Which entries to start now: those not kept and not running, up to the free places.
 * @param {object[]} candidates toPrepare's list
 * @param {object} kept the tab's Prepared map
 * @param {Set<string>} runningKeys keys of the tab's running requests
 * @param {number} runningCount counted requests running across all tabs
 */
export function pickNext(candidates, kept, runningKeys, runningCount, now) {
  const free = Math.max(0, MAX_PREPARING - runningCount);
  const waiting = (v) => !runningKeys.has(entryKey(v)) && !isFresh(kept?.[entryKey(v)], now) && !isHeldBack(kept?.[entryKey(v)], now);
  return candidates.filter(waiting).slice(0, free);
}

/**
 * Drops what the tab no longer lists (left the page, or the query change reset it) and what expired, and the
 * 'preparing' hints of requests that aren't running (the worker was stopped). Returns the same object when unchanged.
 */
export function pruneKept(kept = {}, videos, runningKeys, now) {
  const listed = new Set(videos.map(entryKey));
  const out = {};
  let changed = false;
  for (const [key, p] of Object.entries(kept)) {
    const alive = p.state === 'preparing' ? runningKeys.has(key) : p.state === 'failed' ? isHeldBack(p, now) : isFresh(p, now);
    const keep = listed.has(key) && alive;
    if (keep) out[key] = p;
    else changed = true;
  }
  return changed ? out : kept;
}

/** Number of the tab's listed entries that are ready (a list of Formats kept). */
export function readyCount(kept = {}, videos, now) {
  return videos.filter((v) => kept[entryKey(v)]?.state === 'ready' && isFresh(kept[entryKey(v)], now)).length;
}

/** Best quality in a list of Formats: "up to 720p", or the first label ("Original (mp4)"). */
export function bestText(body) {
  const formats = body?.formats ?? [];
  const heights = formats.map((f) => /^(\d{3,4})p\b/.exec(f.label ?? '')?.[1]).filter(Boolean).map(Number);
  if (heights.length) return `up to ${Math.max(...heights)}p`;
  return formats[0]?.label ?? '';
}

/** What the popup's detail line adds for an entry: '' (not asked yet), 'getting info…', 'up to 720p', 'not supported'. */
export function preparedText(prepared, now) {
  if (prepared?.state === 'preparing') return 'getting info…';
  if (!isFresh(prepared, now)) return '';
  return prepared.state === 'ready' ? bestText(prepared.response.body) : 'not supported';
}
