import { dialogDismiss } from './dialogDismiss.js'
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { flushSync } from 'react-dom'
import { api, embedded, canClosePanel, closePanel, openInTab, reportUnreachable } from './api.js'
import {
  EMPTY_FILTER, appendPage, cleared, filterFromParams, filterToParams, isEmptyFilter, keepUnchanged, needsRefresh, rowsToShow, searchText,
  atLocation, bulkFilter, matchingCollections, navigationEntry, resolveDate, summaryScope, viewQuery,
} from './listQuery.js'
import { NONE, clear, isSelected, refreshedSelection, selectAll, selectRange, selectedCount, toggle, selectionTarget, staleTarget } from './selection.js'
import { CollectionDialog, CollectionList } from './Collections.jsx'
import Settings from './Settings.jsx'
import AddUrls from './AddUrls.jsx'
import SearchBar from './SearchBar.jsx'
import LiveSummary from './LiveSummary.jsx'
import SelectionBar from './SelectionBar.jsx'
import DownloadRow from './DownloadRow.jsx'
import { focusAfterRefresh } from './rowRefresh.js'

const POLL_MS = 1000
const SKELETON_DELAY_MS = 180
const PAGE = 50
const FILTER_KEY = 'dm-list-filter'
const compactLayout = window.matchMedia('(max-width: 600px)')
const wideLayout = window.matchMedia('(min-width: 1240px)')

/** Search and filters kept across reloads: in the address in a tab, in sessionStorage in the side panel's frame. */
function savedFilter() {
  try {
    return filterFromParams(embedded ? sessionStorage.getItem(FILTER_KEY) ?? '' : window.location.search)
  } catch {
    return EMPTY_FILTER
  }
}

function saveFilter(f, push = false) {
  const params = filterToParams(f)
  try {
    const method = push ? 'pushState' : 'replaceState'
    if (embedded) {
      sessionStorage.setItem(FILTER_KEY, params)
      window.history[method]({ filter: params }, '')
    } else window.history[method](null, '', params ? `?${params}` : window.location.pathname)
  } catch { /* storage refused: the filter just isn't kept */ }
}

const EMPTY_VIEW = { running: [], items: [], next: null, total: 0 }

function SkeletonRows({ count }) {
  return Array.from({ length: count }, (_, i) => (
    <tr className="skeleton" aria-hidden="true" key={i}>
      <td className="pick" /><td className="title" /><td /><td className="actions" />
    </tr>
  ))
}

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

  const [filter, setFilter] = useState(() => resolveDate(savedFilter()))
  const searchBox = useRef(null)
  const [view, setView] = useState(null) // null until the first answer
  const [summary, setSummary] = useState(null)
  const [globalCounts, setGlobalCounts] = useState(null)
  const [settingsSlot, setSettingsSlot] = useState(null)
  const [compact, setCompact] = useState(compactLayout.matches)
  useEffect(() => {
    const resize = () => setCompact(compactLayout.matches)
    compactLayout.addEventListener('change', resize)
    return () => compactLayout.removeEventListener('change', resize)
  }, [])
  const [wide, setWide] = useState(wideLayout.matches)
  const drawer = useRef(null)
  const [preview, setPreview] = useState(null)
  const [slowLoad, setSlowLoad] = useState(false)
  const [error, setError] = useState(null)
  const [loadingMore, setLoadingMore] = useState(false)
  const [settings, setSettings] = useState(null)
  const [selection, setSelection] = useState(NONE)
  const [library, setLibrary] = useState({ collections: [] })
  const [libraryError, setLibraryError] = useState('')
  const [request, setRequest] = useState(null)
  const [notice, setNotice] = useState(null)
  const [suggestedId, setSuggestedId] = useState(null)
  const filingDraft = useRef('')
  const [collapsed, setCollapsed] = useState(() => {
    try { return localStorage.getItem('dm-collapsed') === 'true' } catch { return false }
  })
  const docked = wide && !collapsed
  useEffect(() => {
    const resize = () => setWide(wideLayout.matches)
    wideLayout.addEventListener('change', resize)
    return () => wideLayout.removeEventListener('change', resize)
  }, [])
  const [clears, setClears] = useState(0)
  const libraryRequest = useRef(null)
  const libraryVersion = useRef(null)
  const current = library.collections.find(c => String(c.id) === filter.location)
  const source = current?.isFolder ? undefined : current
  const parent = current?.parentId && library.collections.find(c => c.id === current.parentId)
  const uncategorized = filter.location === 'uncategorized'
  const collectionPending = !!filter.location && !uncategorized && !current
  const heading = parent ? parent.name + " / " + current.name : current?.name ?? (uncategorized ? 'Uncategorized' : filter.location ? 'Collection' : 'All downloads')
  const expected = uncategorized ? library.uncategorized : filter.location ? current?.count : library.total

  function collapse(value) {
    setCollapsed(value)
    try { localStorage.setItem('dm-collapsed', String(value)) } catch { /* optional */ }
  }

  const readLibrary = useCallback(async (version) => {
    // Polls can wait for the next tick. Explicit edits still force a fresh read.
    if (version != null && (libraryRequest.current || libraryVersion.current === version)) return
    const request = api('/collections')
    libraryRequest.current = request
    try {
      const result = await request
      if (request !== libraryRequest.current) return
      libraryVersion.current = result.version
      setLibrary(result)
      setLibraryError('')
    } catch (e) {
      if (request === libraryRequest.current) setLibraryError(e.message)
    } finally {
      if (request === libraryRequest.current) libraryRequest.current = null
    }
  }, [])

  const filterRef = useRef(filter)
  const viewRef = useRef(view)
  const last = useRef(null) // cursor of the last loaded row (for a refresh)
  const generation = useRef(0) // a new search drops answers to older requests
  const pendingFirst = useRef(null)
  const busyMore = useRef(false)
  const timer = useRef(null)
  const alive = useRef(false)
  const sentinel = useRef(null)
  const tbody = useRef(null)
  const anchor = useRef(null)
  const focus = useRef(null)
  const headingRef = useRef(null)

  const show = useCallback((next, previousFilter) => {
    const old = viewRef.current
    // An empty result is a complete view too. Retain its message across rapid
    // switches, without letting old rows participate in actions or selection.
    if (next) setPreview(null)
    else if (old) {
      setPreview(previousFilter ? {
        filter: previousFilter, rows: rowsToShow(old.running, old.items).slice(0, PAGE),
      } : null)
      busyMore.current = false
      setLoadingMore(false)
    }
    anchor.current = old && next ? visibleRow(tbody.current) : null
    const active = document.activeElement?.closest('tr')
    focus.current = null
    if (old && next && active && tbody.current?.contains(active)) {
      focus.current = { id: Number(active.dataset.id), view: old }
    }
    viewRef.current = next
    if (next) setSummary(next.summary)
    if (next?.summary?.global) setGlobalCounts(next.summary.global)
    setView(next)
  }, [])

  const loading = !view && !error
  useEffect(() => {
    if (!loading) {
      setSlowLoad(false)
      return
    }
    const id = setTimeout(() => setSlowLoad(true), SKELETON_DELAY_MS)
    return () => clearTimeout(id)
  }, [loading])

  // A Download starting, finishing or deleted above the rows on screen: scroll by as much, so they don't move.
  useLayoutEffect(() => {
    const a = anchor.current
    anchor.current = null
    const previous = focus.current
    focus.current = null
    if (previous && document.activeElement === document.body) {
      const id = focusAfterRefresh(previous.id, previous.view, view)
      const row = id == null ? null : tbody.current?.querySelector(`tr[data-id="${id}"]`)
      const target = row?.querySelector('.row-more > button') ?? headingRef.current
      target.focus()
    }
    if (!a || !tbody.current) return
    const row = tbody.current.querySelector(`tr[data-id="${a.id}"]`)
    if (row) window.scrollBy(0, row.getBoundingClientRect().top - a.top)
  }, [view])

  const resetNavigation = useCallback((suggestion = null) => {
    drawer.current?.close()
    setRequest(null)
    setNotice(null)
    setSuggestedId(suggestion?.id ?? null)
    filingDraft.current = ''
    setClears(n => n + 1)
    setSelection(clear())
  }, [])

  const failed = useCallback((e) => {
    if (e.code === 'collection_not_found' && filterRef.current.location) {
      const next = resolveDate(atLocation(filterRef.current, ''))
      filterRef.current = next
      setFilter(next)
      saveFilter(next)
      resetNavigation()
      setNotice({ message: 'This collection is no longer available. Showing All downloads.' })
      last.current = null
      generation.current++
      setSummary(null)
      show(null)
      setError(null)
      readLibrary()
      return
    }
    if (e.status === 400 && filterRef.current.location === 'invalid') return setError('Invalid collection address.')
    if (e.status === 400) return setError('The App could not read this search. Remove a tag or some words.')
    if (embedded && e.status !== 401) reportUnreachable()
    setError(e.status !== 401 ? 'Cannot reach the App. Is it running?'
      : embedded ? 'The App rejected the token. Check the token in the Extension settings.'
        : 'The App rejected the token. Reload the page from the App (http://127.0.0.1:<port>/).')
  }, [readLibrary, resetNavigation, show])


  // A list with only running downloads has no cursor, so its refresh also uses loadFirst.
  const replaceRows = useCallback(next => {
    show(next)
    setSelection(sel => refreshedSelection(sel, next))
  }, [show])

  /** First page of a (new) search: Running block, 50 rows, total. */
  const loadFirst = useCallback(async (animate = false) => {
    const gen = ++generation.current
    pendingFirst.current = gen
    try {
      const v = await api(`/downloads/view${viewQuery(filterRef.current, { limit: PAGE })}`)
      if (gen !== generation.current) return
      readLibrary(v.version)
      function commit() {
        if (gen !== generation.current) return
        last.current = v.last
        replaceRows(v)
        setError(null)
      }
      // Crossfade only the final swap. Never hold a snapshot while waiting for the network.
      if (animate && document.startViewTransition && window.matchMedia('(prefers-reduced-motion: no-preference)').matches) {
        const transition = document.startViewTransition(() => flushSync(commit))
        await transition.updateCallbackDone
      } else commit()
    } catch (e) {
      if (gen === generation.current) failed(e)
    } finally {
      if (pendingFirst.current === gen) pendingFirst.current = null
    }
  }, [failed, replaceRows, readLibrary])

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
      readLibrary(v.version)
      if (v.last) last.current = v.last
      const old = viewRef.current ?? EMPTY_VIEW
      replaceRows({
        ...v, running: keepUnchanged(old.running, v.running), items: keepUnchanged(old.items, v.items),
      })
      setError(null)
      if (v.items.length === 0) last.current = null
    } catch (e) {
      if (gen === generation.current) failed(e)
    }
  }, [failed, loadFirst, replaceRows, readLibrary])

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
      if (gen === generation.current) {
        busyMore.current = false
        setLoadingMore(false)
      }
    }
  }, [failed, show])

  // A new search or filter: start over from the top.
  const changeFilter = useCallback((next, push = false) => {
    next = resolveDate(next)
    const previous = filterRef.current
    const animate = next.location !== previous.location || next.state !== previous.state
    const scopeChanged = summaryScope(next) !== summaryScope(filterRef.current)
    const sameRows = viewQuery(next) === viewQuery(filterRef.current) // e.g. Enter on text already searched
    filterRef.current = next
    setFilter(next)
    saveFilter(next, push)
    if (sameRows) return
    filingDraft.current = ''
    setSelection(clear())
    show(null, previous)
    if (scopeChanged) {
      setSummary(null)
      setError(null)
    }
    busyMore.current = false
    setLoadingMore(false)
    last.current = null
    window.scrollTo({ top: 0 })
    loadFirst(animate)
  }, [loadFirst, show])

  // Every second: the Running block (live progress); a refresh when the List Version moved.
  // setTimeout after each answer (not setInterval) so requests never overlap.
  const poll = useCallback(async () => {
    clearTimeout(timer.current)
    const gen = generation.current
    try {
      const current = resolveDate(filterRef.current)
      if (current !== filterRef.current) {
        changeFilter(current)
      } else if (!viewRef.current) {
        // A poll during slow navigation must not supersede the pending page.
        if (pendingFirst.current !== gen) await loadFirst()
      } else {
        const v = await api(`/downloads/view/running${viewQuery(filterRef.current)}`)
        if (gen === generation.current) {
          if (needsRefresh(viewRef.current.version, v.version)) {
            await refresh()
          } else {
            readLibrary(v.version)
            const old = viewRef.current
            show({ ...old, running: keepUnchanged(old.running, v.running), holds: v.holds, summary: v.summary })
            setError(null)
          }
        }
      }
    } catch (e) {
      if (gen === generation.current) failed(e)
    }
    clearTimeout(timer.current) // a refresh() from a row action may have raced this one
    if (alive.current) timer.current = setTimeout(poll, POLL_MS)
  }, [changeFilter, failed, loadFirst, refresh, show, readLibrary])

  useEffect(() => {
    alive.current = true
    poll()
    return () => { alive.current = false; clearTimeout(timer.current) }
  }, [poll])

  useEffect(() => {
    function refreshFiles() {
      if (viewRef.current) refresh()
    }
    window.addEventListener('focus', refreshFiles)
    return () => window.removeEventListener('focus', refreshFiles)
  }, [refresh])

  useEffect(() => {
    if (embedded) saveFilter(filterRef.current)
    function back(event) {
      resetNavigation()
      changeFilter(embedded ? filterFromParams(event.state?.filter) : savedFilter())
    }
    window.addEventListener('popstate', back)
    return () => window.removeEventListener('popstate', back)
  }, [changeFilter, resetNavigation])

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
  const pending = loading ? preview : null
  const displayedRows = pending?.rows ?? rows
  const displayedFilter = pending?.filter ?? filter
  const displayedEntry = pending ? library.collections.find(c => String(c.id) === displayedFilter.location) : current
  const skeleton = loading && !pending && slowLoad
  const total = view?.total ?? 0
  const count = selectedCount(selection, total)

  const onSelect = useCallback((id, shift) => {
    const v = viewRef.current
    const ordered = v ? rowsToShow(v.running, v.items).map((d) => d.id) : []
    setSelection((s) => (shift ? selectRange(s, id, ordered) : toggle(s, id)))
  }, [])

  const onChanged = useCallback(() => { refresh() }, [refresh])
  const onMarked = useCallback((id, name, stamp) => {
    setNotice({ message: name + ' marked as watched.', undo: { id, stamp } })
  }, [])
  async function undoWatch({ id, stamp }) {
    setNotice(null)
    try {
      await api(`/downloads/${id}/watched?${new URLSearchParams({ watched: false, expected: stamp })}`, { method: 'PUT' })
      onChanged()
    } catch (e) {
      setNotice({ message: e.message })
    }
  }
  const filtered = !isEmptyFilter(displayedFilter)
  // Clear: a fresh search bar too, so typing still waiting to run can't bring the search back.
  const clearSearch = () => { setClears((n) => n + 1); changeFilter(cleared(filter)) }
  const allSelected = selection.all && selection.except.size === 0
  const showRow = useCallback(row => setRequest({ mode: 'row', row, suggestedId,
    target: { ids: [row.id], expect: 1, scope: bulkFilter(filter) }, source }), [source, filter, suggestedId])
  function open(location, suggestion = null, state = 'all') {
    resetNavigation(suggestion)
    changeFilter(atLocation(filter, location, state), location !== filter.location && !!(location || filter.location))
  }

  async function fileSelection(mode) {
    const target = selectionTarget(selection, bulkFilter(filter), total, view.version)
    const pending = { mode, source, suggestedId, fromSelection: true, draft: filingDraft.current,
      target, previewing: selection.all }
    filingDraft.current = ''
    setRequest(pending)
    if (!selection.all) return

    // Pin the matching IDs while the destination picker is open. Ignore replies after dismissal.
    try {
      const { expectHash } = await api('/downloads/bulk', { method: 'POST', body: { ...target, action: 'preview-filing' } })
      setRequest(current => current === pending
        ? { ...pending, previewing: false, target: { ...target, expectHash } } : current)
    } catch (e) {
      setRequest(current => current === pending
        ? { ...pending, previewing: false, previewError: e.message } : current)
    }
  }

  function changed() {
    readLibrary()
    onChanged()
  }

  function filed(mode, result, collection) {
    setRequest(null)
    if (request.complete) return request.complete()
    setSelection(clear())
    setSuggestedId(null)
    const verb = { 'add-to': 'Added', 'move-to': 'Moved', 'remove-from': 'Removed' }[mode]
    const removed = mode === 'remove-from'
    const message = `${verb} ${result.done} ${removed ? 'from' : 'to'} “${collection.name}”.`
      + (result.alreadyPresent ? ` ${result.alreadyPresent} already present.` : '')
    setNotice({ message, destination: !removed && String(collection.id) })
    changed()
  }

  const liveRow = request?.row && rows.find(row => row.id === request.row.id)
  const navigation = <CollectionList library={library} currentEntry={navigationEntry(filter)} globalCounts={globalCounts}
    open={open}
    manage={collection => setRequest({ mode: 'manage', collection })} changed={changed}
    create={isFolder => setRequest({ mode: 'create', isFolder, parentId: !isFolder && current?.isFolder ? current.id : null })}
    docked={docked} dismiss={() => docked ? collapse(true) : drawer.current.close()} />
  const matches = !filter.location && filter.q.trim() ? matchingCollections(library.collections, filter.q).slice(0, 5) : []

  return (
    <div className={docked ? 'workspace docked' : 'workspace'}>
    {docked ? (
      <aside className="sidebar">
        {navigation}
        <div className="sidebar-footer" ref={setSettingsSlot} />
      </aside>
    ) : !wide && (
      <dialog {...dialogDismiss} className="sidebar" ref={drawer} aria-label="Downloads and collections">
        {navigation}
        <div className="sidebar-footer" ref={setSettingsSlot} />
      </dialog>
    )}
    <main className={count > 0 ? 'has-selection' : undefined}>
      <header className="top">
        {!docked && <button className="open-sidebar" type="button" aria-label="Open sidebar" title="Open sidebar"
          aria-haspopup={wide ? undefined : 'dialog'} onClick={() => wide ? collapse(false) : drawer.current.showModal()}>☰</button>}
        <h1 tabIndex={-1} ref={headingRef} title={heading}>{heading}</h1>
        <AddUrls onChanged={onChanged} source={source} library={library} pick={choose => setRequest({ mode: 'choose', choose })}
          fileExisting={(id, complete) => setRequest({ mode: 'add-to', target: { ids: [id], expect: 1 }, complete })}
          disabled={collectionPending} />
        <Settings onLoaded={setSettings} sidebar={settingsSlot} header={!docked} wrapNames={wrapNames} onWrap={changeWrapNames} />
        {embedded && <button type="button" className="link open-tab" onClick={() => openInTab(filterToParams({ ...filter, q: searchBox.current?.value ?? filter.q }))} aria-label="Open in a tab" title="Open in a tab">↗</button>}
        {canClosePanel && <button type="button" className="close-panel" onClick={closePanel} aria-label="Close side panel" title="Close side panel">×</button>}
      </header>
      {libraryError && <p role="alert" className="error">Cannot load collections. {libraryError}</p>}
      {notice && !selection.review && <div role="status" className="filing-note">{notice.message}
        {notice.undo && <button className="link" onClick={() => undoWatch(notice.undo)}>Undo</button>}
        {notice.destination && <button className="link" onClick={() => open(notice.destination)}>Open collection</button>}
        <button className="link" onClick={() => setNotice(null)}>Dismiss</button>
      </div>}
      {request && <CollectionDialog library={library} open={open} location={filter.location} request={request} liveRow={liveRow} close={() => setRequest(null)} changed={changed} filed={filed}
        saveDraft={name => { filingDraft.current = name }}
        stale={request.fromSelection ? !request.previewing && staleTarget(request.target, selection, total, view?.version)
          : request.row && !liveRow} />}
      {view?.holds?.map(hold => <SitePause key={hold.site} hold={hold} onChanged={onChanged} />)}
      <SearchBar compact={compact} box={searchBox} key={`search-${clears}`} filter={filter} onChange={changeFilter} scope={filter.location && heading} />
      <LiveSummary compact={compact} filter={filter} heading={heading} summary={summary} stale={!!error} onChange={changeFilter}
        total={total} allSelected={allSelected} selectAll={() => setSelection(allSelected ? clear() : selectAll())} />
      {matches.length > 0 && <div className="collection-matches">Collections
        {matches.map(c => <button key={c.id} className="chip" onClick={() => open(String(c.id))}>{c.name} ({c.count})</button>)}
      </div>}
      {filtered && !count && <p className="count-line" inert={pending ? '' : undefined}><button type="button" className="link" onClick={clearSearch}>Clear filters</button></p>}
      {selection.review && <div className="filing-note" role="alert">
        An excluded download moved out of view. Selection cleared. Review the results before selecting again.
        <button className="link" onClick={() => setSelection(clear())}>Dismiss</button>
      </div>}
      <SelectionBar key={`selection-${clears}`} version={view?.version} selection={selection} total={total} rows={rows} filter={filter}
        source={source} onFile={fileSelection} counts={summary?.counts} onSelectAll={() => setSelection(selectAll())}
        onCleared={() => setSelection(clear())} onChanged={onChanged} />
      {error && <p className="error">{error}
        {filter.location === 'invalid' && <button className="link" onClick={() => open('')}>Show All downloads</button>}
      </p>}
      {loading && slowLoad && <div className="list-loading" role="status" aria-label="Loading downloads" />}
      {(view || pending) && displayedRows.length === 0 && (
        <p className="empty" inert={pending ? '' : undefined}>
          {filtered ? <>
            Nothing matches{searchText(displayedFilter) ? ` "${searchText(displayedFilter)}"` : ' these filters'}.{' '}
            {displayedFilter.state !== 'all' &&
              <button type="button" className="link" onClick={() => changeFilter({ ...filter, state: 'all' })}>Show all states</button>}
          </> : displayedEntry?.isFolder ? 'This folder is empty. Move a collection here or create one inside it.'
            : displayedEntry ? <>This collection is empty. Use Add URLs above or{' '}
              <button className="link" onClick={() => open('', displayedEntry)}>Find existing downloads</button>.</>
            : displayedFilter.location === 'uncategorized' ? 'No uncategorized downloads.'
            : displayedFilter.location ? 'This collection is empty.'
            : 'No downloads yet. Use Add URLs, send a video from the extension, or download a file in Chrome.'}
        </p>
      )}
      {(skeleton || displayedRows.length > 0) && (
        <table className={wrapNames ? 'wrap-names' : undefined} inert={loading ? '' : undefined}>
          <colgroup>
            <col className="c-pick" /><col /><col className="c-transfer" /><col className="c-actions" />
          </colgroup>
          <thead>
            <tr>
              <th className="pick">
                <input type="checkbox" checked={allSelected} aria-label={`Select all ${total} results`}
                  title={`Select all ${total} results`}
                  onChange={() => setSelection(allSelected ? clear() : selectAll())} />
              </th>
              <th>Title</th>
              <th>Transfer</th>
              <th>Actions</th>
            </tr>
          </thead>
          {/* Keep row-local controls such as "also delete file" out of the next view. */}
          <tbody key={loading ? 'preview' : 'live'} ref={tbody}>
            {skeleton && <SkeletonRows count={Math.max(1, Math.min(expected ?? 12, 12))} />}
            {displayedRows.map((d) => (
              <DownloadRow key={d.id} download={d} settings={settings} selected={isSelected(selection, d.id)}
                onSelect={onSelect} onMarked={filter.watched === false ? onMarked : null} onChanged={onChanged} onCollections={showRow} />
            ))}
          </tbody>
        </table>
      )}
      <div ref={sentinel} className="sentinel" aria-hidden="true" />
      {view && loadingMore && <p className="count-line pending-count" role="status" aria-label="Loading more downloads" />}
    </main>
    </div>
  )
}
