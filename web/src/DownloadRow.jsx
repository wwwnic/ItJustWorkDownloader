import { memo } from 'react'
import { playbackTime, percent, size, sourceDomain, speed, timeLeft } from './units.js'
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

function DownloadRow({ download: d, settings, selected, onSelect, onMarked, onChanged, onCollections }) {
  const name = d.title || d.pageUrl || d.mediaUrl
  const format = d.formatLabel || d.formatId
  const connectionLabel = d.kind === 'File' && /^\d+ connections?$/.test(format)
  const domain = sourceDomain(d)
  const metadata = [!connectionLabel && format, size(d)].filter(Boolean).join(' · ')
  const pageUrl = d.kind === 'File' ? null : d.watchPageUrl || d.pageUrl
  const fileName = d.fileName && d.fileName !== name && d.fileName.replace(/\.[^.]+$/, '') !== name ? d.fileName : null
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
        {fileName && <div className="filename muted" title={d.filePath}>{fileName}</div>}
        {d.state === 'Done' && d.fileAvailable === false && <div className="reason">File missing</div>}
        {d.resumeSeconds > 0 && <div className="playback-progress">
          <span>In progress · {playbackTime(d.resumeSeconds)}{d.playbackLength > 0 && ' / ' + playbackTime(d.playbackLength)}</span>
          {d.playbackLength > 0 && <progress aria-label="Playback position" max={d.playbackLength} value={d.resumeSeconds} />}
        </div>}
        {(d.watchedAt || domain || metadata) && <div className="metadata muted">
          {d.watchedAt && <span className="watched" title={'Marked as watched ' + new Date(d.watchedAt).toLocaleString()}>
            <span aria-hidden="true">&#10003; </span>Watched
          </span>}
          {domain && <span className="source-domain" title={domain}>{domain}</span>}
          {domain && metadata && <span aria-hidden="true">·</span>}
          {metadata && <span>{metadata}</span>}
        </div>}
      </td>
      <Transfer download={d} />
      <td className="actions"><RowActions download={d} name={name} onMarked={onMarked} pageUrl={pageUrl} onChanged={onChanged}
        onCollections={onCollections} settings={settings} /></td>
    </tr>
  )
}

export default memo(DownloadRow)
