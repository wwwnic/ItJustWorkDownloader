import { test } from 'node:test'
import assert from 'node:assert/strict'
import { applyTheme, followPanelTheme, themeOf } from './theme.js'

test('a known theme is kept, anything else follows the system', () => {
  assert.equal(themeOf('dark'), 'dark')
  assert.equal(themeOf('light'), 'light')
  assert.equal(themeOf('system'), 'system')
  assert.equal(themeOf('__DM_THEME__'), 'system') // the page outside the App (vite dev)
  assert.equal(themeOf(undefined), 'system')
})

test('applyTheme sets data-theme; no value (an older App) changes nothing', () => {
  const root = { dataset: { theme: 'dark' } }
  applyTheme(undefined, root)
  assert.equal(root.dataset.theme, 'dark')
  applyTheme('light', root)
  assert.equal(root.dataset.theme, 'light')
  applyTheme('blue', root)
  assert.equal(root.dataset.theme, 'system')
})

test('followPanelTheme: only the parent, only dm-theme', () => {
  const listeners = []
  const parent = {}
  const win = { parent, document: { documentElement: { dataset: { theme: 'system' } } }, addEventListener: (_, f) => listeners.push(f) }
  followPanelTheme(win)
  listeners[0]({ source: {}, data: { type: 'dm-theme', theme: 'dark' } })
  assert.equal(win.document.documentElement.dataset.theme, 'system')
  listeners[0]({ source: parent, data: { type: 'other', theme: 'dark' } })
  assert.equal(win.document.documentElement.dataset.theme, 'system')
  listeners[0]({ source: parent, data: { type: 'dm-theme', theme: 'dark' } })
  assert.equal(win.document.documentElement.dataset.theme, 'dark')
})
