// Decides whether a network response is a Detected Video, and how to label it.
// Pure: no chrome.* use, so it runs under node --test.

const BY_EXTENSION = { mp4: 'mp4', webm: 'webm', m3u8: 'hls', mpd: 'dash' };
// Other video files. Servers often send these as application/octet-stream, so the name decides. No .m4v: DASH
// players use it for stream segments, which would flood the list (a video/mp4 one is still spotted by its type).
const OTHER_VIDEO_FILES = {
  mkv: 'mkv', mov: 'mov', avi: 'avi', flv: 'flv', wmv: 'wmv', mpg: 'mpg', mpeg: 'mpg', '3gp': '3gp', ogv: 'ogv', m2ts: 'm2ts',
};
const FILE_KINDS = { mp4: 'mp4', webm: 'webm', ...OTHER_VIDEO_FILES };
// Types that say nothing about the content: the Content-Disposition file name is worth a look.
const GENERIC_TYPES = new Set(['', 'application/octet-stream', 'binary/octet-stream', 'application/force-download', 'application/x-download']);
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

/** Extension of the file name in a Content-Disposition header ('' when there is none). */
function dispositionExtension(disposition) {
  const m = /filename\*?\s*=\s*(?:"([^"]*)"|([^;]*))/i.exec(disposition ?? '');
  return m ? pathExtension((m[1] ?? m[2]).trim()) : '';
}

/**
 * Kind of Detected Video a network response is, or null when it isn't one.
 * @param {{url: string, contentType?: string, disposition?: string}} response
 * @returns {string|null} 'mp4'|'webm'|'hls'|'dash', another file type ('mkv', 'mov'...), or 'video' (type unknown)
 */
export function detectedVideoKind({ url, contentType, disposition }) {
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
  // .m2ts files are MPEG-TS too: checked before the segment types. A web page named like a video is not one.
  if (OTHER_VIDEO_FILES[ext] && mime !== 'text/html') return OTHER_VIDEO_FILES[ext];
  if (SEGMENT_EXTENSIONS.has(ext) || SEGMENT_TYPES.has(mime)) return null;

  if (BY_EXTENSION[ext]) return BY_EXTENSION[ext];
  if (HLS_TYPES.has(mime)) return 'hls';
  if (mime === DASH_TYPE) return 'dash';
  if (mime === 'video/mp4') return 'mp4';
  if (mime === 'video/webm') return 'webm';
  if (mime.startsWith('video/')) return 'video';
  if (GENERIC_TYPES.has(mime)) return FILE_KINDS[dispositionExtension(disposition)] ?? null;
  return null;
}
