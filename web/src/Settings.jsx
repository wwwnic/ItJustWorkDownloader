// Settings section: connections for plain files and for streams, and where VLC is (for Play).
// Saved by the App in its settings file; running Downloads use new numbers at once.

import { useEffect, useState } from 'react'
import { api } from './api.js'

export default function Settings({ onLoaded }) {
  const [open, setOpen] = useState(false)
  const [saved, setSaved] = useState(null)
  const [draft, setDraft] = useState(null)
  const [message, setMessage] = useState(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api('/settings').then((s) => { setSaved(s); setDraft(s); onLoaded?.(s) }).catch(() => {})
  }, [onLoaded])

  if (!draft) return null
  const range = Array.from({ length: draft.maxConnections - draft.minConnections + 1 }, (_, i) => draft.minConnections + i)
  const changed = saved && (draft.fileConnections !== saved.fileConnections
    || draft.streamConnections !== saved.streamConnections || draft.vlcPath !== saved.vlcPath)

  async function save(e) {
    e.preventDefault()
    setBusy(true)
    setMessage(null)
    try {
      const s = await api('/settings', {
        method: 'PUT',
        body: { fileConnections: draft.fileConnections, streamConnections: draft.streamConnections, vlcPath: draft.vlcPath },
      })
      setSaved(s)
      setDraft(s)
      onLoaded?.(s)
      setMessage('Saved.')
    } catch (err) {
      setMessage(err.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="settings">
      <button type="button" className="link" onClick={() => setOpen(!open)}>{open ? '▾' : '▸'} Settings</button>
      {open && (
        <form onSubmit={save}>
          <label>
            Connections per file
            <select value={draft.fileConnections} onChange={(e) => setDraft({ ...draft, fileConnections: Number(e.target.value) })}>
              {range.map((n) => <option key={n} value={n}>{n}</option>)}
            </select>
            <small>Files and videos that are one file. Pieces are fetched in order, so you can watch while it downloads.</small>
          </label>
          <label>
            Connections per stream
            <select value={draft.streamConnections} onChange={(e) => setDraft({ ...draft, streamConnections: Number(e.target.value) })}>
              {range.map((n) => <option key={n} value={n}>{n}</option>)}
            </select>
            <small>Videos sent in many small pieces (HLS, DASH). Some sites slow down or refuse many connections.</small>
          </label>
          <label>
            VLC
            <input type="text" value={draft.vlcPath} placeholder="Found automatically" onChange={(e) => setDraft({ ...draft, vlcPath: e.target.value })} />
            <small>Leave empty to look in the usual places, or give the full path to vlc.exe.</small>
          </label>
          <div>
            <button type="submit" disabled={busy || !changed}>Save</button>
            {message && <span className="saved">{message}</span>}
          </div>
        </form>
      )}
    </section>
  )
}
