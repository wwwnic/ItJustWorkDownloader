import { dialogDismiss } from './dialogDismiss.js'
import { useEffect, useRef, useState } from 'react'
import { api } from './api.js'
import { STATES, stateTotals } from './listQuery.js'

import Dropdown from './Dropdown.jsx'
import { collectionTree, siblings } from './collectionOrder.js'
import useCollectionDrag from './useCollectionDrag.js'

const expansionKey = 'dm-expanded-folders'

function moveEntry(item, body) {
  return api('/collections/' + item.id + '/move', { method: 'POST', body })
}

export function CollectionList({ library, currentEntry, globalCounts, open, manage, create, docked, dismiss, changed }) {
  const [query, setQuery] = useState('')
  const [expanded, setExpanded] = useState(() => {
    try { return new Set(JSON.parse(localStorage.getItem(expansionKey))) }
    catch { return new Set() }
  })
  const [error, setError] = useState('')
  const [saving, setSaving] = useState(false)
  const entries = library.collections
  const matches = collectionTree(entries, query)
  const tree = useRef(null)
  useEffect(() => { tree.current.scrollTop = 0 }, [query])
  const totals = stateTotals(globalCounts)
  const dismissLabel = docked ? 'Collapse sidebar' : 'Close sidebar'

  function toggle(id, show) {
    const next = new Set(expanded)
    if (show) next.add(id)
    else next.delete(id)
    setExpanded(next)
    try { localStorage.setItem(expansionKey, JSON.stringify([...next])) } catch {}
  }

  const activeParent = entries.find(c => String(c.id) === currentEntry)?.parentId
  useEffect(() => {
    if (activeParent) toggle(activeParent, true)
  }, [activeParent, currentEntry])

  async function move(item, body) {
    setSaving(true)
    setError('')
    try {
      await moveEntry(item, body)
      if (body.parentId) toggle(body.parentId, true)
    } catch (e) {
      setError(e.message)
    } finally {
      changed()
      setSaving(false)
    }
  }

  const { drag, grip } = useCollectionDrag(entries, id => toggle(id, true), move, manage)

  function entry(id, name, count, select, item) {
    const folder = item?.isFolder
    const visible = folder && (!!query.trim() || expanded.has(item.id))
    const drop = item && drag?.target?.id === item.id ? drag.position : undefined
    return (
      <div key={id}>
        <div className="collection-entry"
          data-entry={item?.id} data-drop={drop}
          data-active-parent={folder && !visible && activeParent === item.id || undefined}>
          {item && <button type="button" className="grip" title="Drag to move or click for options" aria-label={'Move ' + name}
            disabled={saving} {...grip(item)} onClick={e => { if (!e.detail) manage(item) }}>
            <svg width="12" height="18" aria-hidden="true" fill="currentColor">
              {[4, 9, 14].map(y => <g key={y}><circle cx="3.5" cy={y} r="1.5"/><circle cx="8.5" cy={y} r="1.5"/></g>)}
            </svg>
          </button>}
          {folder && <button className="folder-toggle" aria-label={(visible ? 'Collapse ' : 'Expand ') + name}
            disabled={!!query.trim()} aria-expanded={visible} onClick={() => toggle(item.id, !visible)}>
            <svg width="30" height="16" viewBox="0 0 44 24" aria-hidden="true" fill="none"
              stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
              <path className="chevron" d="M5 7l5 5-5 5" />
              <path d="M20 5h8l2 3h12v12H20Z" stroke="var(--accent)" />
            </svg>
          </button>}
          <button type="button" className="entry-name" aria-current={id === currentEntry ? 'page' : undefined} onClick={select}>
            <span title={name}>{item?.parentId && item.pinned ? '★ ' : ''}{name}</span>
            <small title={item && item.unwatchedCount != null ? item.unwatchedCount + ' unwatched / ' + count + ' total' : undefined}>
              {item?.unwatchedCount != null && <span className="watched">{item.unwatchedCount.toLocaleString()} / </span>}
              {count?.toLocaleString() ?? '…'}</small>
          </button>
          {item && <button type="button" className="entry-menu" aria-label={'Manage ' + name} onClick={() => manage(item)}>⋯</button>}
        </div>
        {visible && item.children.length > 0 && <div className="folder-children">{item.children.map(row)}</div>}
      </div>
    )
  }

  function row(item) {
    return entry(String(item.id), item.name, item.count, () => open(String(item.id)), item)
  }

  return (
    <nav className="collection-list" aria-label="Downloads and collections">
      <section aria-label="Downloads">
        <div className="collection-heading">
          <strong>Downloads</strong>
          <button type="button" aria-label={dismissLabel} title={dismissLabel} onClick={dismiss}>{docked ? '«' : '×'}</button>
        </div>
        {entry('all', 'All downloads', totals.all, () => open(''))}
        {entry('progress', 'Continue watching', library.inProgressCount, () => open('', null, 'progress'))}
        {entry('unwatched', 'Unwatched', library.unwatchedCount, () => open('', null, 'unwatched'))}
        {STATES.filter(({ value }) => value !== 'all' && value !== 'running').map(({ value, label }) =>
          entry(value, label, totals[value], () => open('', null, value)))}
        {entry('uncategorized', 'Uncategorized', library.uncategorized, () => open('uncategorized'))}
      </section>
      <div className="collection-heading">
        <strong>Collections</strong>
        <Dropdown label="＋" title="Create collection or folder">
          <button onClick={() => create(false)}>New collection</button>
          <button onClick={() => create(true)}>New folder</button>
        </Dropdown>
      </div>
      <label className="collection-search">
        <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
          <circle cx="10" cy="10" r="7" /><path d="m15 15 6 6" />
        </svg>
        <input type="search" placeholder="Find collection" aria-label="Find collection" value={query} onChange={e => setQuery(e.target.value)} />
      </label>
      <div className="collection-tree" ref={tree}>
        {[true, false].map(pinned => {
          const group = matches.filter(c => c.pinned === pinned)
          return group.length > 0 && <section key={String(pinned)}>
            {pinned && <h3>Pinned</h3>}
            {group.map(row)}
          </section>
        })}
        {error && <small role="alert" className="error">{error}</small>}
        {drag && <>
          <div className="root-drop" data-drop={drag.position === 'root' ? 'inside' : undefined}>Move to top level</div>
          <div className="drag-label" style={{ left: drag.x + 12, top: drag.y + 10 }}>{drag.item.name}</div>
        </>}
        {!matches.length && <small>{query ? 'No matching collections' : 'Group downloads to find them again.'}</small>}
      </div>
    </nav>
  )
}

export function changeMembership(action, target, { sourceId, destinationId, destinationName }) {
  return api('/downloads/bulk', {
    method: 'POST', body: { ...target, action: action + '-collection', sourceId, destinationId, destinationName },
  })
}

const verbs = { 'add-to': 'Add to collection', 'move-to': 'Move to', 'remove-from': 'Remove from collection' }

// A single modal for both the sidebar and compact chooser. Keep the original target
// and expected count while the user picks a destination, even if polling updates the list.
export function CollectionDialog({ request, liveRow, library, location,
  close, open, changed, filed, stale, saveDraft }) {
  const dialog = useRef(null)
  const [mode, setMode] = useState(request.mode)
  const selected = request.collection
  const [name, setName] = useState(request.collection?.name ?? '')
  const [query, setQuery] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState(null)
  const { source, target, choose } = request
  const row = liveRow ?? request.row
  const suggested = mode === 'add-to' && library.collections.find(c => c.id === request.suggestedId)
  const current = library.collections.find(c => c.id === selected?.id) ?? selected
  const folder = mode !== 'create-child' && !!(selected?.isFolder || request.isFolder)
  const kind = folder ? 'folder' : 'collection'
  const [parentId, setParentId] = useState(selected?.parentId ?? request.parentId ?? null)
  const folders = library.collections.filter(c => c.isFolder)
  const peers = current ? siblings(library.collections, current) : []
  const index = peers.findIndex(c => c.id === current?.id)
  const destinations = collectionTree(library.collections, query)
    .flatMap(c => c.isFolder ? c.children.map(child => ({ ...child, path: c.name + ' / ' + child.name })) : [c])
    .filter(c => c.id !== source?.id)
  const memberships = library.collections.filter(c => row?.collectionIds?.includes(c.id))
  const conflict = error?.code === 'collection_exists' && library.collections.find(c => !c.isFolder && !folder && c.id === error.id)
  const picking = ['add-to', 'move-to', 'choose'].includes(mode)
  const [creating, setCreating] = useState(false)
  const review = request.previewError || stale || error?.code === 'changed'

  function dismiss() {
    if (review && creating && request.fromSelection) saveDraft(name)
    close()
  }

  useEffect(() => {
    const el = dialog.current
    el.showModal()
    return () => el.close()
  }, [])

  async function run(work) {
    if (review) return
    setBusy(true)
    setError(null)
    try {
      await work()
    } catch (e) {
      setError(e)
      changed()
    } finally {
      setBusy(false)
    }
  }

  async function useDestination(c) {
    if (choose) {
      choose(c)
      close()
    } else if (mode === 'create' || mode === 'create-child') {
      open(String(c.id))
    } else {
      const result = await changeMembership(mode, target, { sourceId: mode === 'add-to' ? undefined : source.id, destinationId: c?.id })
      filed(mode, result, c ?? source)
    }
  }

  async function saveName() {
    if (mode === 'manage') return update({ name: name.trim() })
    if (target) {
      const destinationName = name.trim()
      const result = await changeMembership(mode, target, { sourceId: mode === 'move-to' ? source.id : undefined, destinationName })
      filed(mode, result, { id: result.destinationId, name: destinationName })
      return
    }
    const c = await api('/collections', { method: 'POST', body: { name: name.trim(), isFolder: folder, parentId } })
    changed()
    setCreating(false)
    await useDestination(c)
  }

  async function update(body) {
    await api('/collections/' + current.id, { method: body ? 'PATCH' : 'DELETE', body })
    changed()
    if (!body && String(current.id) === location) open('')
    else close()
  }

  async function move(beforeId, destination = current.parentId) {
    await moveEntry(current, { beforeId, parentId: destination, pinned: current.pinned })
    changed()
    close()
  }

  const title = verbs[mode] ?? ({ 'create-child': 'New collection', create: 'New ' + kind, manage: 'Manage ' + kind,
    delete: 'Delete ' + kind, choose: 'Choose collection', row: 'Collections' })[mode]

  return (
    <dialog {...dialogDismiss} ref={dialog} className="url-dialog collection-dialog" aria-label={title}
      onCancel={e => { e.preventDefault(); if (!busy) dismiss() }}>
      <div className="collection-heading">
        <h2>{title}</h2>
        <button type="button" disabled={busy} aria-label="Close" onClick={dismiss}>×</button>
      </div>
      {request.previewing && <p role="status">Checking selection...</p>}
      {review && !busy && <>
        <p role="alert">{request.previewError || (error?.code === 'changed' ? error.message : 'The selection changed. Review it before continuing.')}</p>
        <button onClick={dismiss}>Review selection</button>
      </>}
      <fieldset disabled={busy || request.previewing || !!review}>
        {mode === 'row' && <>
          <strong>{row.title}</strong>
          {memberships.length === 0 && <small>Uncategorized</small>}
          {memberships.map(c => <button key={c.id} className="link" onClick={() => open(String(c.id))}>{c.name}</button>)}
          <button onClick={() => setMode('add-to')}>Add to collection</button>
          {source && <>
            <button onClick={() => setMode('move-to')}>Move to…</button>
            <button onClick={() => setMode('remove-from')}>Remove from collection</button>
          </>}
        </>}
        {target && mode !== 'row' && <small>{target.expect} selected{source && mode !== 'add-to' ? ' in ' + source.name : ''}</small>}
        {mode === 'remove-from' && <>
          <p>These downloads will stay in All downloads and any other collections. Their files will stay on disk.</p>
          <button onClick={() => run(() => useDestination(null))}>Remove from collection</button>
        </>}
        {picking && !creating && <>
          {suggested && <button autoFocus onClick={() => run(() => useDestination(suggested))}>
            Add to “{suggested.name}”
          </button>}
          <input type="search" autoFocus={!suggested} aria-label="Find collection" placeholder="Find collection" value={query} onChange={e => setQuery(e.target.value)} />
          <div className="destinations">
            {choose && <button onClick={() => run(() => useDestination(null))}>None</button>}
            {destinations.map(c => <button key={c.id} onClick={() => run(() => useDestination(c))}>
              {c.pinned && '★ '}{c.path ?? c.name} <small>{c.count}</small>
            </button>)}
            {!destinations.length && query && <small>No matching collections</small>}
          </div>
          <button onClick={() => { setName(query || request.draft || ''); setCreating(true); setError(null) }}>+ New collection</button>
        </>}
        {(creating || mode === 'create' || mode === 'manage') && <>
          <form onSubmit={e => { e.preventDefault(); if (name.trim()) run(saveName) }}>
            <label>{folder ? 'Folder' : 'Collection'} name
              <input autoFocus required value={name} onChange={e => { setName(e.target.value); setError(null) }} />
            </label>
            <button type="submit" disabled={!name.trim() || (mode === 'manage' && name.trim() === current.name)}>
              {mode === 'manage' ? 'Rename' : mode === 'add-to' ? 'Create and add' : mode === 'move-to' ? 'Create and move' : 'Create ' + kind}
            </button>
          </form>
          {!folder && !target && <div className="move-destination">
            <label>{mode === 'manage' ? 'Move to' : 'Folder'}
              <select value={parentId ?? ''} onChange={e => setParentId(Number(e.target.value) || null)}>
                <option value="">Top level</option>
                {folders.map(f => <option key={f.id} value={f.id}>{f.name}</option>)}
              </select>
            </label>
            {mode === 'manage' && <button disabled={parentId === (current.parentId ?? null)}
              onClick={() => run(() => move(undefined, parentId))}>Move</button>}
          </div>}
          {creating && mode !== 'create-child' && <button className="link" onClick={() => { setCreating(false); setError(null) }}>Choose existing</button>}
          {mode === 'manage' && <>
            {folder && <button onClick={() => {
              setMode('create-child')
              setCreating(true)
              setName('')
              setParentId(current.id)
            }}>New collection inside</button>}
            <div className="move-steps">
              <button disabled={index <= 0} onClick={() => run(() => move(peers[index - 1].id))}>↑ Move up</button>
              <button disabled={index < 0 || index === peers.length - 1} onClick={() => run(() => move(peers[index + 2]?.id))}>↓ Move down</button>
            </div>
            <button onClick={() => run(() => update({ pinned: !current.pinned }))}>{current.pinned ? 'Unpin' : 'Pin'}</button>
            <button className="danger" onClick={() => { setMode('delete'); setError(null) }}>Delete {kind}…</button>
          </>}
        </>}
        {mode === 'delete' && <>
          <p>Delete “{current.name}”? {folder ? 'Its collections will move to the top level. All downloads and files will stay in place.' :
            'All ' + current.count + ' downloads will stay in All downloads. Their files will stay on disk.'}</p>
          <button className="danger" onClick={() => run(() => update(null))}>Delete {kind}</button>
        </>}
        {error && !review && <div role="alert" className="error">{error.message}</div>}
        {conflict && mode === 'manage' &&
          <button onClick={() => open(String(conflict.id))}>Open existing “{conflict.name}”</button>}
        {conflict && conflict.id !== source?.id && mode !== 'manage' &&
          <button onClick={() => run(() => useDestination(conflict))}>Use existing “{conflict.name}”</button>}
      </fieldset>
    </dialog>
  )
}
