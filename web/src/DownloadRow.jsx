// One Download in the list (a table row; a card on narrow screens). Memoised: the every-second update keeps the
// same object for rows that didn't change (listQuery.keepUnchanged), so only running rows redraw.

import { memo } from 'react'
import { percent, size, speed } from './units.js'
import RowActions from './RowActions.jsx'
import Connections from './Connections.jsx'
import BufferBar from './BufferBar.jsx'

function DownloadRow({ download: d, settings, selected, onSelect, onChanged }) {
  const name = d.title || d.pageUrl || d.mediaUrl
  const format = d.formatLabel || d.formatId
  const count = d.kind === 'File' && /^(\d+) connections?$/.exec(format)
  const pageUrl = d.kind === 'File' ? null : d.watchPageUrl || d.pageUrl
  return (
    <tr className={selected ? 'selected' : undefined} data-id={d.id}>
      <td className="pick">
        <input type="checkbox" checked={selected} aria-label={`Select ${d.title}`}
          onChange={() => {}} onClick={(e) => onSelect(d.id, e.shiftKey)} />
      </td>
      <td className="title" title={name}>
        <span className="kind" title={(pageUrl || d.mediaUrl || d.pageUrl)?.split(/[?#]/)[0]} aria-label={d.kind === 'File' ? 'File' : 'Video'}>{d.kind === 'File' ? '📄' : '🎬'}</span>
        {name}
      </td>
      <td data-label="Format">
        {count ? <span className="connection-count" title={format} aria-label={format}>{count[1]} conn.</span> : format}
      </td>
      <td className="state-cell">
        <span className={`state state-${d.state.toLowerCase()}`}>{d.heldSite ? 'Site paused' : d.waitReason || d.state}</span>
        {d.heldSite && <div className="muted">{d.waitReason}</div>}
        {d.retryAt && <div className="muted">Next attempt after {new Date(d.retryAt).toLocaleTimeString()}</div>}
        {d.state === 'Failed' && d.errorMessage && <div className="reason">{d.errorMessage}</div>}
      </td>
      <td className="progress">
        <BufferBar download={d} />
        <span>{percent(d.progressPercent)}</span>
      </td>
      <td data-label="Speed">{speed(d.speedBytesPerSecond)}</td>
      <td data-label="Connections"><Connections download={d} settings={settings} onChanged={onChanged} /></td>
      <td data-label="Size">{size(d)}</td>
      <td className="actions"><RowActions download={d} pageUrl={pageUrl} onChanged={onChanged} /></td>
    </tr>
  )
}

export default memo(DownloadRow)
