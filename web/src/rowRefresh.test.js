import { test } from 'node:test'
import assert from 'node:assert/strict'
import { focusAfterRefresh, menuPermissions, popupAvailable } from './rowRefresh.js'

const video = { id: 1, actions: ['pause', 'play', 'delete'], playUrl: null }

test('a new playback link or a state change preserves delete confirmation for the same Download', () => {
  const dialog = { type: 'delete', id: video.id }
  assert.ok(popupAvailable(dialog, { ...video, playUrl: '/play' }))
  assert.ok(popupAvailable(dialog, { ...video, actions: ['resume', 'delete'] }))
  assert.equal(popupAvailable(dialog, { ...video, actions: ['pause'] }), false)
  assert.equal(popupAvailable(dialog, { ...video, id: 2 }), false)
})

test('More actions stays open for speed updates and closes for stale commands', () => {
  const menu = { type: 'menu', id: video.id, permissions: menuPermissions(video) }
  assert.ok(popupAvailable(menu, { ...video, speedBytesPerSecond: 100 }))
  assert.equal(popupAvailable(menu, { ...video, watchedAt: '2026-12-19T16:00:00Z' }), false)
  assert.equal(popupAvailable(menu, { ...video, playUrl: '/play' }), false)
  assert.equal(popupAvailable(menu, { ...video, actions: ['resume', 'delete'] }), false)
})

test('file availability updates the menu and a rename stays bound to its saved path', () => {
  const done = { ...video, state: 'Done', filePath: '/downloads/video.mp4', fileAvailable: true,
    actions: ['open-folder', 'rename-file', 'delete'] }
  const missing = { ...done, fileAvailable: false, actions: ['locate-file', 'delete'] }
  const menu = { type: 'menu', id: done.id, permissions: menuPermissions(done) }
  const rename = { type: 'rename', id: done.id, filePath: done.filePath }
  const remove = { type: 'delete', id: done.id, filePath: done.filePath }
  assert.equal(popupAvailable(menu, missing), false)
  assert.equal(popupAvailable(rename, done), true)
  assert.equal(popupAvailable(rename, missing), false)
  assert.equal(popupAvailable(rename, { ...done, filePath: '/downloads/updated.mp4' }), false)
  assert.equal(popupAvailable(remove, { ...done, filePath: '/downloads/updated.mp4' }), false)
})

function view(running, items = []) {
  return { running: running.map(id => ({ id })), items: items.map(id => ({ id })) }
}

test('focus follows the first surviving successor even when multiple Downloads leave Running', () => {
  const previous = view([1, 2, 3, 4], [5])
  assert.equal(focusAfterRefresh(2, previous, view([3, 4], [5])), 3)
  assert.equal(focusAfterRefresh(2, previous, view([6, 4, 1], [5])), 4)
  assert.equal(focusAfterRefresh(2, previous, view([], [5])), 5)
})

test('focus stays on a moved Download or falls back to the heading when no successor remains', () => {
  const previous = view([1, 2], [3])
  assert.equal(focusAfterRefresh(2, previous, view([1], [3, 2])), 2)
  assert.equal(focusAfterRefresh(2, previous, view([1])), null)
  assert.equal(focusAfterRefresh(2, previous, view([])), null)
})
