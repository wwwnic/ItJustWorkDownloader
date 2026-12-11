// Per-row actions for one Download. Rendered in the "Actions" column of the Download List.
// The App says which actions a Download allows (`download.actions`, e.g. ["pause", "delete"]):
// pause / resume / retry / open folder as buttons, delete with an "also delete file" checkbox.
//
// `onChanged` re-polls the list right away so the row updates without waiting a second.

import { useState } from 'react'
import { api } from './api.js'

/** Button label per action (POST /downloads/{id}/{action}). Delete is rendered on its own. */
const LABELS = {
  pause: 'Pause',
  resume: 'Resume',
  retry: 'Retry',
  'open-folder': 'Open folder',
}

export default function RowActions({ download, onChanged }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)
  const [alsoFile, setAlsoFile] = useState(false)

  async function call(path, method) {
    setBusy(true)
    setError(null)
    try {
      return await api(path, { method })
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
      onChanged()
    }
  }

  const actions = download.actions ?? []
  const run = (action) => call(`/downloads/${download.id}/${action}`, 'POST')

  async function remove() {
    const result = await call(`/downloads/${download.id}?deleteFile=${alsoFile}`, 'DELETE')
    // The row is gone from the list, so tell the user here if the file stayed (e.g. still locked).
    if (alsoFile && result && !result.fileDeleted)
      window.alert(`"${download.title}" was removed from the list, but its file could not be deleted (in use?).`)
  }

  return (
    <div className="row-actions">
      {actions.filter((a) => a in LABELS).map((action) => (
        <button key={action} type="button" disabled={busy} onClick={() => run(action)}>{LABELS[action]}</button>
      ))}
      {actions.includes('delete') && (
        <>
          <button type="button" disabled={busy} onClick={remove}>Delete</button>
          <label className="also-file">
            <input type="checkbox" checked={alsoFile} disabled={busy} onChange={(e) => setAlsoFile(e.target.checked)} />
            also delete file
          </label>
        </>
      )}
      {error && <div className="reason">{error}</div>}
    </div>
  )
}
