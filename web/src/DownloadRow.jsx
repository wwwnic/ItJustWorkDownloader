import { memo } from 'react'
import { percent, size, sourceDomain, speed, timeLeft } from './units.js'
import RowActions from './RowActions.jsx'
import BufferBar from './BufferBar.jsx'

function Transfer({ download: d }) {
  const active = d.state === 'Downloading'
  const progress = active || d.state === 'Paused' || (d.state !== 'Done' && d.buffered?.length > 0)
  const showRate = active && d.speedBytesPerSecond != null
  return (
    <td className={active || d.state === 'Paused' ? 'transfer with-progress' : 'transfer'}>
      <div className="transfer-info">
        <div className="transfer-state">
          <span className={`state state-${d.state.toLowerCase()}`}>{d.state}</span>
          {progress && d.progressPercent != null && <span className="transfer-percent">{percent(d.progressPercent)}</span>}
        </div>
        {progress && <BufferBar download={d} />}
        {showRate && (
          <div className="transfer-rate muted">{[speed(d.speedBytesPerSecond), timeLeft(d)].filter(Boolean).join(' · ')}</div>
        )}
      </div>
      {d.state === 'Waiting' && <>
        {d.heldSite && <div>Site paused</div>}
        {d.waitReason && <div className="muted">{d.waitReason}</div>}
        {d.retryAt && <div className="muted">Next attempt after {new Date(d.retryAt).toLocaleTimeString()}</div>}
      </>}
      {d.state === 'Failed' && d.errorMessage && <div className="reason" title={d.errorMessage}>{d.errorMessage}</div>}
    </td>
  )
}

function DownloadRow({ download: d, settings, selected, onSelect, onChanged, onCollections }) {
  const name = d.title || d.pageUrl || d.mediaUrl
  const format = d.formatLabel || d.formatId
  const connectionLabel = d.kind === 'File' && /^\d+ connections?$/.test(format)
  const domain = sourceDomain(d)
  const metadata = [!connectionLabel && format, size(d)].filter(Boolean).join(' · ')
  const pageUrl = d.kind === 'File' ? null : d.watchPageUrl || d.pageUrl
  const className = selected ? 'selected' : undefined
  return (
    <tr className={className} data-id={d.id}>
      <td className="pick">
        <input type="checkbox" checked={selected} aria-label={`Select ${name}`}
          onChange={() => {}} onClick={(e) => onSelect(d.id, e.shiftKey)} />
      </td>
      <td className="title">
        <div className="filename" title={name}>
          <span className="kind" title={(pageUrl || d.mediaUrl || d.pageUrl)?.split(/[?#]/)[0]} aria-label={d.kind === 'File' ? 'File' : 'Video'}>{d.kind === 'File' ? '📄' : '🎬'}</span>
          {name}
        </div>
        {(domain || metadata) && <div className="metadata muted">
          {domain && <span className="source-domain" title={domain}>{domain}</span>}
          {domain && metadata && <span aria-hidden="true">·</span>}
          {metadata && <span>{metadata}</span>}
        </div>}
      </td>
      <Transfer download={d} />
      <td className="actions"><RowActions download={d} name={name} pageUrl={pageUrl} onChanged={onChanged}
        onCollections={onCollections} settings={settings} /></td>
    </tr>
  )
}

export default memo(DownloadRow)
