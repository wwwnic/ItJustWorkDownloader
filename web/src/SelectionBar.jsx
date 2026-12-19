// Actions on the Selection: Pause, Resume, Retry, Open folder and Delete (with "also delete their files") for every
// selected Download in one request (POST /downloads/bulk). Delete always asks first, with the number.

import { dialogDismiss } from './dialogDismiss.js'
import { useLayoutEffect, useRef, useState } from 'react'
import { api } from './api.js'
import Dropdown from './Dropdown.jsx'
import { bulkFilter, statesFor } from './listQuery.js'
import { countFor, selectedCount, selectionTarget, staleTarget } from './selection.js'

const ACTIONS = [
  { action: 'pause', label: 'Pause', states: ['Downloading', 'Waiting'], done: 'Paused' },
  { action: 'resume', label: 'Resume', states: ['Paused'], done: 'Resumed' },
  { action: 'retry', label: 'Retry', states: ['Failed'], done: 'Retried' },
  { action: 'open-folder', label: 'Open folder', states: ['Done'], done: 'Opened' },
]

const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`

function DeleteDialog({ target, stale, cancel, remove }) {
  const dialog = useRef(null)
  const [alsoFiles, setAlsoFiles] = useState(false)
  useLayoutEffect(() => {
    const el = dialog.current
    el.showModal()
    return () => el.close()
  }, [])

  return (
    <dialog {...dialogDismiss} ref={dialog} className="url-dialog dialog" aria-labelledby="delete-title" onCancel={cancel}>
      <div>
        <p id="delete-title"><strong>Delete {plural(target.expect, 'Download')} from the list?</strong></p>
        <p className="muted">This removes them from All downloads and every collection.</p>
        {stale ? <p role="alert">The selection changed. Review it before deleting.</p> :
          <label className="also-file">
            <input type="checkbox" checked={alsoFiles} onChange={e => setAlsoFiles(e.target.checked)} />
            also delete their files
          </label>}
        <div className="dialog-buttons">
          <button type="button" autoFocus onClick={cancel}>{stale ? 'Review selection' : 'Cancel'}</button>
          {!stale && <button type="button" className="danger" onClick={() => remove(alsoFiles)}>Delete</button>}
        </div>
      </div>
    </dialog>
  )
}

export default function SelectionBar({ version, selection, total, rows, filter, onCleared, onChanged, source, onFile, counts, onSelectAll }) {
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState(null)
  const [error, setError] = useState(null)
  const [pending, setPending] = useState(null)

  const count = selectedCount(selection, total)
  if (count === 0 && !note && !error && !pending) return null

  const states = statesFor(filter.state)
  const applicable = ACTIONS.map(action => ({
    ...action, n: countFor(selection, rows, action.states, counts, states),
  })).filter(a => a.n !== 0).sort((a, b) => b.n - a.n)

  function actionButton(a) {
    return <button key={a.action} type="button" disabled={busy} onClick={() => act(a)}>
      {a.label}{a.n != null && a.n !== count ? ' (' + a.n + ')' : ''}
    </button>
  }

  async function run(body) {
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      let result
      try {
        result = await api('/downloads/bulk', { method: 'POST', body })
      } catch (e) {
        // More than a few folders: the App asks first.
        if (e.code === 'confirm' && body.action === 'open-folder' && window.confirm(`${e.message}. Open them all?`))
          result = await api('/downloads/bulk', { method: 'POST', body: { ...body, confirm: true } })
        else if (e.code === 'confirm') return null
        else throw e
      }
      return result
    } catch (e) {
      if (e.code === 'changed') onChanged()
      setError(e.message)
      return null
    } finally {
      setBusy(false)
    }
  }

  async function act({ action, done }) {
    const result = await run({ action, ...selectionTarget(selection, bulkFilter(filter), total, version) })
    if (!result) return
    const n = action === 'open-folder' ? result.foldersOpened : result.done
    const what = action === 'open-folder' ? plural(n, 'folder') : plural(n, 'Download')
    setNote(`${done} ${what}` + (result.skipped ? `, ${result.skipped} left as they were` : '') + '.')
    onChanged()
  }

  async function remove(alsoFiles) {
    if (staleTarget(pending, selection, total, version)) return
    setPending(null)
    const result = await run({ action: 'delete', ...pending, deleteFile: alsoFiles })
    if (!result) return
    const left = result.filesNotDeleted ?? []
    setNote(`Deleted ${plural(result.done, 'Download')} from the list.`
      + (left.length ? ` These files could not be deleted (in use?): ${left.map((f) => f.title).join(', ')}` : ''))
    onCleared()
    onChanged()
  }

  return (
    <div className="selection-bar" role="region" aria-label="Selection">
      {count > 0 && (
        <>
          <strong>{count} selected</strong>
          {applicable.length > 0 && actionButton(applicable[0])}
          <Dropdown label="Collections ▾" disabled={busy}>
            <button type="button" onClick={() => onFile('add-to')}>Add to collection</button>
            {source && <>
              <button type="button" onClick={() => onFile('move-to')}>Move to…</button>
              <button type="button" onClick={() => onFile('remove-from')}>Remove from collection</button>
            </>}
          </Dropdown>
          <Dropdown label="⋯" title="More selection actions" disabled={busy}>
            {count < total && <button type="button" onClick={onSelectAll}>Select all {total} results</button>}
            {applicable.slice(1).map(actionButton)}
            <button type="button" className="delete-action" onClick={() => setPending(selectionTarget(selection, bulkFilter(filter), total, version))}>Delete downloads ({count})</button>
          </Dropdown>
          <button type="button" className="link" disabled={busy} onClick={() => { setNote(null); setError(null); onCleared() }}>Cancel</button>
        </>
      )}
      {note && <div className="muted note">{note} <button type="button" className="link" onClick={() => setNote(null)}>OK</button></div>}
      {error && <div className="reason">{error}</div>}
      {pending && <DeleteDialog target={pending} stale={staleTarget(pending, selection, total, version)}
        cancel={() => setPending(null)} remove={remove} />}
    </div>
  )
}
