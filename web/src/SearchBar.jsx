// Search box and quick filters above the Download List. The list follows the box as you type (250 ms after the
// last key). Enter keeps the text as a Search tag (a round tag with an x); every tag must match, so "great show"
// then "s01" finds that season. The x, or Backspace in an empty box, removes a tag; Escape empties the box, then
// removes the tags. "/" focuses the box when no field has the focus. A site is found by typing its name.

import { useEffect, useRef, useState } from 'react'
import { DATES, MAX_WORDS, SORTS, addTag, removeTag, tooLong } from './listQuery.js'

export function DateSort({ filter, onChange }) {
  return (
    <div className="selects">
      <select aria-label="Watch status" value={String(filter.watched ?? '')}
        onChange={e => onChange({ ...filter, watched: e.target.value === 'progress' ? 'progress' : e.target.value === '' ? undefined : e.target.value === 'true' })}>
        <option value="">Any watch status</option>
        <option value="false">Unwatched</option>
        <option value="progress">In progress</option>
        <option value="true">Watched</option>
      </select>
      <select value={filter.date} aria-label="Date" onChange={(e) => onChange({ ...filter, date: e.target.value })}>
        {DATES.map((d) => <option key={d.value} value={d.value}>{d.label}</option>)}
      </select>
      <select value={filter.sort} aria-label="Order" onChange={(e) => onChange({ ...filter, sort: e.target.value })}>
        {SORTS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
      </select>
    </div>
  )
}

const TYPING_MS = 250

export default function SearchBar({ filter, onChange, scope, box, compact }) {
  const [text, setText] = useState(filter.q)
  const timer = useRef(null)
  const latest = useRef(filter) // the filter when the timer fires, not when the key was pressed
  latest.current = filter

  // The filter can change from outside (Clear): show it, and drop a search still waiting to run.
  useEffect(() => { clearTimeout(timer.current); setText(filter.q) }, [filter.q])

  useEffect(() => {
    function onKey(e) {
      const t = e.target
      const typing = t instanceof HTMLElement && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName))
      if (e.key === '/' && !typing && !e.ctrlKey && !e.metaKey && !e.altKey) {
        e.preventDefault()
        box.current?.focus()
      }
    }
    window.addEventListener('keydown', onKey)
    return () => { window.removeEventListener('keydown', onKey); clearTimeout(timer.current) }
  }, [])

  function type(value) {
    setText(value)
    clearTimeout(timer.current)
    timer.current = setTimeout(() => onChange({ ...latest.current, q: value }), TYPING_MS)
  }

  /** A change made at once (Enter, a tag removed, Escape): the pending typing is part of it. */
  function now(next) {
    clearTimeout(timer.current)
    setText(next.q)
    onChange(next)
  }

  function onKeyDown(e) {
    const current = { ...latest.current, q: text }
    if (e.nativeEvent.isComposing || e.keyCode === 229) return // Enter picks a word in an input method
    if (e.key === 'Enter') {
      e.preventDefault()
      if (text.trim()) now(addTag(current))
    } else if (e.key === 'Backspace' && !e.repeat && text === '' && current.tags.length > 0) {
      // A fresh press only: holding Backspace to erase the text stops at the tags.
      e.preventDefault()
      now(removeTag(current))
    } else if (e.key === 'Escape') {
      e.preventDefault()
      if (text) now({ ...current, q: '' })
      else if (current.tags.length > 0) now({ ...current, tags: [], q: '' })
    }
  }

  return (
    <div className="search-bar">
      {/* Clicking anywhere in the field (between tags too) puts the cursor in the box. */}
      <div className="search-field" onClick={(e) => { if (e.target === e.currentTarget) box.current?.focus() }}>
        {filter.tags.map((tag, i) => (
          <span key={tag} className="tag">
            <span className="tag-text">{tag}</span>
            <button type="button" aria-label={`Remove ${tag} from the search`} title="Remove"
              onClick={() => { now(removeTag({ ...latest.current, q: text }, i)); box.current?.focus() }}>×</button>
          </span>
        ))}
        <input ref={box} type="search" className="search-box" value={text} maxLength={500}
          placeholder={filter.tags.length ? 'Add a word' : scope ? 'Search in ' + scope : 'Search title, file or site'}
          aria-label="Search the Download List"
          title="Every word must match. Enter keeps it as a tag; Backspace removes the last tag. Press / to search."
          onChange={(e) => type(e.target.value)} onKeyDown={onKeyDown} />
      </div>
      {tooLong({ ...filter, q: text }) && (
        <p className="search-limit muted" role="status">Only the first {MAX_WORDS} words count. Remove a tag to add another.</p>
      )}
      {!compact && <DateSort filter={filter} onChange={onChange} />}
    </div>
  )
}
