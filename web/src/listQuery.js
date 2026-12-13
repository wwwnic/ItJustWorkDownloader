// The Download List's Search and quick filters, and what the page asks the App for (pure: tested with node --test).
//
// A filter is { q, state, site, date, sort }:
//   q     the Search text ('' = none)
//   state 'all' | 'running' | 'Paused' | 'Done' | 'Failed'   (Running = Downloading + Waiting)
//   site  '' or a site from /downloads/sites
//   date  'any' | 'today' | '7d' | '30d' | 'year'
//   sort  'newest' | 'name'   (the order of the rows below the Running block; not a filter: Clear keeps it)

export const STATES = [
  { value: 'all', label: 'All' },
  { value: 'running', label: 'Running' },
  { value: 'Paused', label: 'Paused' },
  { value: 'Done', label: 'Done' },
  { value: 'Failed', label: 'Failed' },
]

export const DATES = [
  { value: 'any', label: 'Any time' },
  { value: 'today', label: 'Today' },
  { value: '7d', label: 'Last 7 days' },
  { value: '30d', label: 'Last 30 days' },
  { value: 'year', label: 'This year' },
]

export const SORTS = [
  { value: 'newest', label: 'Newest first' },
  { value: 'name', label: 'Name A to Z' },
]

export const EMPTY_FILTER = Object.freeze({ q: '', state: 'all', site: '', date: 'any', sort: 'newest' })

const stateValues = new Set(STATES.map((s) => s.value))
const dateValues = new Set(DATES.map((d) => d.value))

/** No search and no filter, in the same order as `f` (what Clear shows). */
export function cleared(f) {
  return { ...EMPTY_FILTER, sort: f.sort }
}

/** True when the filter shows the whole list (no search, no filter). */
export function isEmptyFilter(f) {
  return !f.q.trim() && f.state === 'all' && !f.site && f.date === 'any'
}

/** The filter kept in the page's address (?q=&state=&site=&date=); unknown values fall back to the defaults. */
export function filterFromParams(params) {
  const p = params instanceof URLSearchParams ? params : new URLSearchParams(params ?? '')
  const state = p.get('state') ?? 'all'
  const date = p.get('date') ?? 'any'
  return {
    q: (p.get('q') ?? '').slice(0, 500),
    state: stateValues.has(state) ? state : 'all',
    site: (p.get('site') ?? '').slice(0, 300),
    date: dateValues.has(date) ? date : 'any',
    sort: p.get('sort') === 'name' ? 'name' : 'newest',
  }
}

/** The address form of a filter: only what differs from the defaults, so an empty filter is ''. */
export function filterToParams(f) {
  const p = new URLSearchParams()
  if (f.q.trim()) p.set('q', f.q)
  if (f.state !== 'all') p.set('state', f.state)
  if (f.site) p.set('site', f.site)
  if (f.date !== 'any') p.set('date', f.date)
  if (f.sort === 'name') p.set('sort', 'name')
  return p.toString()
}

/** Start of a date choice in local time, as an instant (ISO), or null for 'any'. */
export function sinceFor(date, now = new Date()) {
  const startOfDay = (d) => new Date(d.getFullYear(), d.getMonth(), d.getDate())
  switch (date) {
    case 'today': return startOfDay(now).toISOString()
    case '7d': return startOfDay(new Date(now.getFullYear(), now.getMonth(), now.getDate() - 6)).toISOString()
    case '30d': return startOfDay(new Date(now.getFullYear(), now.getMonth(), now.getDate() - 29)).toISOString()
    case 'year': return new Date(now.getFullYear(), 0, 1).toISOString()
    default: return null
  }
}

/** The App's state names for a state choice ([] = all states). */
export function statesFor(state) {
  if (state === 'running') return ['Downloading', 'Waiting']
  return state === 'all' ? [] : [state]
}

/** Query string for the App's view endpoints (q, state, site, since), plus extra parameters. */
export function viewQuery(f, extra = {}, now = new Date()) {
  const p = new URLSearchParams()
  if (f.q.trim()) p.set('q', f.q.trim())
  for (const s of statesFor(f.state)) p.append('state', s)
  if (f.site) p.set('site', f.site)
  const since = sinceFor(f.date, now)
  if (since) p.set('since', since)
  if (f.sort === 'name') p.set('sort', 'name')
  for (const [k, v] of Object.entries(extra)) if (v != null) p.set(k, String(v))
  const s = p.toString()
  return s ? `?${s}` : ''
}

/** The filter as a bulk body's "filter" (same meaning as the view's parameters). */
export function bulkFilter(f, now = new Date()) {
  return { q: f.q.trim() || null, state: statesFor(f.state), site: f.site || null, since: sinceFor(f.date, now) }
}

/** Should the page refresh the rows it shows? Yes when the App's List Version moved since the page last read it. */
export function needsRefresh(shownVersion, answerVersion) {
  return shownVersion != null && answerVersion != null && shownVersion !== answerVersion
}

/** Rows to draw: the Running block on top, then the loaded rows that aren't in it (no row twice). */
export function rowsToShow(running, items) {
  const ids = new Set(running.map((d) => d.id))
  return [...running, ...items.filter((d) => !ids.has(d.id))]
}

/** Appends a next page to the loaded rows, leaving out ids already there. */
export function appendPage(items, page) {
  const ids = new Set(items.map((d) => d.id))
  return [...items, ...page.filter((d) => !ids.has(d.id))]
}

/**
 * Keeps the same object for every row whose JSON didn't change, so memoised rows don't redraw.
 * `previous` and `next` are arrays of Downloads; returns `next` with unchanged rows swapped for their old objects.
 */
export function keepUnchanged(previous, next) {
  const old = new Map(previous.map((d) => [d.id, d]))
  return next.map((d) => {
    const o = old.get(d.id)
    return o && JSON.stringify(o) === JSON.stringify(d) ? o : d
  })
}
