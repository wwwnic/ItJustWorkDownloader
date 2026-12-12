// Decides whether a network response is a Detected Video, and how to label it.
// Pure: no chrome.* use, so it runs under node --test.

const BY_EXTENSION = { mp4: 'mp4', webm: 'webm', m3u8: 'hls', mpd: 'dash' };
const SEGMENT_EXTENSIONS = new Set(['ts', 'm4s']);
const HLS_TYPES = new Set(['application/vnd.apple.mpegurl', 'application/x-mpegurl', 'audio/mpegurl', 'audio/x-mpegurl']);
const SEGMENT_TYPES = new Set(['video/mp2t', 'video/iso.segment']);
const DASH_TYPE = 'application/dash+xml';

function pathExtension(pathname) {
  const m = /\.([a-z0-9]+)$/i.exec(pathname);
  return m ? m[1].toLowerCase() : '';
}

function mimeOf(contentType) {
  return (contentType ?? '').split(';')[0].trim().toLowerCase();
}

/**
 * Kind of Detected Video a network response is, or null when it isn't one.
 * @param {{url: string, contentType?: string}} response
 * @returns {'mp4'|'webm'|'hls'|'dash'|'video'|null}
 */
export function detectedVideoKind({ url, contentType }) {
  let parsed;
  try {
    parsed = new URL(url);
  } catch {
    return null;
  }
  if (parsed.protocol !== 'http:' && parsed.protocol !== 'https:') return null;
  // YouTube streams in ranged chunks; the page URL is what yt-dlp needs there.
  if (parsed.hostname.endsWith('.googlevideo.com')) return null;

  const ext = pathExtension(parsed.pathname);
  const mime = mimeOf(contentType);
  if (SEGMENT_EXTENSIONS.has(ext) || SEGMENT_TYPES.has(mime)) return null;

  if (BY_EXTENSION[ext]) return BY_EXTENSION[ext];
  if (HLS_TYPES.has(mime)) return 'hls';
  if (mime === DASH_TYPE) return 'dash';
  if (mime === 'video/mp4') return 'mp4';
  if (mime === 'video/webm') return 'webm';
  if (mime.startsWith('video/')) return 'video';
  return null;
}
