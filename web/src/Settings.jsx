// Settings section: connections for plain files and for streams, where VLC is (for Play), and start at login.
// Saved by the App in its settings file; running Downloads use new numbers at once.

import { dialogDismiss } from './dialogDismiss.js'
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { api, embedded, pairingToken } from './api.js'

export default function Settings({ header, onLoaded, sidebar, wrapNames, onWrap }) {
  const [theme, setTheme] = useState('')
  const [wrap, setWrap] = useState(false)
  const dialog = useRef(null)
  const settingsBody = useRef(null)
  const [open, setOpen] = useState(false)
  const [saved, setSaved] = useState(null)
  const [draft, setDraft] = useState(null)
  const [message, setMessage] = useState(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api('/settings').then((s) => { setSaved(s); setDraft(s); onLoaded?.(s) }).catch(() => {})
  }, [onLoaded])

  const range = draft && Array.from({ length: draft.maxConnections - draft.minConnections + 1 }, (_, i) => draft.minConnections + i)
  const autoMarkChanged = saved && draft.markWatchedOnPlay !== saved.markWatchedOnPlay
  const serverChanged = saved && (draft.maxDownloads !== saved.maxDownloads
    || draft.fileConnections !== saved.fileConnections
    || draft.streamConnections !== saved.streamConnections || draft.vlcPath !== saved.vlcPath
    || draft.resumeRewindSeconds !== saved.resumeRewindSeconds
    || draft.trackPlayback !== saved.trackPlayback || autoMarkChanged || draft.startAtLogin !== saved.startAtLogin)

  const changed = serverChanged || theme !== document.documentElement.style.colorScheme || wrap !== wrapNames

  async function save(e) {
    e.preventDefault()
    if (busy || !changed) return
    setBusy(true)
    setMessage(null)
    try {
      if (serverChanged) {
        const s = await api('/settings', {
          method: 'PUT',
          body: {
            maxDownloads: draft.maxDownloads,
            fileConnections: draft.fileConnections,
            streamConnections: draft.streamConnections,
            vlcPath: draft.vlcPath,
            ...(draft.resumeRewindSeconds !== saved.resumeRewindSeconds && { resumeRewindSeconds: draft.resumeRewindSeconds }),
            ...(draft.trackPlayback !== saved.trackPlayback && { trackPlayback: draft.trackPlayback }),
            ...(autoMarkChanged && { markWatchedOnPlay: draft.markWatchedOnPlay }),
            // Only when changed: saving other settings leaves start at login (and Task Manager's choice) alone.
            ...(draft.startAtLogin !== saved.startAtLogin && { startAtLogin: draft.startAtLogin }),
          },
        })
        setSaved(s)
        setDraft(s)
        onLoaded?.(s)
      }
      document.documentElement.style.colorScheme = theme
      try { localStorage.setItem('dm-theme', theme) } catch { /* Storage may be disabled. */ }
      onWrap(wrap)
      dialog.current.close()
    } catch (err) {
      setMessage(err.message)
    } finally {
      setBusy(false)
    }
  }

  function dismiss() {
    if (busy || (changed && !window.confirm('Discard unsaved settings?'))) return
    dialog.current.close()
    setDraft(saved)
    setMessage(null)
  }

  function limit(key, label, options, hint) {
    return (
      <label className="setting">
        <span>{label}<small>{hint}</small></span>
        <select value={draft[key]} aria-label={label} onChange={e => setDraft({ ...draft, [key]: Number(e.target.value) })}>
          {options.map(n => <option key={n} value={n}>{n}</option>)}
        </select>
      </label>
    )
  }

  const trigger = (
    <button type="button" className="settings-trigger" aria-haspopup="dialog" aria-label="Settings" title="Settings"
      onClick={() => {
        setTheme(document.documentElement.style.colorScheme)
        setWrap(wrapNames)
        setOpen(true)
        dialog.current.showModal()
      }}>
      <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.7" strokeLinejoin="round" aria-hidden="true">
        <path d="M9.6 4.5 10.3 2h3.4l.7 2.5 2 .9 2.3-1.3 2.4 2.5-1.3 2.3.8 1.8 2.4.6v3.4l-2.5.7-.8 1.9 1.2 2.2-2.4 2.4-2.3-1.3-1.8.8-.7 2.5h-3.4l-.7-2.5-1.8-.8-2.3 1.3-2.4-2.4 1.2-2.2-.8-1.9-2.5-.7v-3.4l2.4-.6.8-1.8-1.3-2.3 2.4-2.5 2.3 1.3Z" transform="translate(0 -1)" />
        <circle cx="12" cy="12" r="3.6" />
      </svg>
      <span>Settings</span>
    </button>
  )

  return (
    <>
      {header && trigger}
      {sidebar && createPortal(trigger, sidebar)}
      <dialog {...dialogDismiss} className="settings" ref={dialog} aria-labelledby="settings-title"
        onCancel={e => { e.preventDefault(); dismiss() }}
        onClose={() => { setOpen(false); settingsBody.current.scrollTop = 0 }}>
        <form onSubmit={save}>
          <header>
            <h2 id="settings-title">Settings</h2>
            <button type="button" aria-label="Close settings" onClick={dismiss} disabled={busy}>×</button>
          </header>
          <fieldset className="settings-body" ref={settingsBody} disabled={busy}>
            <h3>Appearance</h3>
            <label className="setting">Theme
              <select className="theme" value={theme} onChange={e => setTheme(e.target.value)}>
                <option value="">System</option>
                <option value="light">Light</option>
                <option value="dark">Dark</option>
              </select>
            </label>
            <label className="setting">Wrap filenames
              <input type="checkbox" role="switch" checked={wrap} onChange={e => setWrap(e.target.checked)} />
            </label>
            {draft && <>
              <h3>Downloads</h3>
              {limit('maxDownloads', 'Max simultaneous downloads', Array.from({ length: draft.downloadLimit }, (_, i) => i + 1),
                'Extra downloads wait in order. Lowering the limit lets downloads in progress finish.')}
              {limit('fileConnections', 'Connections per file', range, 'AllDebrid files always use one connection.')}
              {limit('streamConnections', 'Connections per stream', range, 'For HLS and DASH videos. Some sites limit simultaneous connections.')}
              <h3>Application</h3>
              {'startAtLogin' in draft && (
                <label className="setting">
                  <span>{loginStartLabel(draft.platform)}
                    <small>{draft.startAtLoginNote ?? 'Run in the background. When off, Chrome starts the app as needed.'}</small>
                  </span>
                  <input type="checkbox" role="switch" checked={draft.startAtLogin && draft.startAtLoginAvailable}
                    disabled={!draft.startAtLoginAvailable} onChange={e => setDraft({ ...draft, startAtLogin: e.target.checked })} />
                </label>
              )}
              <h3>Playback</h3>
              <label className="setting">
                <span>Resume playback in VLC
                  <small>Save the latest position while the app is running. Each video opens in its own VLC window.</small>
                </span>
                <input type="checkbox" role="switch" checked={draft.trackPlayback}
                  onChange={e => setDraft({ ...draft, trackPlayback: e.target.checked })} />
              </label>
              {draft.trackPlayback && draft.rewindChoices && <label className="setting">
                <span>Rewind when resuming
                  <small>Start a little before your saved position for context.</small>
                </span>
                <select className="rewind" aria-label="Rewind when resuming" value={draft.resumeRewindSeconds}
                  onChange={e => setDraft({ ...draft, resumeRewindSeconds: Number(e.target.value) })}>
                  {draft.rewindChoices.map(n => <option key={n} value={n}>{n === 0 ? 'Off' : n + ' seconds'}</option>)}
                </select>
              </label>}
              <label className="setting">
                <span>{draft.trackPlayback ? 'Mark as watched at 95%' : 'Mark as watched on Play'}
                  <small>{draft.trackPlayback ? 'Skipping to the last 5% counts as watched.' : 'Mark a download when VLC opens.'} You can undo this in More actions.</small>
                </span>
                <input type="checkbox" role="switch" checked={draft.markWatchedOnPlay}
                  onChange={e => setDraft({ ...draft, markWatchedOnPlay: e.target.checked })} />
              </label>
              <label className="vlc-path">
                VLC path
                <input type="text" value={draft.vlcPath} placeholder="Found automatically" onChange={e => setDraft({ ...draft, vlcPath: e.target.value })} />
                <small>Leave blank to find VLC automatically, or enter the full path to vlc.exe.</small>
              </label>
            </>}
            {open && !embedded && <PairingToken />}
          </fieldset>
          <footer>
            {message && <span role="alert" className="error">{message}</span>}
            <button type="button" disabled={busy} onClick={dismiss}>Cancel</button>
            <button type="submit" disabled={busy || !changed}>{busy ? 'Saving…' : 'Save'}</button>
          </footer>
        </form>
      </dialog>
    </>
  )
}

/** The checkbox's words: Windows says it its own way. */
function loginStartLabel(platform) {
  return platform === 'windows' ? 'Start with Windows' : 'Start when I log in'
}

/**
 * The token, for pairing the Extension by hand (it normally pairs itself). Hidden until asked; Copy puts it on
 * the clipboard. Only on the page in a tab: the side panel never shows it.
 */
function PairingToken() {
  const [shown, setShown] = useState(false)
  const [note, setNote] = useState(null)
  const token = pairingToken()
  if (!token) return null

  async function copy() {
    try {
      await navigator.clipboard.writeText(token)
      setNote('Copied.')
    } catch {
      setShown(true)
      setNote('Could not copy: select it and copy it yourself.')
    }
  }

  return (
    <details className="token-field" onToggle={e => { if (!e.currentTarget.open) setShown(false) }}>
      <summary>Extension pairing</summary>
      <span className="token-row">
        <input type="text" readOnly value={shown ? token : '•'.repeat(16)} aria-label="Pairing token" onFocus={(e) => shown && e.target.select()} />
        <button type="button" onClick={() => setShown(!shown)}>{shown ? 'Hide' : 'Show'}</button>
        <button type="button" onClick={copy}>Copy</button>
      </span>
      <small>{note ?? 'The Extension pairs itself. If it asks for a token, paste this one in its settings.'}</small>
    </details>
  )
}
