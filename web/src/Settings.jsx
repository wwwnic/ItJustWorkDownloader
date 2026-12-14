// Settings section: connections for plain files and for streams, where VLC is (for Play), start at login and the theme.
// Saved by the App in its settings file; running Downloads use new numbers at once.

import { useEffect, useRef, useState } from 'react'
import { api, embedded, pairingToken } from './api.js'
import { applyTheme, themeOf } from './theme.js'

export default function Settings({ onLoaded }) {
  const [open, setOpen] = useState(false)
  const [saved, setSaved] = useState(null)
  const [draft, setDraft] = useState(null)
  const [message, setMessage] = useState(null)
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    api('/settings').then((s) => { setSaved(s); setDraft(s); onLoaded?.(s) }).catch(() => {})
  }, [onLoaded])

  // The theme may have been changed elsewhere (the Extension's settings, another tab): read it again when the page
  // is seen again, for the list here and, in a tab, the colours (the side panel gets them from the panel).
  const savedRef = useRef(null)
  useEffect(() => { savedRef.current = saved }, [saved])
  useEffect(() => {
    let checked = 0
    const recheck = () => {
      if (document.visibilityState !== 'visible' || Date.now() - checked < 1000) return
      checked = Date.now()
      api('/settings').then((s) => {
        if (!s?.theme) return
        if (!embedded) applyTheme(s.theme)
        const before = savedRef.current
        if (!before || before.theme === s.theme) return
        setSaved({ ...before, theme: s.theme })
        // A choice being made here (not saved yet) stays.
        setDraft((d) => (d && d.theme === before.theme ? { ...d, theme: s.theme } : d))
      }, () => {})
    }
    document.addEventListener('visibilitychange', recheck)
    window.addEventListener('focus', recheck)
    return () => {
      document.removeEventListener('visibilitychange', recheck)
      window.removeEventListener('focus', recheck)
    }
  }, [])

  if (!draft) return null
  const range = Array.from({ length: draft.maxConnections - draft.minConnections + 1 }, (_, i) => draft.minConnections + i)
  const changed = saved && (draft.fileConnections !== saved.fileConnections
    || draft.streamConnections !== saved.streamConnections || draft.vlcPath !== saved.vlcPath
    || draft.startAtLogin !== saved.startAtLogin || draft.theme !== saved.theme)

  async function save(e) {
    e.preventDefault()
    setBusy(true)
    setMessage(null)
    try {
      const s = await api('/settings', {
        method: 'PUT',
        body: {
          fileConnections: draft.fileConnections,
          streamConnections: draft.streamConnections,
          vlcPath: draft.vlcPath,
          // Only when changed: saving other settings leaves start at login (and Task Manager's choice) alone.
          ...(draft.startAtLogin !== saved.startAtLogin && { startAtLogin: draft.startAtLogin }),
          // Only when changed: the Extension may have changed it meanwhile.
          ...(draft.theme !== saved.theme && { theme: draft.theme }),
        },
      })
      applyTheme(s.theme)
      setSaved(s)
      setDraft(s)
      onLoaded?.(s)
      setMessage('Saved.')
    } catch (err) {
      setMessage(err.message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="settings">
      <button type="button" className="link" onClick={() => setOpen(!open)}>{open ? '▾' : '▸'} Settings</button>
      {open && (
        <form onSubmit={save}>
          <label>
            Connections per file
            <select value={draft.fileConnections} onChange={(e) => setDraft({ ...draft, fileConnections: Number(e.target.value) })}>
              {range.map((n) => <option key={n} value={n}>{n}</option>)}
            </select>
            <small>Files and videos that are one file. Pieces are fetched in order, so you can watch while it downloads.</small>
          </label>
          <label>
            Connections per stream
            <select value={draft.streamConnections} onChange={(e) => setDraft({ ...draft, streamConnections: Number(e.target.value) })}>
              {range.map((n) => <option key={n} value={n}>{n}</option>)}
            </select>
            <small>Videos sent in many small pieces (HLS, DASH). Some sites slow down or refuse many connections.</small>
          </label>
          <label>
            VLC
            <input type="text" value={draft.vlcPath} placeholder="Found automatically" onChange={(e) => setDraft({ ...draft, vlcPath: e.target.value })} />
            <small>Leave empty to look in the usual places, or give the full path to vlc.exe.</small>
          </label>
          {'startAtLogin' in draft && (
            <label className="check">
              <span>
                <input type="checkbox" checked={draft.startAtLogin && draft.startAtLoginAvailable} disabled={!draft.startAtLoginAvailable}
                  onChange={(e) => setDraft({ ...draft, startAtLogin: e.target.checked })} />
                {loginStartLabel(draft.platform)}
              </span>
              <small>{draft.startAtLoginNote ?? 'The App starts in the background, so Chrome never waits for it. Off: Chrome starts it when you need it.'}</small>
            </label>
          )}
          {'theme' in draft && (
            <label>
              Theme
              <select className="theme" value={themeOf(draft.theme)} onChange={(e) => setDraft({ ...draft, theme: e.target.value })}>
                <option value="system">Same as the system</option>
                <option value="light">Light</option>
                <option value="dark">Dark</option>
              </select>
              <small>For this page and the Extension. Same as the system: light or dark as your computer is set.</small>
            </label>
          )}
          {!embedded && <PairingToken />}
          <div>
            <button type="submit" disabled={busy || !changed}>Save</button>
            {message && <span className="saved">{message}</span>}
          </div>
        </form>
      )}
    </section>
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
    <div className="token-field">
      <span>Pairing token</span>
      <span className="token-row">
        <input type="text" readOnly value={shown ? token : '•'.repeat(16)} aria-label="Pairing token" onFocus={(e) => shown && e.target.select()} />
        <button type="button" onClick={() => setShown(!shown)}>{shown ? 'Hide' : 'Show'}</button>
        <button type="button" onClick={copy}>Copy</button>
      </span>
      <small>{note ?? 'The Extension pairs itself. If it asks for a token, paste this one in its settings.'}</small>
    </div>
  )
}
