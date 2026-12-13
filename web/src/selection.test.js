import { test } from 'node:test'
import assert from 'node:assert/strict'
import { NONE, bulkTarget, countFor, isSelected, keepShown, selectAll, selectRange, selectedCount, toggle } from './selection.js'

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
  assert.equal(selectedCount(keepShown(all, [1, 2]), 10), 10)
})
