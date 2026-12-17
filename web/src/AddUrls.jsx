import { useRef, useState } from 'react'
import { api } from './api.js'

export default function AddUrls({ onChanged }) {
  const dialog = useRef(null)
  const [text, setText] = useState('')
  const [mode, setMode] = useState('auto')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [results, setResults] = useState(null)
  const lines = text.split(/\r?\n/).map(line => line.trim())
  const count = lines.filter(Boolean).length
  const skipped = results?.filter(item => item.status !== 'added') ?? []

  async function submit(override) {
    setBusy(true)
    setError('')
    try {
      const urls = override ? [lines[override.line - 1]] : lines
      const items = await api('/downloads/batch', { method: 'POST', body: { urls, mode, force: !!override } })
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

  function edit(value) {
    setResults(null)
    setError('')
    setText(value)
  }

  function open() {
    if (!busy && results && !skipped.length) edit('')
    dialog.current.showModal()
  }

  return (
    <>
      <button type="button" className="add-urls" onClick={open}>
        {busy ? 'Adding URLs…' : error ? 'Add URLs (error)' : skipped.length ? `Add URLs (${skipped.length} skipped)` : 'Add URLs'}
      </button>
      <dialog ref={dialog} className="url-dialog" aria-labelledby="url-heading">
        <form onSubmit={event => { event.preventDefault(); if (count && !busy) submit() }}>
          <h2 id="url-heading">Add URLs</h2>
          {!results ? (
            <>
              <label htmlFor="url-lines">Paste one URL per line</label>
              <textarea id="url-lines" rows={9} autoFocus spellCheck={false} value={text} readOnly={busy}
                placeholder={'https://example.com/video/1\nhttps://example.com/file.zip'}
                onChange={event => edit(event.target.value)} />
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
              <div role="status">{results.length - skipped.length} queued · {skipped.length} skipped</div>
              <small>Follow checks and downloads in the Download List.</small>
              {skipped.length > 0 && <ul>
                {skipped.map(item => (
                  <li key={item.line}>
                    <strong>Line {item.line}</strong> — {item.message}
                    <small>{lines[item.line - 1].split(/[?#]/)[0]}</small>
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
              onClick={() => edit(skipped.map(item => lines[item.line - 1]).join('\n'))}>Edit skipped URLs</button>}
            {results && <button type="button" disabled={busy} onClick={() => edit('')}>Add more</button>}
            <button type="button" onClick={() => dialog.current.close()}>Close</button>
          </div>
        </form>
      </dialog>
    </>
  )
}
