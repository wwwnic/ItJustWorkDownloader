// Actions on the Selection: Pause, Resume, Retry, Open folder and Delete (with "also delete their files") for every
// selected Download in one request (POST /downloads/bulk). Delete always asks first, with the number.

import { useState } from 'react'
import { api } from './api.js'
import { bulkFilter } from './listQuery.js'
import { bulkTarget, countFor, selectedCount } from './selection.js'

const ACTIONS = [
  { action: 'pause', label: 'Pause', states: ['Downloading', 'Waiting'], done: 'Paused' },
  { action: 'resume', label: 'Resume', states: ['Paused'], done: 'Resumed' },
  { action: 'retry', label: 'Retry', states: ['Failed'], done: 'Retried' },
  { action: 'open-folder', label: 'Open folder', states: ['Done'], done: 'Opened' },
]

const plural = (n, word) => `${n} ${word}${n === 1 ? '' : 's'}`

export default function SelectionBar({ selection, total, rows, filter, onCleared, onChanged }) {
  const [busy, setBusy] = useState(false)
  const [note, setNote] = useState(null)
  const [error, setError] = useState(null)
  const [asking, setAsking] = useState(false)
  const [alsoFiles, setAlsoFiles] = useState(false)

  const count = selectedCount(selection, total)
  if (count === 0 && !note && !error) return null

  async function run(action, extra = {}) {
    setBusy(true)
    setError(null)
    setNote(null)
    try {
      // expect: the number the person saw; with "all results" the App refuses if the matches changed meanwhile.
      const body = { action, ...bulkTarget(selection, bulkFilter(filter)), expect: count, ...extra }
      let result
      try {
        result = await api('/downloads/bulk', { method: 'POST', body })
      } catch (e) {
        // More than a few folders: the App asks first.
        if (e.code === 'confirm' && action === 'open-folder' && window.confirm(`${e.message}. Open them all?`))
          result = await api('/downloads/bulk', { method: 'POST', body: { ...body, confirm: true } })
        else if (e.code === 'confirm') return null
        else {
          if (e.code === 'changed') onChanged() // show the list as it is now
          throw e
        }
      }
      return result
    } catch (e) {
      setError(e.message)
      return null
    } finally {
      setBusy(false)
    }
  }

  async function act({ action, done }) {
    const result = await run(action)
    if (!result) return
    const n = action === 'open-folder' ? result.foldersOpened : result.done
    const what = action === 'open-folder' ? plural(n, 'folder') : plural(n, 'Download')
    setNote(`${done} ${what}` + (result.skipped ? `, ${result.skipped} left as they were` : '') + '.')
    onChanged()
  }

  async function remove() {
    setAsking(false)
    const result = await run('delete', { deleteFile: alsoFiles })
    setAlsoFiles(false)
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
          {ACTIONS.map((a) => {
            const n = countFor(selection, rows, a.states)
            if (n === 0) return null
            return (
              <button key={a.action} type="button" disabled={busy} onClick={() => act(a)}>
                {a.label}{n != null ? ` (${n})` : ''}
              </button>
            )
          })}
          <button type="button" className="danger" disabled={busy} onClick={() => setAsking(true)}>Delete ({count})</button>
          <button type="button" className="link" disabled={busy} onClick={() => { setNote(null); setError(null); onCleared() }}>Clear selection</button>
        </>
      )}
      {note && <div className="muted note">{note} <button type="button" className="link" onClick={() => setNote(null)}>OK</button></div>}
      {error && <div className="reason">{error}</div>}
      {asking && (
        <div className="dialog-backdrop" onClick={() => setAsking(false)}>
          <div className="dialog" role="dialog" aria-modal="true" aria-labelledby="delete-title" onClick={(e) => e.stopPropagation()}
            onKeyDown={(e) => { if (e.key === 'Escape') setAsking(false) }}>
            <p id="delete-title"><strong>Delete {plural(count, 'Download')} from the list?</strong></p>
            <p className="muted">They stay remembered as downloaded.</p>
            <label className="also-file">
              <input type="checkbox" checked={alsoFiles} onChange={(e) => setAlsoFiles(e.target.checked)} />
              also delete their files
            </label>
            <div className="dialog-buttons">
              <button type="button" className="danger" autoFocus onClick={remove}>Delete</button>
              <button type="button" onClick={() => setAsking(false)}>Cancel</button>
            </div>
          </div>
        </div>
      )}
    </div>
  )
}
