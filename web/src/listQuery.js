// The Download List's Search and quick filters, and what the page asks the App for (pure: tested with node --test).
//
// A filter is { tags, q, state, date, sort }:
//   tags  Search tags: words kept with Enter, shown as round tags with an x (every one must match)
//   q     the text still being typed ('' = none); it searches too, live
//   state 'all' | 'running' | a Download state   (Running = Downloading + Waiting)
//   date  'any' | 'today' | '7d' | '30d' | 'year'
// A site is found by typing its name (the search text holds title, file name and site).
//   sort  'newest' | 'name'   (the order of the rows below the Running block; not a filter: Clear keeps it)

export const STATES = [
  { value: 'all', label: 'All' },
  { value: 'running', label: 'Running' },
  { value: 'Downloading', label: 'Downloading' },
  { value: 'Waiting', label: 'Waiting' },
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

export const EMPTY_FILTER = Object.freeze({ tags: Object.freeze([]), q: '', state: 'all', date: 'any', sort: 'newest' })

/** The App matches at most this many words, and takes a search of at most this many characters. */
export const MAX_WORDS = 10
export const MAX_SEARCH = 500

/** The words the App will match (it treats every symbol as a space). */
export function wordsOf(text) {
  return text.toLowerCase().split(/[^\p{L}\p{N}]+/u).filter(Boolean)
}

/** How many distinct words a search holds (tags and typed text together). */
export function wordCount(f) {
  return new Set(wordsOf([...f.tags, f.q].join(' '))).size
}

/** Everything searched: the tags, then the text being typed (cut to what the App takes). */
export function searchText(f) {
  return [...f.tags, f.q].map((t) => t.trim()).filter(Boolean).join(' ').slice(0, MAX_SEARCH)
}

/** True when the search holds more than the App matches (the page says only the first 10 words count). */
export function tooLong(f) {
  return wordCount(f) > MAX_WORDS || [...f.tags, f.q].join(' ').trim().length > MAX_SEARCH
}

/** Enter: the typed text becomes a tag (not twice) and the box empties; refused, text kept, if it goes past the limits. */
export function addTag(f, text = f.q) {
  const tag = text.trim().replace(/\s+/g, ' ')
  const known = f.tags.some((t) => t.toLowerCase() === tag.toLowerCase())
  if (!tag || known) return { ...f, q: '' }
  const next = { ...f, tags: [...f.tags, tag], q: '' }
  return tooLong(next) ? { ...f, q: text } : next
}

/** The x on a tag (index), or Backspace in an empty box (the last tag). */
export function removeTag(f, index = f.tags.length - 1) {
  if (index < 0 || index >= f.tags.length) return f
  return { ...f, tags: f.tags.filter((_, i) => i !== index) }
}

const stateValues = new Set(STATES.map((s) => s.value))

export function summaryScope(filter) {
  return viewQuery({ ...filter, state: 'all', sort: 'newest' })
}
const dateValues = new Set(DATES.map((d) => d.value))

/** No search and no filter, in the same order as `f` (what Clear shows). */
export function cleared(f) {
  return { ...EMPTY_FILTER, sort: f.sort, ...locationFilter(f) }
}

function locationFilter(f) {
  return f.location ? { location: f.location } : {}
}

export function atLocation(f, location, state = 'all') {
  if (state === 'progress') return { ...EMPTY_FILTER, sort: f.sort, watched: 'progress' }
  if (state === 'unwatched') return { ...EMPTY_FILTER, sort: f.sort, watched: false }
  return { ...EMPTY_FILTER, sort: f.sort, state: location ? 'all' : state, ...locationFilter({ location }) }
}

export function navigationEntry({ location, state, watched }) {
  if (!location && watched === 'progress') return 'progress'
  if (!location && watched === false) return 'unwatched'
  return location || (state === 'running' ? 'all' : state ?? 'all')
}

export function stateTotals(counts) {
  if (!counts) return {}
  const running = statesFor('running').reduce((sum, state) => sum + counts[state], 0)
  const all = Object.values(counts).reduce((sum, count) => sum + count, 0)
  return { ...counts, running, all }
}

const fold = text => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase()

export function matchingCollections(collections, query) {
  const words = fold(query.trim()).split(/\s+/)
  return collections.filter(c => {
    const name = fold(c.name)
    return words.every(word => name.includes(word))
  }).sort((a, b) => Number(b.pinned) - Number(a.pinned) || a.name.localeCompare(b.name))
}

/** True when the filter shows the whole list (no search, no filter). */
export function isEmptyFilter(f) {
  return f.watched == null && !searchText(f) && f.state === 'all' && f.date === 'any'
}

/** The filter kept in the page's address (?tag=&tag=&q=&state=&date=&sort=); unknown values fall back to the defaults. */
export function filterFromParams(params) {
  const p = params instanceof URLSearchParams ? params : new URLSearchParams(params ?? '')
  // Only omission means All downloads. Preserve invalid scopes through Clear and reload.
  const locations = p.getAll('location')
  // Collection IDs are positive Int64 values. Compare equal-length strings to avoid rounding.
  const [value] = locations
  const validId = /^[1-9][0-9]{0,18}$/.test(value) && (value.length < 19 || value <= '9223372036854775807')
  const location = locations.length === 0 ? undefined
    : locations.length === 1 && (value === 'uncategorized' || validId) ? value : 'invalid'
  const state = p.get('state') ?? 'all'
  const date = p.get('date') ?? 'any'
  let f = { ...EMPTY_FILTER }
  for (const t of p.getAll('tag')) f = addTag(f, t)
  return {
    tags: f.tags,
    ...(p.get('watched') === 'progress' ? { watched: 'progress' } : {}),
    ...(['true', 'false'].includes(p.get('watched')) ? { watched: p.get('watched') === 'true' } : {}),
    ...locationFilter({ location }),
    q: (p.get('q') ?? '').slice(0, 500),
    state: stateValues.has(state) ? state : 'all',
    date: dateValues.has(date) ? date : 'any',
    sort: p.get('sort') === 'name' ? 'name' : 'newest',
  }
}

/** The address form of a filter: only what differs from the defaults, so an empty filter is ''. */
export function filterToParams(f) {
  const p = new URLSearchParams()
  if (f.location) p.set('location', f.location)
  if (f.watched != null) p.set('watched', f.watched)
  for (const t of f.tags) p.append('tag', t)
  if (f.q.trim()) p.set('q', f.q)
  if (f.state !== 'all') p.set('state', f.state)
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

/** Pin the date boundary for the lifetime of a view, including paging and bulk actions. */
export function resolveDate(filter, now = new Date()) {
  const since = sinceFor(filter.date, now)
  return since === filter.since ? filter : { ...filter, since }
}

/** The App's state names for a state choice ([] = all states). */
export function statesFor(state) {
  if (state === 'running') return ['Downloading', 'Waiting']
  return state === 'all' ? [] : [state]
}

/** Query string for the App's view endpoints (q, state, since, sort), plus extra parameters. */
export function viewQuery(f, extra = {}, now = new Date()) {
  const p = new URLSearchParams()
  if (f.location) p.set('location', f.location)
  if (f.watched != null) p.set('watched', f.watched)
  const q = searchText(f)
  if (q) p.set('q', q)
  for (const s of statesFor(f.state)) p.append('state', s)
  const since = f.since ?? sinceFor(f.date, now)
  if (since) p.set('since', since)
  if (f.sort === 'name') p.set('sort', 'name')
  for (const [k, v] of Object.entries(extra)) if (v != null) p.set(k, String(v))
  const s = p.toString()
  return s ? `?${s}` : ''
}

/** The filter as a bulk body's "filter" (same meaning as the view's parameters). */
export function bulkFilter(f, now = new Date()) {
  return { ...locationFilter(f), ...(f.watched === 'progress' ? { inProgress: true } : f.watched == null ? {} : { watched: f.watched }), q: searchText(f) || null, state: statesFor(f.state), site: null, since: f.since ?? sinceFor(f.date, now) }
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
