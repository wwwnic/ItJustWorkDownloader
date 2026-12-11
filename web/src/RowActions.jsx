// Per-row actions for one Download. Rendered in the "Actions" column of the Download List.
// Pause / resume / retry (state machine), open folder (Done), delete with "also delete file" (any state).
//
// `onChanged` re-polls the list right away so the row updates without waiting a second.

import { useState } from 'react'
import { api } from './api.js'

/** State machine actions offered per state (see the spec). */
const ACTIONS = {
  Downloading: [['pause', 'Pause']],
  Waiting: [['pause', 'Pause']],
  Paused: [['resume', 'Resume']],
  Failed: [['retry', 'Retry']],
  Done: [['open-folder', 'Open folder']],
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

  const run = (action) => call(`/downloads/${download.id}/${action}`, 'POST')

  async function remove() {
    const result = await call(`/downloads/${download.id}?deleteFile=${alsoFile}`, 'DELETE')
    // The row is gone from the list, so tell the user here if the file stayed (e.g. still locked).
    if (alsoFile && result && !result.fileDeleted)
      window.alert(`"${download.title}" was removed from the list, but its file could not be deleted (in use?).`)
  }

  return (
    <div className="row-actions">
      {(ACTIONS[download.state] ?? []).map(([action, label]) => (
        <button key={action} type="button" disabled={busy} onClick={() => run(action)}>{label}</button>
      ))}
      <button type="button" disabled={busy} onClick={remove}>Delete</button>
      <label className="also-file">
        <input type="checkbox" checked={alsoFile} disabled={busy} onChange={(e) => setAlsoFile(e.target.checked)} />
        also delete file
      </label>
      {error && <div className="reason">{error}</div>}
    </div>
  )
}
