const DASH = '—'
const UNITS = ['B', 'KB', 'MB', 'GB', 'TB']

export function bytes(n) {
  if (n == null) return DASH
  let i = 0
  while (n >= 1024 && i < UNITS.length - 1) { n /= 1024; i++ }
  return `${n.toFixed(i === 0 ? 0 : 1)} ${UNITS[i]}`
}

/** Speed is null unless the Download is Downloading. */
export const speed = (bps) => (bps == null ? DASH : `${bytes(bps)}/s`)

/** Percent is null while the total size is unknown. */
export const percent = (p) => (p == null ? DASH : `${p.toFixed(1)} %`)

/** "12.3 MB / 40.0 MB", or just downloaded bytes when the total is unknown. */
export function size(d) {
  if (d.totalBytes != null) return `${bytes(d.downloadedBytes)} / ${bytes(d.totalBytes)}`
  return d.downloadedBytes ? bytes(d.downloadedBytes) : DASH
}
