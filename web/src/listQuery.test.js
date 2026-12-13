import { test } from 'node:test'
import assert from 'node:assert/strict'
import {
  EMPTY_FILTER, MAX_TAGS, addTag, appendPage, bulkFilter, cleared, removeTag, searchText, filterFromParams, filterToParams, isEmptyFilter, keepUnchanged, needsRefresh,
  rowsToShow, sinceFor, viewQuery,
} from './listQuery.js'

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
  let many = EMPTY_FILTER
  for (let i = 0; i < MAX_TAGS + 2; i++) many = addTag(many, `w${i}`)
  assert.equal(many.tags.length, MAX_TAGS)
  assert.equal(addTag({ ...many, q: 'kept' }).q, 'kept') // full: the typed text stays in the box
  assert.deepEqual(filterFromParams('tag=a&tag=A&tag=b&site=youtube.com').tags, ['a', 'b'])
})
