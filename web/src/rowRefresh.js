import { rowsToShow } from './listQuery.js'

// The menu depends on every command. A confirmation only needs permission to delete this Download.
export function popupAvailable(popup, download, pageUrl) {
  if (!popup || popup.id !== download.id) return false
  if (popup.type === 'delete' || popup.type === 'rename') {
    const action = popup.type === 'rename' ? 'rename-file' : 'delete'
    return popup.filePath === download.filePath && (download.actions?.includes(action) ?? false)
  }
  return popup.permissions === menuPermissions(download, pageUrl)
}

export function menuPermissions(download, pageUrl) {
  return JSON.stringify([download.actions, pageUrl, download.playUrl, download.watchedAt, download.resumeSeconds > 0,
    download.fileAvailable, download.filePath])
}

// Only called when a refresh actually removed the focused control.
export function focusAfterRefresh(id, previous, current) {
  const remaining = new Set([...current.running, ...current.items].map(d => d.id))
  if (remaining.has(id)) return id
  const rows = rowsToShow(previous.running, previous.items)
  const index = rows.findIndex(d => d.id === id)
  if (index < 0) return null
  for (let i = index + 1; i < rows.length; i++) {
    if (remaining.has(rows[i].id)) return rows[i].id
  }
  return null
}
