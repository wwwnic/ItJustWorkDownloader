import { test } from 'node:test'
import assert from 'node:assert/strict'
import {
  EMPTY_FILTER, MAX_WORDS, addTag, tooLong, wordCount, appendPage, bulkFilter, cleared, removeTag, searchText, filterFromParams, filterToParams, isEmptyFilter, keepUnchanged, needsRefresh,
  atLocation, matchingCollections, navigationEntry, rowsToShow, resolveDate, sinceFor, stateTotals, summaryScope, viewQuery,
} from './listQuery.js'

test('Downloads navigation resets the scope and keeps the sort, while local filters keep the location highlighted', () => {
  const filter = { location: '12', q: 'scales', tags: ['lesson'], state: 'Failed', date: 'today', sort: 'name' }
  assert.equal(navigationEntry(filter), '12')
  assert.equal(navigationEntry({ ...filter, location: 'uncategorized' }), 'uncategorized')
  for (const state of ['all', 'Downloading', 'Waiting', 'Paused', 'Done', 'Failed']) {
    const global = atLocation(filter, '', state)
    assert.deepEqual(global, { ...EMPTY_FILTER, state, sort: 'name' })
    assert.equal(navigationEntry(global), state)
    assert.equal(atLocation(global, '12').state, 'all')
  }
  assert.equal(navigationEntry({ state: 'running' }), 'all')
})

test('library and scoped totals each count every download once', () => {
  const counts = { Downloading: 3, Waiting: 2, Paused: 1, Done: 240, Failed: 2 }
  assert.deepEqual(stateTotals(counts), { ...counts, all: 248, running: 5 })
  const scoped = { Downloading: 2, Waiting: 1, Paused: 1, Done: 13, Failed: 1 }
  assert.deepEqual(stateTotals(scoped), { ...scoped, all: 18, running: 3 })
  assert.deepEqual(stateTotals(null), {})
})

test('date rollover changes the summary scope and keeps bulk actions aligned with loaded pages', () => {
  const before = new Date(2026, 1, 4, 23, 59)
  const after = new Date(2026, 1, 5, 0, 1)
  const view = resolveDate({ ...EMPTY_FILTER, date: 'today' }, before)
  assert.equal(resolveDate(view, before), view)
  assert.equal(bulkFilter(view, after).since, sinceFor('today', before))
  assert.equal(new URLSearchParams(viewQuery(view, {}, after)).get('since'), bulkFilter(view, after).since)
  const next = resolveDate(view, after)
  assert.notEqual(summaryScope(view), summaryScope(next))
  assert.equal(bulkFilter(next).since, sinceFor('today', after))
  assert.equal(resolveDate({ ...next, date: 'any' }).since, null)
})

test('individual running states survive reload and target the same rows in Select all', () => {
  const scope = { ...EMPTY_FILTER, q: 'piano', tags: ['lesson'], location: '7', date: 'today' }
  for (const state of ['Downloading', 'Waiting']) {
    const chosen = { ...scope, state, sort: 'name' }
    assert.deepEqual(filterFromParams(filterToParams(chosen)), chosen)
    assert.deepEqual(new URLSearchParams(viewQuery(chosen)).getAll('state'), [state])
    assert.deepEqual(bulkFilter(chosen).state, [state])
    assert.equal(summaryScope(chosen), summaryScope(scope))
    for (const change of [{ q: '' }, { tags: [] }, { location: '' }, { date: 'any' }])
      assert.notEqual(summaryScope(chosen), summaryScope({ ...chosen, ...change }))
  }
})

test('location scopes pages, running and bulk equally and survives Clear and reload', () => {
  for (const location of ['42', '9223372036854775807', 'uncategorized']) {
    const f = { ...EMPTY_FILTER, location, sort: 'name', tags: ['piano'], state: 'Done', date: 'today' }
    assert.deepEqual(filterFromParams(filterToParams(f)), f)
    for (const extra of [{}, { after: 'next' }, { through: 'last' }])
      assert.equal(new URLSearchParams(viewQuery(f, extra)).get('location'), location)
    assert.equal(bulkFilter(f).location, location)
    assert.deepEqual(cleared(f), { ...EMPTY_FILTER, location, sort: 'name' })
    assert.deepEqual(atLocation(f, ''), { ...EMPTY_FILTER, sort: 'name' })
    assert.deepEqual(atLocation(f, '7'), { ...EMPTY_FILTER, location: '7', sort: 'name' })
  }
})

test('empty, repeated and malformed locations never become a broader scope', () => {
  for (const address of ['location', 'location=', 'location=&location=2', 'location=2&location=3', 'location=0', 'location=%20',
    'location=9223372036854775808', 'location=10000000000000000000']) {
    const filter = filterFromParams(address)
    assert.equal(filter.location, 'invalid')
    assert.equal(viewQuery(cleared(filter)), '?location=invalid')
    assert.equal(bulkFilter(filter).location, 'invalid')
    assert.equal(filterToParams(filter), 'location=invalid')
  }
})

test('collection finder matches words ignoring accents and puts pins first', () => {
  const names = [{ name: 'Café lessons', pinned: false }, { name: 'My cafe', pinned: true }, { name: 'Art', pinned: false }]
  assert.deepEqual(matchingCollections(names, 'CAFE'), [names[1], names[0]])
  assert.deepEqual(matchingCollections(names, 'less café'), [names[0]])
  assert.deepEqual(matchingCollections(names, ''), [names[1], names[2], names[0]])
})

test('filter round trip through the address', () => {
  const f = { tags: ['great show', 's01'], q: 'e0', state: 'Done', date: '7d', sort: 'name' }
  assert.deepEqual(filterFromParams(filterToParams(f)), f)
  assert.equal(filterToParams(EMPTY_FILTER), '')
  assert.deepEqual(filterFromParams('state=bogus&date=never'), EMPTY_FILTER)
  assert.ok(isEmptyFilter(filterFromParams('')))
  assert.ok(!isEmptyFilter({ ...EMPTY_FILTER, q: 'x' }))
})

test('the order is kept apart from the filter: Clear keeps it, it is not a match count', () => {
  const byName = { ...EMPTY_FILTER, q: 'show', sort: 'name' }
  assert.deepEqual(cleared(byName), { ...EMPTY_FILTER, sort: 'name' })
  assert.ok(isEmptyFilter(cleared(byName)))
  assert.equal(new URLSearchParams(viewQuery(byName).slice(1)).get('sort'), 'name')
  assert.equal(viewQuery({ ...EMPTY_FILTER, sort: 'newest' }), '')
  assert.equal(filterFromParams('sort=size').sort, 'newest')
  assert.equal('sort' in bulkFilter(byName), false)
})

test('date choices start at local midnight', () => {
  const now = new Date(2026, 11, 13, 15, 30) // Dec 13, 3:30 PM local
  assert.equal(sinceFor('today', now), new Date(2026, 11, 13).toISOString())
  assert.equal(sinceFor('7d', now), new Date(2026, 11, 7).toISOString())
  assert.equal(sinceFor('30d', now), new Date(2026, 10, 14).toISOString())
  assert.equal(sinceFor('year', now), new Date(2026, 0, 1).toISOString())
  assert.equal(sinceFor('any', now), null)
})

test('view query: running is Downloading and Waiting, extra parameters added', () => {
  const now = new Date(2026, 11, 13)
  const q = new URLSearchParams(viewQuery({ ...EMPTY_FILTER, tags: ['great show'], q: ' s01 ', state: 'running' }, { after: 'c1', limit: null }, now).slice(1))
  assert.equal(q.get('q'), 'great show s01')
  assert.deepEqual(q.getAll('state'), ['Downloading', 'Waiting'])
  assert.equal(q.has('site'), false)
  assert.equal(q.get('after'), 'c1')
  assert.equal(q.has('limit'), false)
  assert.equal(viewQuery(EMPTY_FILTER), '')
  assert.deepEqual(bulkFilter({ ...EMPTY_FILTER, state: 'Failed' }), { q: null, state: ['Failed'], site: null, since: null })
})

test('refresh only when the version moved', () => {
  assert.equal(needsRefresh(3, 3), false)
  assert.equal(needsRefresh(3, 4), true)
  assert.equal(needsRefresh(null, 4), false)
})

test('rows: running block first, no row twice, pages appended without repeats', () => {
  const r = [{ id: 5 }], items = [{ id: 5 }, { id: 4 }, { id: 3 }]
  assert.deepEqual(rowsToShow(r, items).map((d) => d.id), [5, 4, 3])
  assert.deepEqual(appendPage(items, [{ id: 3 }, { id: 2 }]).map((d) => d.id), [5, 4, 3, 2])
})

test('unchanged rows keep their object so they are not redrawn', () => {
  const a = { id: 1, state: 'Done' }, b = { id: 2, progressPercent: 10 }
  const next = keepUnchanged([a, b], [{ id: 1, state: 'Done' }, { id: 2, progressPercent: 20 }])
  assert.equal(next[0], a)
  assert.notEqual(next[1], b)
})

test('Search tags: Enter keeps the text as a tag, x or Backspace removes one', () => {
  let f = { ...EMPTY_FILTER, q: '  great   show ' }
  f = addTag(f)
  assert.deepEqual(f.tags, ['great show'])
  assert.equal(f.q, '')
  f = addTag({ ...f, q: 'S01' })
  f = addTag({ ...f, q: 'GREAT SHOW' }) // already there: not twice, the box still empties
  assert.deepEqual(f.tags, ['great show', 'S01'])
  assert.equal(f.q, '')
  assert.equal(addTag({ ...f, q: '   ' }).tags.length, 2)
  assert.equal(searchText({ ...f, q: 'e0' }), 'great show S01 e0')
  assert.deepEqual(removeTag(f).tags, ['great show'])
  assert.deepEqual(removeTag(f, 0).tags, ['S01'])
  assert.equal(removeTag(EMPTY_FILTER), EMPTY_FILTER)
  assert.ok(!isEmptyFilter(f))
  assert.deepEqual(cleared(f).tags, [])
  // The App matches 10 words: a tag that would go past them is refused and its text stays in the box.
  let many = EMPTY_FILTER
  for (const t of ['great show season one', 'the extended cut 1080p', 'remastered final']) many = addTag(many, t)
  assert.equal(wordCount(many), MAX_WORDS)
  const refused = addTag({ ...many, q: 'e01' })
  assert.equal(refused.tags.length, 3)
  assert.equal(refused.q, 'e01')
  assert.ok(tooLong(refused))
  assert.ok(!tooLong(many))
  const long = 'x'.repeat(120)
  assert.equal(addTag(EMPTY_FILTER, long).tags[0], long) // not cut mid-word
  assert.ok(searchText({ ...EMPTY_FILTER, q: 'y'.repeat(900) }).length <= 500)
  assert.deepEqual(filterFromParams('tag=a&tag=A&tag=b&site=youtube.com').tags, ['a', 'b'])
})

test('watch status survives navigation, counts and bulk actions until cleared', () => {
  const unwatched = atLocation(EMPTY_FILTER, '', 'unwatched')
  assert.equal(navigationEntry(unwatched), 'unwatched')
  for (const watched of [false, true]) {
    const f = { ...EMPTY_FILTER, location: '4', watched }
    assert.equal(isEmptyFilter(f), false)
    assert.deepEqual(filterFromParams(filterToParams(f)), f)
    assert.equal(viewQuery(f), '?location=4&watched=' + watched)
    assert.equal(summaryScope(f), viewQuery(f))
    assert.equal(bulkFilter(f).watched, watched)
    assert.equal(cleared(f).watched, undefined)
  }
})

test('continue watching scopes both the page and bulk actions', () => {
  const f = atLocation(EMPTY_FILTER, '', 'progress')
  assert.equal(navigationEntry(f), 'progress')
  assert.deepEqual(filterFromParams(filterToParams(f)), f)
  assert.equal(viewQuery(f), '?watched=progress')
  assert.equal(bulkFilter(f).inProgress, true)
  assert.equal(bulkFilter(f).watched, undefined)
})
