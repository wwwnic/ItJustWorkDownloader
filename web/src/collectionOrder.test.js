import test from 'node:test'
import assert from 'node:assert/strict'
import { collectionTree, dropPosition, placement } from './collectionOrder.js'

const series = { id: 1, isFolder: true, name: 'Series', pinned: false }
const music = { id: 2, name: 'Music', pinned: false }
const books = { id: 3, name: 'Books', pinned: false }
const second = { id: 4, name: 'Season 2', parentId: 1, pinned: false }
const first = { id: 5, name: 'Season 1', parentId: 1, pinned: false }
const items = [series, music, books, second, first]

test('search shows matching children under their folder and preserves manual order', () => {
  assert.deepEqual(collectionTree(items, 'Series')[0].children, [second, first])
  assert.deepEqual(collectionTree(items, 'Season 1'), [{ ...series, children: [first] }])
  assert.deepEqual(collectionTree(items, '').map(c => c.id), [1, 2, 3])
})

test('only the center of a folder accepts a collection inside', () => {
  assert.equal(dropPosition(music, series, .5), 'inside')
  assert.equal(dropPosition(music, series, .1), 'before')
  assert.equal(dropPosition(music, series, .95), 'after')
  assert.equal(dropPosition(music, books, .5), 'after')
  assert.equal(dropPosition(series, first, .5), null)
  assert.equal(dropPosition(series, series, .5), null)
  assert.equal(dropPosition(series, { ...series, id: 8 }, .5), 'after')
})

test('drop uses the next sibling as anchor and never anchors to itself', () => {
  assert.deepEqual(placement(items, books, series, 'after'), { parentId: undefined, pinned: false, beforeId: 2 })
  assert.deepEqual(placement(items, first, second, 'before'), { parentId: 1, pinned: false, beforeId: 4 })
  assert.deepEqual(placement(items, first, second, 'after'), { parentId: 1, pinned: false, beforeId: undefined })
  assert.deepEqual(placement(items, books, series, 'inside'), { parentId: 1, pinned: false })
  assert.deepEqual(placement(items, first, null, 'root'), { parentId: null, pinned: false })
})
