const DASH = '—'
const UNITS = ['B', 'KB', 'MB', 'GB', 'TB']

export function sourceDomain({ kind, watchPageUrl, pageUrl, mediaUrl }) {
  const urls = kind === 'File' ? [mediaUrl, pageUrl] : [watchPageUrl, pageUrl, mediaUrl]
  for (const url of urls) {
    if (!url) continue
    try {
      const { hostname, protocol } = new URL(url)
      if (protocol === 'https:' || protocol === 'http:') return hostname.replace(/^www\./, '')
    } catch { /* Try the next available address. */ }
  }
  return ''
}

export function bytes(n) {
  if (n == null) return DASH
  let i = 0
  while (n >= 1024 && i < UNITS.length - 1) { n /= 1024; i++ }
  return `${n.toFixed(i === 0 ? 0 : 1)} ${UNITS[i]}`
}

/** Speed is null unless the Download is Downloading. */
export const speed = (bps) => (bps == null ? DASH : `${bytes(bps)}/s`)

export function summarySpeed(summary) {
  if (!summary) return '…'
  const { counts, reporting, bytesPerSecond } = summary
  if (!counts.Downloading) return speed(0)
  if (!reporting) return DASH
  return speed(bytesPerSecond) + (reporting < counts.Downloading ? ' (partial)' : '')
}

/** Percent is null while the total size is unknown. */
export const percent = (p) => (p == null ? DASH : `${p.toFixed(1)} %`)

export function size(d) {
  if (d.totalBytes == null && d.downloadedBytes == null) return ''
  if (d.state === 'Done' || d.downloadedBytes == null) return bytes(d.totalBytes ?? d.downloadedBytes)
  if (d.totalBytes == null) return bytes(d.downloadedBytes)
  return `${bytes(d.downloadedBytes)} / ${bytes(d.totalBytes)}`
}

export function timeLeft({ state, totalBytes, downloadedBytes, speedBytesPerSecond }) {
  if (state !== 'Downloading' || !(speedBytesPerSecond > 0) || downloadedBytes == null || !(totalBytes > downloadedBytes)) return ''
  const seconds = (totalBytes - downloadedBytes) / speedBytesPerSecond
  return seconds < 60 ? `~${Math.max(1, Math.round(seconds))}s left` : `~${Math.round(seconds / 60)}m left`
}

export function playbackTime(seconds) {
  const minutes = Math.floor(seconds / 60)
  const pad = n => String(n).padStart(2, '0')
  return (minutes >= 60 ? Math.floor(minutes / 60) + ':' + pad(minutes % 60) : minutes) + ':' + pad(seconds % 60)
}
