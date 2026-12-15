// A Download's connections: "Auto" follows the Settings, or its own number (1 to 16). A running Download changes at once.

import { useState } from 'react'
import { api } from './api.js'

export default function Connections({ download, settings, onChanged }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)
  if (download.state === 'Done') return <span className="muted">—</span>

  if (download.usesContinuousTransfer) return <span title="AllDebrid uses one continuous transfer per file">1 (AllDebrid)</span>

  const auto = settings ? (download.kind === 'File' ? settings.fileConnections : settings.streamConnections) : null
  const max = settings?.maxConnections ?? 16

  async function change(value) {
    setBusy(true)
    setError(null)
    try {
      await api(`/downloads/${download.id}/connections`, { method: 'POST', body: { connections: value === '' ? null : Number(value) } })
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
      onChanged()
    }
  }

  return (
    <div className="connections">
      <select value={download.connectionsOverride ?? ''} disabled={busy} onChange={(e) => change(e.target.value)} title="Connections for this Download">
        <option value="">Auto{auto != null ? ` (${auto})` : ''}</option>
        {Array.from({ length: max }, (_, i) => i + 1).map((n) => <option key={n} value={n}>{n}</option>)}
      </select>
      {download.connections != null && <span className="muted"> {download.connections} active</span>}
      {error && <div className="reason">{error}</div>}
    </div>
  )
}
