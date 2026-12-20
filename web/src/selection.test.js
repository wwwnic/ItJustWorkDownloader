import { test } from 'node:test'
import assert from 'node:assert/strict'
import { NONE, selectionTarget, staleTarget, bulkTarget, countFor, isSelected, keepShown, refreshedSelection, selectAll, selectRange, selectedCount, toggle } from './selection.js'

test('bulk action counts respect the state filter, unloaded matches and deselected rows', () => {
  const counts = { Downloading: 3, Waiting: 5, Done: 40 }
  const active = ['Downloading', 'Waiting']
  const rows = [{ id: 1, state: 'Waiting' }]
  const selection = toggle(selectAll(), 1)
  assert.equal(countFor(selection, rows, active, counts), 7)
  assert.equal(countFor(selection, rows, active, counts, ['Waiting']), 4)
  assert.equal(countFor(selection, rows, ['Done'], counts, active), 0)
  assert.equal(countFor(selection, rows, ['Done'], counts), 40)
  assert.equal(countFor(selection, [], active, counts), null)
})

test('a pending deletion cannot expand or substitute equally many other matches', () => {
  const selection = toggle(selectAll(), 3)
  const filter = { location: '7' }
  const target = selectionTarget(selection, filter, 110, 42)
  assert.deepEqual(target, { filter, except: [3], expect: 109, expectVersion: 42 })
  assert.equal(staleTarget(target, selection, 110, 42), false)
  assert.equal(staleTarget(target, selection, 111, 43), true)
  assert.equal(staleTarget(target, selection, 110, 44), true)
  assert.equal(staleTarget(target, toggle(selectAll(), 4), 110, 42), true)
  assert.equal(staleTarget(target, NONE, 0, 42), true)
})

test('a filing preview tolerates unrelated writes but still checks the count and exclusions', () => {
  const selection = toggle(selectAll(), 3)
  const target = { ...selectionTarget(selection, { location: '7' }, 110, 42), expectHash: 'snapshot' }
  assert.equal(staleTarget(target, selection, 110, 44), false)
  assert.equal(staleTarget(target, selection, 111, 44), true)
  assert.equal(staleTarget(target, toggle(selectAll(), 4), 110, 44), true)
})

test('explicit targets stay bound to the IDs shown at confirmation', () => {
  const selection = toggle(NONE, 2)
  const target = selectionTarget(selection, {}, 100, 1)
  assert.deepEqual(target, { ids: [2], expect: 1, scope: {} })
  assert.equal(staleTarget(target, selection, 101, 2), false)
  assert.equal(staleTarget(target, toggle(NONE, 3), 100, 1), true)
})

test('toggle ticks and unticks', () => {
  let s = toggle(NONE, 1)
  s = toggle(s, 2)
  s = toggle(s, 1)
  assert.equal(isSelected(s, 1), false)
  assert.equal(isSelected(s, 2), true)
  assert.equal(selectedCount(s, 100), 1)
  assert.deepEqual(bulkTarget(s, { q: 'x' }), { ids: [2] })
})

test('shift range follows the anchor state, in the order shown', () => {
  const order = [10, 9, 8, 7, 6]
  let s = toggle(NONE, 9)
  s = selectRange(s, 6, order)
  assert.deepEqual(order.filter((id) => isSelected(s, id)), [9, 8, 7, 6])
  s = toggle(s, 8) // untick: anchor now unticked
  s = selectRange(s, 6, order)
  assert.deepEqual(order.filter((id) => isSelected(s, id)), [9])
  assert.equal(isSelected(selectRange(NONE, 7, order), 7), true) // no anchor: a toggle
})

test('all results minus the rows unticked since', () => {
  let s = selectAll()
  s = toggle(s, 3)
  assert.equal(isSelected(s, 3), false)
  assert.equal(isSelected(s, 999), true) // not loaded yet, still selected
  assert.equal(selectedCount(s, 30), 29)
  assert.deepEqual(bulkTarget(s, { q: 'show' }), { filter: { q: 'show' }, except: [3] })
  assert.equal(countFor(s, [], ['Done']), null)
})

test('action counts on ticked rows', () => {
  const rows = [{ id: 1, state: 'Done' }, { id: 2, state: 'Failed' }, { id: 3, state: 'Done' }]
  const s = toggle(toggle(NONE, 1), 2)
  assert.equal(countFor(s, rows, ['Done']), 1)
  assert.equal(countFor(s, rows, ['Paused']), 0)
})

test('rows that left the view leave the Selection', () => {
  const ticked = toggle(toggle(NONE, 1), 2)
  assert.equal(keepShown(ticked, [1, 2, 3]), ticked)
  const kept = keepShown(ticked, [2, 3])
  assert.deepEqual([...kept.ids], [2])
  const all = toggle(selectAll(), 5)
  assert.equal(selectedCount(keepShown(all, [1, 2], 2), 2), 2)
})

test('a running-only refresh invalidates a pending action when the last download leaves its collection', () => {
  const ticked = toggle(NONE, 7)
  const scope = { location: '3', state: ['Waiting'] }
  const target = selectionTarget(ticked, scope, 1, 8)
  assert.deepEqual(target, { ids: [7], expect: 1, scope })
  const empty = { running: [], items: [], total: 0, next: null }
  const selection = refreshedSelection(ticked, empty)
  assert.equal(selectedCount(selection, 0), 0)
  assert.equal(staleTarget(target, selection, 0, 9), true)
  assert.equal(refreshedSelection(selectAll(), empty), NONE)
})

test('an excluded running download finishing beyond the loaded pages cannot be silently selected', () => {
  const all = toggle(selectAll(), 101)
  const target = selectionTarget(all, {}, 101, 1)
  const items = Array.from({ length: 50 }, (_, i) => ({ id: i + 1 }))
  const view = { running: [{ id: 101 }], items, total: 101, next: 'cursor' }
  assert.equal(refreshedSelection(all, view), all)
  const selection = refreshedSelection(all, { ...view, running: [] })
  assert.equal(selection.review, true)
  assert.equal(selectedCount(selection, 101), 0)
  assert.equal(isSelected(selection, 101), false)
  assert.equal(staleTarget(target, selection, 101, 2), true)
})
