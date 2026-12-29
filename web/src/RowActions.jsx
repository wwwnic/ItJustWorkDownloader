import { playbackTime } from './units.js'
import { dialogDismiss } from './dialogDismiss.js'
import { useLayoutEffect, useRef, useState } from 'react'
import Connections from './Connections.jsx'
import { api } from './api.js'
import { menuPermissions, popupAvailable } from './rowRefresh.js'

const LABELS = {
  pause: 'Pause',
  resume: 'Resume',
  retry: 'Retry',
  force: 'Download anyway',
  'open-folder': 'Open folder',
}
const PREFERRED = { Downloading: 'pause', Waiting: 'pause', Paused: 'resume', Failed: 'retry', Done: 'open-folder' }

function DeleteDialog({ name, cancel, remove }) {
  const dialog = useRef(null)
  const [alsoFile, setAlsoFile] = useState(false)
  useLayoutEffect(() => {
    const node = dialog.current
    node.showModal()
    return () => node.close()
  }, [])
  return (
    <dialog {...dialogDismiss} ref={dialog} className="url-dialog" aria-labelledby="delete-title" onCancel={cancel}>
      <h2 id="delete-title">Delete download</h2>
      <p>Remove “{name}” from All downloads and every Collection?</p>
      <label><input type="checkbox" checked={alsoFile} onChange={e => setAlsoFile(e.target.checked)} /> Also delete file</label>
      <div className="url-buttons">
        <button onClick={cancel}>Cancel</button>
        <button className="danger" onClick={() => remove(alsoFile)}>{alsoFile ? 'Remove and delete file' : 'Remove from list'}</button>
      </div>
    </dialog>
  )
}

function RenameDialog({ download, cancel, rename }) {
  const dialog = useRef(null)
  const input = useRef(null)
  const fileName = download.fileName
  const dot = fileName.lastIndexOf('.')
  const extension = dot > 0 ? fileName.slice(dot) : ''
  const [name, setName] = useState(dot > 0 ? fileName.slice(0, dot) : fileName)
  const [error, setError] = useState(null)
  const [saving, setSaving] = useState(false)

  useLayoutEffect(() => {
    const node = dialog.current
    node.showModal()
    input.current.select()
    return () => node.close()
  }, [])

  async function submit(event) {
    event.preventDefault()
    setSaving(true)
    setError(null)
    try {
      await rename(name)
    } catch (e) {
      setError(e.message)
      setSaving(false)
    }
  }

  return (
    <dialog {...dialogDismiss} ref={dialog} className="url-dialog" aria-labelledby="rename-title" onCancel={e => {
      e.preventDefault()
      if (!saving) cancel()
    }}>
      <form onSubmit={submit}>
        <h2 id="rename-title">Rename file</h2>
        <label htmlFor="rename-name">File name</label>
        <div className="rename-name">
          <input id="rename-name" ref={input} value={name} onChange={e => setName(e.target.value)}
            disabled={saving} required aria-describedby={extension ? 'rename-extension' : undefined} />
          {extension && <span id="rename-extension">{extension}</span>}
        </div>
        {error && <div className="reason" role="alert">{error}</div>}
        <div className="url-buttons">
          <button type="button" disabled={saving} onClick={cancel}>Cancel</button>
          <button type="submit" disabled={saving || !name.trim()}>Rename</button>
        </div>
      </form>
    </dialog>
  )
}

export default function RowActions({ download, name, pageUrl, onMarked, onChanged, onCollections, settings }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)
  const [note, setNote] = useState(null)
  const [undoStamp, setUndoStamp] = useState(null)
  const [popup, setPopup] = useState(null)
  const trigger = useRef(null)
  const menu = useRef(null)
  const actions = download.actions ?? []
  const preferred = PREFERRED[download.state]
  const available = popupAvailable(popup, download, pageUrl)
  const open = available && popup.type === 'menu'

  function dismiss() {
    setPopup(null)
    trigger.current?.focus()
  }

  // Dismissing during click capture can unmount a button before its own click runs.
  function command(action) {
    return () => {
      dismiss()
      action()
    }
  }

  useLayoutEffect(() => {
    if (!popup) return
    if (!available) return dismiss()
    if (!open) return
    const element = menu.current
    const bounds = element.getBoundingClientRect()
    if (bounds.bottom > window.innerHeight && bounds.top > window.innerHeight / 2)
      element.classList.add('above')
    element.querySelector('button').focus()
    function outside(event) {
      if (!element.contains(event.target) && event.target !== trigger.current) setPopup(null)
    }
    document.addEventListener('pointerdown', outside)
    document.addEventListener('focusin', outside)
    return () => {
      document.removeEventListener('pointerdown', outside)
      document.removeEventListener('focusin', outside)
    }
  }, [open, popup, available])

  async function call(path, method, body) {
    setBusy(true)
    setError(null)
    setNote(null)
    setUndoStamp(null)
    try {
      return await api(path, { method, body })
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
      onChanged()
    }
  }

  const resume = download.resumeSeconds > 0 && settings?.trackPlayback !== false
  const start = Math.max(0, download.resumeSeconds - (settings?.resumeRewindSeconds ?? 0))
  const playLabel = resume ? 'Resume at ' + playbackTime(start) : 'Play in VLC'

  async function run(action, restart = false) {
    const result = await call(`/downloads/${download.id}/${action}${restart ? '?restart=true' : ''}`, 'POST')
    if (action === 'play' && result) {
      if (result.markedWatchedAt && onMarked) onMarked(download.id, name, result.markedWatchedAt)
      else if (result.markedWatchedAt) setUndoStamp(result.markedWatchedAt)
      else setNote('Opening in VLC…')
    }
  }

  function markWatched(watched, expected) {
    const query = new URLSearchParams({ watched })
    if (expected) query.set('expected', expected)
    return call(`/downloads/${download.id}/watched?${query}`, 'PUT')
  }

  function copyPlayerLink() {
    const url = new URL(download.playUrl, window.location.origin)
    url.hostname = '127.0.0.1'
    return copyLink(url.href, 'Player link copied. Paste it into VLC or another player.')
  }

  async function copyLink(link, message) {
    setError(null)
    try {
      await navigator.clipboard.writeText(link)
      setNote(message)
    } catch {
      setNote(<label>Copy manually <input readOnly value={link} onFocus={(event) => event.target.select()} /></label>)
    }
  }

  async function remove(alsoFile) {
    const query = new URLSearchParams({ deleteFile: alsoFile })
    if (alsoFile) query.set('expectedPath', popup.filePath ?? '')
    dismiss()
    const result = await call(`/downloads/${download.id}?${query}`, 'DELETE')
    if (alsoFile && result && !result.fileDeleted)
      window.alert(`"${name}" was removed from the list, but its file could not be deleted (in use?).`)
  }

  async function renameFile(newName) {
    setError(null)
    setNote(null)
    try {
      await api(`/downloads/${download.id}/rename-file`, {
        method: 'POST', body: { name: newName, expectedPath: download.filePath },
      })
      dismiss()
    } finally {
      onChanged()
    }
  }

  function locateFile() {
    return call(`/downloads/${download.id}/locate-file`, 'POST', { expectedPath: download.filePath })
  }

  return <>
    <div className="row-actions" onKeyDown={e => { if (open && e.key === 'Escape') dismiss() }}>
      {actions.includes(preferred) && <button key={preferred} aria-disabled={busy} onClick={() => !busy && run(preferred)}
        title={preferred === 'open-folder' ? LABELS[preferred] : undefined} aria-label={LABELS[preferred]}>
        {preferred === 'open-folder' ? <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinejoin="round" aria-hidden="true">
          <path d="M3 19V5a1 1 0 0 1 1-1h6l2 3h8a1 1 0 0 1 1 1v3M3 19h16l3-8H6z" />
        </svg> : LABELS[preferred]}
      </button>}
      {actions.includes('play') && <button aria-disabled={busy} onClick={() => !busy && run('play')} title={playLabel} aria-label={playLabel}>
        <svg width="18" height="18" viewBox="0 0 24 24" fill="currentColor" aria-hidden="true">
          <path d="M6 4a1 1 0 0 1 1.5-.86l14 8a1 1 0 0 1 0 1.72l-14 8A1 1 0 0 1 6 20Z" />
        </svg>
        {resume && ' Resume'}
      </button>}
      <div className="row-more">
        <button ref={trigger} aria-label="More actions" title="More actions" aria-expanded={open} aria-disabled={busy}
          onClick={() => !busy && setPopup(open ? null : { type: 'menu', id: download.id, permissions: menuPermissions(download, pageUrl) })}>⋯</button>
        {open && <div className="row-menu" ref={menu} role="group" aria-label="More actions">
          <button onClick={command(() => onCollections(download))}>Collections…</button>
          {actions.includes('play') && (resume || download.watchedAt) &&
            <button onClick={command(() => run('play', true))}>Start over</button>}
          {download.resumeSeconds > 0 &&
            <button onClick={command(() => markWatched(false))}>Reset progress</button>}
          {(download.watchedAt || actions.includes('play')) &&
            <button onClick={command(() => markWatched(!download.watchedAt))}>
              {download.watchedAt ? 'Mark as unwatched' : 'Mark as watched'}
            </button>}
          {pageUrl && <button title={pageUrl.split(/[?#]/)[0]} onClick={command(() => copyLink(pageUrl, 'Page URL copied.'))}>Copy page URL</button>}
          {download.playUrl && <button onClick={command(copyPlayerLink)}>Copy player link</button>}
          {actions.includes('locate-file') && <button onClick={command(locateFile)}>Locate file…</button>}
          {actions.includes('rename-file') && <button onClick={command(() => setPopup({
              type: 'rename', id: download.id, filePath: download.filePath,
            }))}>Rename file…</button>}
          {actions.filter(a => a !== preferred && a in LABELS).map(action =>
            <button key={action} onClick={command(() => run(action))}>{LABELS[action]}</button>)}
          {download.state !== 'Done' && <div className="connection-control">
            Connections <Connections download={download} settings={settings} onChanged={onChanged} />
          </div>}
          {actions.includes('delete') && <button className="delete-action" onClick={command(() => setPopup({
            type: 'delete', id: download.id, filePath: download.filePath,
          }))}>Delete download</button>}
        </div>}
      </div>
    </div>
    {available && popup.type === 'delete' && <DeleteDialog name={name} cancel={dismiss} remove={remove} />}
    {available && popup.type === 'rename' && <RenameDialog download={download} cancel={dismiss} rename={renameFile} />}
    {undoStamp && undoStamp === download.watchedAt && <div className="muted" role="status">
      Marked as watched. <button className="link" disabled={busy} onClick={() => markWatched(false, undoStamp)}>Undo</button>
    </div>}
    {note && <div className="muted" role="status">{note}</div>}
    {error && <div className="reason" role="alert">{error}</div>}
  </>
}
