// Format picker logic for the popup (ticket 10). Pure: no DOM, no chrome.*, no fetch.

import { HEALTH_TEXT } from './health.js';

/**
 * Failures common to both calls. r = { status?, body?, error? }
 * (error = fetch threw: App unreachable, or our timeout aborted it).
 */
function failure(r) {
  if (r.error?.name === 'AbortError') return { kind: 'error', message: 'The App took too long to answer. Try again.' };
  if (r.error) return { kind: 'error', message: HEALTH_TEXT.offline };
  if (r.status === 401) return { kind: 'error', message: HEALTH_TEXT['bad-token'] };
  return { kind: 'error', message: r.body?.message ?? `The App answered with an error (${r.status}).` };
}

/**
 * What the popup's list shows for a Detected Video: the page's title, as the picker will (media file names are
 * often just "master.m3u8"), with the file name below to tell several videos of one page apart.
 * @param {{mediaUrl: string|null, kind: string, label: string, pageTitle?: string}} video
 * @returns {{name: string, detail: string}}
 */
export function listText(video) {
  if (!video.mediaUrl) return { name: video.label, detail: 'From the page address' };
  const what = video.kind === 'hls' || video.kind === 'dash' ? 'Stream' : 'File';
  return { name: video.pageTitle?.trim() || video.label, detail: `${what} · ${video.label}` };
}

/**
 * List Formats response → { kind: 'formats', listed } | { kind: 'not-supported', message } | { kind: 'error', message }.
 * When the Formats came from the media URL, yt-dlp's title is only the file name ("index" for most HLS
 * playlists), so the page's title is used instead when the tab has one.
 * @param {{pageTitle?: string, pageUrl?: string}} [video] the clicked Detected Video
 */
export function formatsOutcome(r, video = {}) {
  if (r.status === 200 && r.body?.formats?.length > 0) {
    const pageTitle = video.pageTitle?.trim();
    const listed = r.body.source === 'media' && pageTitle ? { ...r.body, title: pageTitle } : r.body;
    // Use the clicked tab's page even when the response was cached by media URL.
    if (listed.source === 'media' && video.pageUrl)
      return { kind: 'formats', listed: { ...listed, watchPageUrl: video.pageUrl } };
    return { kind: 'formats', listed };
  }
  if (r.status === 200 || r.status === 422)
    return { kind: 'not-supported', message: r.body?.message ?? 'No Formats found: this video is not supported.' };
  return failure(r);
}

/**
 * Create Download response → { kind: 'created', download } | { kind: 'duplicate', message, download, previous }
 * | { kind: 'error', message }. download: the row while still in the list (else null).
 */
export function createOutcome(r) {
  if (r.status === 201) return { kind: 'created', download: r.body };
  if (r.status === 409 && r.body?.error === 'duplicate')
    return { kind: 'duplicate', message: r.body.message, download: r.body.download ?? null, previous: r.body.previous ?? null };
  return failure(r);
}

/** Under a minute: the double-click case. */
const MOMENT_MS = 60_000;

/**
 * The "already downloaded" sentence, from the App's 409: a row still in the list that you have (previous, plus the row).
 * @param {{title?: string, possible?: boolean, downloadedAt?: string, fileExists?: boolean, inList?: boolean}|null} previous
 * @param {{state?: string, durationSeconds?: number, sourceSizeBytes?: number, totalBytes?: number, sizeIsExact?: boolean, formatLabel?: string}|null} download
 * @param {number} now ms
 * @param {string} [locale] date format (default: the browser's)
 */
export function duplicateText(previous, download, now, locale) {
  if (!previous) return 'This is already in your download list.'; // older App
  const at = Date.parse(previous.downloadedAt);
  const when = Number.isNaN(at) ? ''
    : now - at < MOMENT_MS ? ' a moment ago'
    : ` on ${new Date(at).toLocaleDateString(locale, { day: 'numeric', month: 'short', year: 'numeric' })}`;
  const state = download?.state;
  if (previous.possible) {
    const seconds = Math.round(download?.durationSeconds);
    const duration = seconds > 0 ? Math.floor(seconds / 60) + ':' + String(seconds % 60).padStart(2, '0') : '';
    const bytes = download?.sourceSizeBytes ?? (state === 'Done' ? download?.totalBytes : null);
    const size = sizeText(bytes, download?.sourceSizeBytes != null && !download.sizeIsExact);
    const details = [download?.formatLabel, duration, size, state !== 'Done' && state].filter(Boolean).join(' · ');
    return `You may already have this video. “${previous.title}”${details ? ' (' + details + ')' : ''} was added${when}.`;
  }
  if (state && state !== 'Done') return `It's already in your download list (${state}), added${when}.`;
  if (previous.inList === false) { // an App from before only-what-i-have: it also remembered deleted rows
    const file = previous.fileExists ? 'The file is still in your folder.' : 'The file is no longer there.';
    return `You downloaded this${when}. ${file}`;
  }
  return when ? `You already have this. You downloaded it${when}.` : 'You already have this.';
}

/**
 * Play response (POST /downloads/{id}/play) → what the popup says:
 * { kind: 'playing', message } | { kind: 'link', message, url } (VLC missing or failed: the link to copy)
 * | { kind: 'not-yet', message } | { kind: 'error', message }.
 */
export function playOutcome(r, alreadyConfirmed = false) {
  if (r.status === 200) return { kind: 'playing', message: 'VLC is starting. The video keeps downloading while you watch.' };
  if (r.body?.playUrl && (r.status === 422 || r.status === 500))
    return { kind: 'link', message: r.body.message ?? 'VLC could not be started.', url: r.body.playUrl };
  if (r.status === 409 && r.body?.error === 'not_playable_yet') return { kind: 'not-yet', message: r.body.message };
  if (r.error?.name === 'AbortError')
    return { kind: 'error', message: alreadyConfirmed
      ? 'The video did not start in time. Try Watch again in a moment.'
      : 'The video did not start in time. It keeps downloading: try Watch again in a moment.' };
  return failure(r);
}

/** Approximate size → "~246 KB"; '' when unknown. */
export function sizeText(bytes, estimated = true) {
  if (bytes == null) return '';
  const units = ['B', 'KB', 'MB', 'GB'];
  let n = bytes;
  let i = 0;
  while (n >= 1024 && i < units.length - 1) {
    n /= 1024;
    i++;
  }
  const shown = n < 10 && i > 0 ? n.toFixed(1).replace(/\.0$/, '') : String(Math.round(n));
  return `${estimated ? "~" : ""}${shown} ${units[i]}`;
}

/**
 * Create Download body. The watch page is metadata. Download from the URL that yielded the Formats
 * (List Formats' sourceUrl), in the field it came from, with the player's headers (player.playerHeaders) when
 * that is the media URL.
 * @param {{title: string, source: 'page'|'media', sourceUrl: string, watchPageUrl?: string}} listed List Formats 200 body
 * @param {{id: string, label: string, approxSizeBytes?: number, durationSeconds?: number, sizeIsExact?: boolean}} format chosen Format
 */
export function createBody(listed, format, force, headers = {}) {
  const urlField = listed.source === 'media' ? 'mediaUrl' : 'pageUrl';
  return {
    [urlField]: listed.sourceUrl,
    ...(listed.watchPageUrl ? { watchPageUrl: listed.watchPageUrl } : {}),
    formatId: format.id,
    formatLabel: format.label,
    ...(format.approxSizeBytes > 0 ? { sourceSizeBytes: format.approxSizeBytes, sizeIsExact: format.sizeIsExact === true } : {}),
    ...(format.durationSeconds > 0 ? { durationSeconds: format.durationSeconds } : {}),
    title: listed.title,
    force,
    ...(listed.source === 'media' ? headers : {}),
  };
}

/** A page can contain several different streams. Match each by its own source. */
export function savedSource(video) {
  return video.mediaUrl || video.pageUrl;
}

export function savedDetails(download, locale) {
  return [download.formatLabel, sizeText(download.totalBytes, false),
    new Date(download.createdAt).toLocaleDateString(locale), download.watchedAt ? 'Watched' : download.resumeSeconds > 0
      ? 'In progress · ' + Math.floor(download.resumeSeconds / 60) + ':' + String(download.resumeSeconds % 60).padStart(2, '0')
      : 'Unwatched']
    .filter(Boolean).join(' · ');
}
