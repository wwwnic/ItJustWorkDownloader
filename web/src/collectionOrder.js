import { matchingCollections } from './listQuery.js'

// The API returns entries in sibling order. Filtering must keep that order.
export function collectionTree(entries, query) {
  const found = new Set(matchingCollections(entries, query).map(c => c.id))
  const children = new Map()
  for (const c of entries) {
    if (!c.parentId || !(found.has(c.id) || found.has(c.parentId))) continue
    if (!children.has(c.parentId)) children.set(c.parentId, [])
    children.get(c.parentId).push(c)
  }
  return entries.filter(c => !c.parentId && (found.has(c.id) || children.has(c.id)))
    .map(c => ({ ...c, children: children.get(c.id) ?? [] }))
}

export function siblings(entries, item) {
  return entries.filter(c => c.parentId == item.parentId && c.pinned === item.pinned)
}

export function dropPosition(item, target, fraction) {
  if (!target || item.id === target.id || (item.isFolder && target.parentId)) return null
  if (!item.isFolder && target.isFolder && fraction >= .2 && fraction <= .8) return 'inside'
  return fraction < .5 ? 'before' : 'after'
}

export function placement(entries, item, target, position) {
  if (position === 'inside') return { parentId: target.id, pinned: item.pinned }
  if (position === 'root') return { parentId: null, pinned: item.pinned }
  const peers = siblings(entries, target).filter(c => c.id !== item.id)
  const index = peers.findIndex(c => c.id === target.id)
  return { parentId: target.parentId, pinned: target.pinned,
    beforeId: peers[index + Number(position === 'after')]?.id }
}
