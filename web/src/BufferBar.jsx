// The row's progress as a video player's buffer: each part on disk is filled, gaps stay empty.
// Without parts (e.g. yt-dlp downloads) it shows the plain percent from the start.

export default function BufferBar({ download }) {
  const ranges = download.buffered?.length
    ? download.buffered
    : download.progressPercent != null ? [[0, download.progressPercent / 100]] : []
  return (
    <div className="buffer" aria-label="Download progress" role="progressbar" aria-valuemin={0} aria-valuemax={100}
      aria-valuenow={download.progressPercent ?? undefined}>
      {ranges.map(([from, to], i) => (
        <span key={i} style={{ left: `${from * 100}%`, width: `${Math.max(0.5, (to - from) * 100)}%` }} />
      ))}
    </div>
  )
}
