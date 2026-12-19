import { dialogDismiss } from './dialogDismiss.js'
import { useRef, useState } from 'react'
import { api } from './api.js'
import { changeMembership } from './Collections.jsx'

export default function AddUrls({ onChanged, source, library, pick, fileExisting, disabled }) {
  const dialog = useRef(null)
  const [text, setText] = useState('')
  const [mode, setMode] = useState('auto')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [results, setResults] = useState(null)
  const [destination, setDestination] = useState(null)
  const selected = library.collections.find(c => c.id === destination?.id)
  const lines = text.split(/\r?\n/).map(line => line.trim())
  const count = lines.filter(Boolean).length
  const skipped = results?.filter(item => item.status !== 'added' && item.status !== 'filed') ?? []
  const filed = results?.filter(item => item.status === 'filed') ?? []

  async function submit(override) {
    setBusy(true)
    setError('')
    try {
      const urls = override ? [lines[override.line - 1]] : lines
      const items = await api('/downloads/batch', { method: 'POST', body: { urls, mode, force: !!override, collectionId: destination?.id } })
      setResults(override
        ? results.map(item => item === override ? { ...items[0], line: override.line } : item)
        : items)
      onChanged()
    } catch (e) {
      setError(e.status ? e.message : 'Lost contact with the app. Check the download list before trying again.')
    } finally {
      setBusy(false)
    }
  }

  async function addExisting(item) {
    setError('')
    function complete() {
      setResults(results.map(r => r === item ? { ...r, status: 'filed' } : r))
      onChanged()
    }

    // A duplicate may be filed separately, without changing where Download anyway goes.
    if (!selected) return fileExisting(item.id, complete)
    setBusy(true)
    try {
      await changeMembership('add-to', { ids: [item.id], expect: 1 }, { destinationId: selected.id })
      complete()
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
    }
  }

  function startSubmission(value = '') {
    setDestination(source ?? null)
    setResults(null)
    setError('')
    setText(value)
  }

  function open() {
    if (!busy && (!text || (results && !skipped.length))) startSubmission()
    dialog.current.showModal()
  }

  return (
    <>
      <button type="button" className="add-urls" disabled={disabled} onClick={open} title="Add URLs" aria-label={busy || error || skipped.length ? undefined : "Add URLs"}>
        {busy ? 'Adding URLs…' : error ? 'Add URLs (error)' : skipped.length ? `Add URLs (${skipped.length} skipped)` : <><span aria-hidden="true">+</span><span className="add-label"> Add URLs</span></>}
      </button>
      <dialog {...dialogDismiss} ref={dialog} className="url-dialog" aria-labelledby="url-heading">
        <form onSubmit={event => { event.preventDefault(); if (count && !busy && !results) submit() }}>
          <h2 id="url-heading">Add URLs</h2>
          <div>Collection{' '}
            <button type="button" disabled={busy || (!!results && (!destination || !!selected))}
              onClick={() => pick(c => { setDestination(c); setError('') })}>
              {selected?.name ?? destination?.name ?? 'None'} ▾
            </button>
            {destination && !selected && library.version != null &&
              <small>Destination unavailable. Choose another collection or None.</small>}
          </div>
          {!results ? (
            <>
              <label htmlFor="url-lines">Paste one URL per line</label>
              <textarea id="url-lines" rows={9} autoFocus spellCheck={false} value={text} readOnly={busy}
                placeholder={'https://example.com/video/1\nhttps://example.com/file.zip'}
                onChange={event => { setText(event.target.value); setError('') }} />
              <label>Link type{' '}
                <select value={mode} disabled={busy} onChange={event => setMode(event.target.value)}>
                  <option value="auto">Auto</option>
                  <option value="video">Video</option>
                  <option value="file">Direct file</option>
                </select>
              </label>
              <small>Auto recognizes common file links and selects the best available quality for videos.
                For file links without an extension, choose Direct file.</small>
              <small>Links are checked in the background. Change the simultaneous download limit in Settings.</small>
            </>
          ) : (
            <>
              <div role="status">{results.length - skipped.length - filed.length} queued · {skipped.length} skipped
                {filed.length > 0 && <> · {filed.length} filed without downloading</>}
              </div>
              <small>Follow checks and downloads in the Download List.</small>
              {skipped.length > 0 && <ul>
                {skipped.map(item => (
                  <li key={item.line}>
                    <strong>Line {item.line}</strong> — {item.message}
                    <small>{lines[item.line - 1].split(/[?#]/)[0]}</small>
                    {item.status === 'duplicate' && item.id &&
                      <button type="button" disabled={busy} onClick={() => addExisting(item)}>Add existing to collection</button>}
                    {item.status === 'duplicate' &&
                      <button type="button" disabled={busy} onClick={() => submit(item)}>Download anyway</button>}
                  </li>
                ))}
              </ul>}
            </>
          )}
          {busy && <small role="status">Adding links to the queue…</small>}
          {error && <div className="error" role="alert">{error}</div>}
          <div className="url-buttons">
            {!results && <button disabled={busy || !count} type="submit">Add to queue ({count})</button>}
            {skipped.length > 0 && <button type="button" disabled={busy}
              onClick={() => startSubmission(skipped.map(item => lines[item.line - 1]).join('\n'))}>Edit skipped URLs</button>}
            {results && <button type="button" disabled={busy} onClick={() => startSubmission()}>Add more</button>}
            <button type="button" onClick={() => dialog.current.close()}>Close</button>
          </div>
        </form>
      </dialog>
    </>
  )
}
