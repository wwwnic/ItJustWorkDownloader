// Per-row actions for one Download. Rendered in the "Actions" column of the Download List.
//
// Slot for later tickets (add buttons here; call api() from ./api.js, then onChanged()):
//   07: Delete with "also delete file" checkbox (any state), Open folder (Done)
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
  Done: [],
}

export default function RowActions({ download, onChanged }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)

  async function run(action) {
    setBusy(true)
    setError(null)
    try {
      await api(`/downloads/${download.id}/${action}`, { method: 'POST' })
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
      onChanged()
    }
  }

  return (
    <div className="row-actions">
      {(ACTIONS[download.state] ?? []).map(([action, label]) => (
        <button key={action} type="button" disabled={busy} onClick={() => run(action)}>{label}</button>
      ))}
      {error && <div className="reason">{error}</div>}
    </div>
  )
}
