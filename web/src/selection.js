// The Selection: Downloads ticked in the list, or "all results" of the current Search and filters minus the ones
// unticked since (pure: tested with node --test). Immutable: every change returns a new selection.
//
//   { all: false, ids: Set }       the ticked rows
//   { all: true, except: Set }     every result, also rows not loaded yet, but these

export const NONE = Object.freeze({ all: false, ids: new Set(), anchor: null })

export function isSelected(sel, id) {
  return sel.all ? !sel.except.has(id) : sel.ids.has(id)
}

/** How many Downloads are selected, given how many results the search has. */
export function selectedCount(sel, total) {
  return sel.all ? Math.max(0, total - sel.except.size) : sel.ids.size
}

export function isEmpty(sel, total) {
  return selectedCount(sel, total) === 0
}

/** Ticks or unticks one row; it becomes the anchor of a later Shift+click. */
export function toggle(sel, id) {
  if (sel.all) {
    const except = new Set(sel.except)
    if (except.has(id)) except.delete(id)
    else except.add(id)
    return { all: true, except, anchor: id }
  }
  const ids = new Set(sel.ids)
  if (ids.has(id)) ids.delete(id)
  else ids.add(id)
  return { all: false, ids, anchor: id }
}

/**
 * Shift+click: every row between the anchor and `id` (in the order shown) takes the state the anchor has.
 * No anchor, or the anchor isn't shown any more: just a toggle.
 */
export function selectRange(sel, id, orderedIds) {
  const from = orderedIds.indexOf(sel.anchor)
  const to = orderedIds.indexOf(id)
  if (sel.anchor == null || from < 0 || to < 0) return toggle(sel, id)
  const [a, b] = from < to ? [from, to] : [to, from]
  const on = isSelected(sel, sel.anchor)
  let next = sel
  for (const rowId of orderedIds.slice(a, b + 1)) {
    if (isSelected(next, rowId) !== on) next = toggle(next, rowId)
  }
  return { ...next, anchor: id }
}

/**
 * After a refresh: ticked rows that left the view (deleted, or no longer matching) leave the Selection, so its
 * count and actions cover only rows the person can see. Same object when nothing left.
 */
export function keepShown(sel, shownIds) {
  const shown = new Set(shownIds)
  const set = sel.all ? sel.except : sel.ids
  if ([...set].every((id) => shown.has(id))) return sel
  const kept = new Set([...set].filter((id) => shown.has(id)))
  return sel.all ? { ...sel, except: kept } : { ...sel, ids: kept }
}

/** Every result of the current Search and filters. */
export function selectAll() {
  return { all: true, except: new Set(), anchor: null }
}

export function clear() {
  return NONE
}

/** The bulk body's target: the ids, or the filter minus the unticked rows. */
export function bulkTarget(sel, filter) {
  return sel.all ? { filter, except: [...sel.except] } : { ids: [...sel.ids] }
}

/**
 * How many selected rows an action applies to, counted on the loaded rows (exact for ticked rows; with "all
 * results" only the loaded ones are known, so the count is null and the App counts).
 */
export function countFor(sel, rows, states) {
  if (sel.all) return null
  return rows.filter((d) => sel.ids.has(d.id) && states.includes(d.state)).length
}
