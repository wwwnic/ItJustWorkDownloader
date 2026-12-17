import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { api, embedded, openInTab, reportUnreachable } from './api.js'
import {
  EMPTY_FILTER, appendPage, cleared, filterFromParams, filterToParams, isEmptyFilter, keepUnchanged, needsRefresh, rowsToShow, searchText,
  viewQuery,
} from './listQuery.js'
import { NONE, clear, isSelected, keepShown, selectAll, selectRange, selectedCount, toggle } from './selection.js'
import Settings from './Settings.jsx'
import AddUrls from './AddUrls.jsx'
import SearchBar from './SearchBar.jsx'
import SelectionBar from './SelectionBar.jsx'
import DownloadRow from './DownloadRow.jsx'

function ThemePicker() {
  function changeTheme(event) {
    const theme = event.target.value
    document.documentElement.style.colorScheme = theme
    try {
      localStorage.setItem('dm-theme', theme)
    } catch { /* Keep the choice for this page when storage is disabled. */ }
  }

  return (
    <label className="theme">
      Theme{' '}
      <select defaultValue={document.documentElement.style.colorScheme} onChange={changeTheme}>
        <option value="">System</option>
        <option value="light">Light</option>
        <option value="dark">Dark</option>
      </select>
    </label>
  )
}

const POLL_MS = 1000
const PAGE = 50
const FILTER_KEY = 'dm-list-filter'

/** Search and filters kept across reloads: in the address in a tab, in sessionStorage in the side panel's frame. */
function savedFilter() {
  try {
    return filterFromParams(embedded ? sessionStorage.getItem(FILTER_KEY) ?? '' : window.location.search)
  } catch {
    return EMPTY_FILTER
  }
}

function saveFilter(f) {
  const params = filterToParams(f)
  try {
    if (embedded) sessionStorage.setItem(FILTER_KEY, params)
    else window.history.replaceState(null, '', params ? `?${params}` : window.location.pathname)
  } catch { /* storage refused: the filter just isn't kept */ }
}

const EMPTY_VIEW = { running: [], items: [], next: null, total: 0 }

function SitePause({ hold, onChanged }) {
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  async function resume() {
    setBusy(true)
    try {
      await api('/sites/resume', { method: 'POST', body: { site: hold.site } })
    } catch (e) {
      setError(e.message)
    } finally {
      setBusy(false)
      onChanged()
    }
  }
  return (
    <div className="site-pause">
      <strong>{hold.site}</strong> — {hold.reason}{' '}
      {hold.until && <>Earliest retry {new Date(hold.until).toLocaleString()}. </>}
      {hold.manual && <button type="button" disabled={busy} onClick={resume}>Resume site</button>}
      {error && <span role="alert" className="error">{error}</span>}
    </div>
  )
}

/** The first row at least partly on screen, and where it is: kept in place when rows come or go above it. */
function visibleRow(tbody) {
  const rows = tbody?.rows
  if (!rows?.length || window.scrollY === 0) return null
  let lo = 0, hi = rows.length - 1
  while (lo < hi) { // binary search: rows are in page order
    const mid = (lo + hi) >> 1
    if (rows[mid].getBoundingClientRect().bottom > 0) hi = mid
    else lo = mid + 1
  }
  return { id: rows[lo].dataset.id, top: rows[lo].getBoundingClientRect().top }
}

/**
 * The Download List: the Running block on top, then the rest newest first, 50 rows at a time as you scroll.
 * Every second the page asks only for the Running block; when the App's List Version moved it refreshes the rows
 * it shows (one request, the rows already loaded).
 */
export default function DownloadList() {
  const [wrapNames, setWrapNames] = useState(() => {
    try { return localStorage.getItem('dm-wrap-names') === 'true' } catch { return false }
  })
  function changeWrapNames(enabled) {
    setWrapNames(enabled)
    try { localStorage.setItem('dm-wrap-names', String(enabled)) } catch { /* Storage may be disabled. */ }
  }

  const [filter, setFilter] = useState(savedFilter)
  const [view, setView] = useState(null) // null until the first answer
  const [error, setError] = useState(null)
  const [loadingMore, setLoadingMore] = useState(false)
  const [settings, setSettings] = useState(null)
  const [selection, setSelection] = useState(NONE)

  const filterRef = useRef(filter)
  const viewRef = useRef(view)
  const version = useRef(null)
  const last = useRef(null) // cursor of the last loaded row (for a refresh)
  const generation = useRef(0) // a new search drops answers to older requests
  const busyMore = useRef(false)
  const timer = useRef(null)
  const alive = useRef(false)
  const sentinel = useRef(null)
  const tbody = useRef(null)
  const anchor = useRef(null)

  const show = useCallback((next) => {
    anchor.current = visibleRow(tbody.current)
    viewRef.current = next
    setView(next)
  }, [])

  // A Download starting, finishing or deleted above the rows on screen: scroll by as much, so they don't move.
  useLayoutEffect(() => {
    const a = anchor.current
    anchor.current = null
    if (!a || !tbody.current) return
    const row = tbody.current.querySelector(`tr[data-id="${a.id}"]`)
    if (row) window.scrollBy(0, row.getBoundingClientRect().top - a.top)
  }, [view])

  const failed = useCallback((e) => {
    if (e.status === 400) return setError('The App could not read this search. Remove a tag or some words.')
    if (embedded && e.status !== 401) reportUnreachable()
    setError(e.status !== 401 ? 'Cannot reach the App. Is it running?'
      : embedded ? 'The App rejected the token. Check the token in the Extension settings.'
        : 'The App rejected the token. Reload the page from the App (http://127.0.0.1:<port>/).')
  }, [])


  /** First page of a (new) search: Running block, 50 rows, total. */
  const loadFirst = useCallback(async () => {
    const gen = ++generation.current
    try {
      const v = await api(`/downloads/view${viewQuery(filterRef.current, { limit: PAGE })}`)
      if (gen !== generation.current) return
      version.current = v.version
      last.current = v.last
      show({ running: v.running, items: v.items, next: v.next, total: v.total, holds: v.holds })
      setError(null)
    } catch (e) {
      if (gen === generation.current) failed(e)
    }
  }, [failed, show])

  /** The rows already shown, again (a Download finished, was deleted, added...). */
  const refresh = useCallback(async () => {
    const through = last.current
    if (!through) return loadFirst()
    const gen = generation.current
    try {
      const v = await api(`/downloads/view${viewQuery(filterRef.current, { through })}`)
      // A long list comes in parts (rest: where the next part starts), so the rows far down stay.
      for (let rest = v.rest; rest && gen === generation.current && last.current === through;) {
        const part = await api(`/downloads/view${viewQuery(filterRef.current, { through, after: rest })}`)
        v.items = appendPage(v.items, part.items)
        v.next = part.next
        if (part.last) v.last = part.last
        rest = part.rest
      }
      // A new search, or a page loaded meanwhile (its rows aren't in this answer): drop it; the version stays
      // old, so the next poll refreshes again. (Parts read at another version: the next poll sees the change.)
      if (gen !== generation.current || last.current !== through) return
      version.current = v.version
      if (v.last) last.current = v.last
      const old = viewRef.current ?? EMPTY_VIEW
      show({
        running: keepUnchanged(old.running, v.running), items: keepUnchanged(old.items, v.items), next: v.next, total: v.total, holds: v.holds,
      })
      setSelection((sel) => keepShown(sel, [...v.running, ...v.items].map((d) => d.id)))
      setError(null)
      if (v.items.length === 0) last.current = null
    } catch (e) {
      if (gen === generation.current) failed(e)
    }
  }, [failed, loadFirst, show])

  /** Next 50 rows (scrolled near the end). */
  const loadMore = useCallback(async () => {
    const current = viewRef.current
    if (!current?.next || busyMore.current) return
    busyMore.current = true
    setLoadingMore(true)
    const gen = generation.current
    try {
      const v = await api(`/downloads/view${viewQuery(filterRef.current, { limit: PAGE, after: current.next })}`)
      if (gen !== generation.current) return
      if (v.last) last.current = v.last
      const now = viewRef.current
      show({ ...now, items: appendPage(now.items, v.items), next: v.next })
    } catch (e) {
      if (gen === generation.current) failed(e)
    } finally {
      busyMore.current = false
      setLoadingMore(false)
    }
  }, [failed, show])

  // Every second: the Running block (live progress); a refresh when the List Version moved.
  // setTimeout after each answer (not setInterval) so requests never overlap.
  const poll = useCallback(async () => {
    clearTimeout(timer.current)
    const gen = generation.current
    try {
      if (!viewRef.current) {
        await loadFirst()
      } else {
        const v = await api(`/downloads/view/running${viewQuery(filterRef.current)}`)
        if (gen === generation.current) {
          if (needsRefresh(version.current, v.version)) {
            await refresh()
          } else {
            const old = viewRef.current
            show({ ...old, running: keepUnchanged(old.running, v.running), holds: v.holds })
            setError(null)
          }
        }
      }
    } catch (e) {
      failed(e)
    }
    clearTimeout(timer.current) // a refresh() from a row action may have raced this one
    if (alive.current) timer.current = setTimeout(poll, POLL_MS)
  }, [failed, loadFirst, refresh, show])

  useEffect(() => {
    alive.current = true
    poll()
    return () => { alive.current = false; clearTimeout(timer.current) }
  }, [poll])

  // A new search or filter: start over from the top.
  const changeFilter = useCallback((next) => {
    const sameRows = viewQuery(next) === viewQuery(filterRef.current) // e.g. Enter on text already searched
    filterRef.current = next
    setFilter(next)
    saveFilter(next)
    if (sameRows) return
    setSelection(clear())
    last.current = null
    window.scrollTo({ top: 0 })
    loadFirst()
  }, [loadFirst])

  // Load the next page about a screen before the end. A new observer after each page: it reports at once
  // whether the end is still in reach (a short page on a tall screen).
  useEffect(() => {
    if (!view?.next || !sentinel.current) return
    const observer = new IntersectionObserver((entries) => {
      if (entries.some((e) => e.isIntersecting)) loadMore()
    }, { rootMargin: '0px 0px 800px 0px' })
    observer.observe(sentinel.current)
    return () => observer.disconnect()
  }, [view?.next, view?.items.length, loadMore])

  const rows = view ? rowsToShow(view.running, view.items) : []
  const total = view?.total ?? 0
  const count = selectedCount(selection, total)

  const onSelect = useCallback((id, shift) => {
    const v = viewRef.current
    const ordered = v ? rowsToShow(v.running, v.items).map((d) => d.id) : []
    setSelection((s) => (shift ? selectRange(s, id, ordered) : toggle(s, id)))
  }, [])

  const onChanged = useCallback(() => { refresh() }, [refresh])
  const filtered = !isEmptyFilter(filter)
  // Clear: a fresh search bar too, so typing still waiting to run can't bring the search back.
  const [clears, setClears] = useState(0)
  const clearSearch = () => { setClears((n) => n + 1); changeFilter(cleared(filter)) }
  const allSelected = selection.all && selection.except.size === 0

  return (
    <main className={count > 0 ? 'has-selection' : undefined}>
      <header className="top">
        <h1>Download List</h1>
        <AddUrls onChanged={onChanged} />
        <ThemePicker />
        {embedded && <button type="button" className="link open-tab" onClick={openInTab} title="The full page in a tab">Open in a tab ↗</button>}
      </header>
      <Settings onLoaded={setSettings} />
      {view?.holds?.map(hold => <SitePause key={hold.site} hold={hold} onChanged={onChanged} />)}
      <SearchBar key={clears} filter={filter} onChange={changeFilter} />
      {view && (
        <p className="count-line">
          {filtered ? `${total} match` : `${total} Download${total === 1 ? '' : 's'}`}
          {filtered && <> · <button type="button" className="link" onClick={clearSearch}>Clear</button></>}
          {count > 0 && !allSelected && count < total && (
            <> · <button type="button" className="link" onClick={() => setSelection(selectAll())}>Select all {total} results</button></>
          )}
          {rows.length > 0 && (
            <label className="wrap-toggle">
              <input type="checkbox" checked={wrapNames} onChange={(e) => changeWrapNames(e.target.checked)} />
              Wrap filenames
            </label>
          )}
        </p>
      )}
      <SelectionBar selection={selection} total={total} rows={rows} filter={filter}
        onCleared={() => setSelection(clear())} onChanged={onChanged} />
      {error && <p className="error">{error}</p>}
      {view === null && !error && <p>Loading…</p>}
      {view && rows.length === 0 && !filtered && (
        <p className="empty">No downloads yet. Use Add URLs, send a video from the extension, or download a file in Chrome.</p>
      )}
      {view && rows.length === 0 && filtered && (
        <p className="empty">
          Nothing matches{searchText(filter) ? ` "${searchText(filter)}"` : ' these filters'}.{' '}
          <button type="button" className="link" onClick={clearSearch}>Clear the search.</button>
        </p>
      )}
      {rows.length > 0 && (
        <table className={wrapNames ? 'wrap-names' : undefined}>
          <colgroup>
            <col className="c-pick" /><col /><col className="c-format" /><col className="c-state" /><col className="c-progress" />
            <col className="c-speed" /><col className="c-connections" /><col className="c-size" /><col className="c-actions" />
          </colgroup>
          <thead>
            <tr>
              <th className="pick">
                <input type="checkbox" checked={allSelected} aria-label={`Select all ${total} results`}
                  title={`Select all ${total} results`}
                  onChange={() => setSelection(allSelected ? clear() : selectAll())} />
              </th>
              <th>Title</th>
              <th>Format</th>
              <th>State</th>
              <th>Progress</th>
              <th>Speed</th>
              <th>Connections</th>
              <th>Size</th>
              <th>Actions</th>
            </tr>
          </thead>
          <tbody ref={tbody}>
            {rows.map((d) => (
              <DownloadRow key={d.id} download={d} settings={settings} selected={isSelected(selection, d.id)}
                onSelect={onSelect} onChanged={onChanged} />
            ))}
          </tbody>
        </table>
      )}
      <div ref={sentinel} className="sentinel" aria-hidden="true" />
      {loadingMore && <p className="muted">Loading…</p>}
    </main>
  )
}
