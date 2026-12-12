import { useCallback, useEffect, useRef, useState } from 'react'
import { listDownloads } from './api.js'
import { percent, size, speed } from './units.js'
import RowActions from './RowActions.jsx'
import Settings from './Settings.jsx'
import Connections from './Connections.jsx'
import BufferBar from './BufferBar.jsx'

const POLL_MS = 1000

/** The Download List, newest first (the API already orders it), polled about once a second. */
export default function DownloadList() {
  const [downloads, setDownloads] = useState(null)
  const [error, setError] = useState(null)
  const [settings, setSettings] = useState(null)
  const timer = useRef(null)
  const alive = useRef(false)

  // setTimeout after each response (not setInterval) so requests never overlap.
  const poll = useCallback(async () => {
    clearTimeout(timer.current)
    try {
      setDownloads(await listDownloads())
      setError(null)
    } catch (e) {
      setError(e.status === 401
        ? 'The App rejected the token. Reload the page from the App (http://127.0.0.1:<port>/).'
        : 'Cannot reach the App. Is it running?')
    }
    clearTimeout(timer.current) // an onChanged() poll may have raced this one
    if (alive.current) timer.current = setTimeout(poll, POLL_MS)
  }, [])

  useEffect(() => {
    alive.current = true
    poll()
    return () => { alive.current = false; clearTimeout(timer.current) }
  }, [poll])

  return (
    <main>
      <h1>Download List</h1>
      <Settings onLoaded={setSettings} />
      {error && <p className="error">{error}</p>}
      {downloads === null && !error && <p>Loading…</p>}
      {downloads?.length === 0 && <p className="empty">No Downloads yet. Send a video from the Extension, or download a file in Chrome.</p>}
      {downloads?.length > 0 && (
        <table>
          <thead>
            <tr>
              <th>Title</th>
              <th>Format</th>
              <th>State</th>
              <th>Progress</th>
              <th>Speed</th>
              <th>Connections</th>
              <th>Size</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody>
            {downloads.map((d) => (
              <tr key={d.id}>
                <td className="title" title={d.kind === 'File' ? d.mediaUrl ?? d.pageUrl : d.pageUrl ?? d.mediaUrl}>
                  <span className="kind" title={d.kind === 'File' ? 'File' : 'Video'}>{d.kind === 'File' ? '📄' : '🎬'}</span>
                  {d.title || d.pageUrl || d.mediaUrl}
                </td>
                <td>{d.formatLabel || d.formatId}</td>
                <td>
                  <span className={`state state-${d.state.toLowerCase()}`}>{d.state}</span>
                  {d.state === 'Failed' && d.errorMessage && <div className="reason">{d.errorMessage}</div>}
                </td>
                <td className="progress">
                  <BufferBar download={d} />
                  <span>{percent(d.progressPercent)}</span>
                </td>
                <td>{speed(d.speedBytesPerSecond)}</td>
                <td><Connections download={d} settings={settings} onChanged={poll} /></td>
                <td>{size(d)}</td>
                <td><RowActions download={d} onChanged={poll} /></td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
    </main>
  )
}
