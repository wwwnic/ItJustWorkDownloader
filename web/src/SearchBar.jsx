// Search box and quick filters above the Download List. The search runs 250 ms after the last key (no Enter
// needed); Escape clears it; "/" focuses it when no field has the focus.

import { useEffect, useRef, useState } from 'react'
import { DATES, SORTS, STATES } from './listQuery.js'

const TYPING_MS = 250

export default function SearchBar({ filter, sites, onChange }) {
  const [text, setText] = useState(filter.q)
  const box = useRef(null)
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

  function clearText() {
    clearTimeout(timer.current)
    setText('')
    if (filter.q) onChange({ ...filter, q: '' })
  }

  // A site picked earlier that has no Download any more stays in the list, so the select still shows it.
  const siteOptions = filter.site && !sites.some((s) => s.site === filter.site) ? [{ site: filter.site, count: 0 }, ...sites] : sites

  return (
    <div className="search-bar">
      <input ref={box} type="search" className="search-box" value={text} placeholder="Search title, file name or site"
        aria-label="Search the Download List" title="Every word must match. Press / to search."
        onChange={(e) => type(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Escape') { e.preventDefault(); clearText() } }} />
      <div className="chips" role="radiogroup" aria-label="State">
        {STATES.map((s) => (
          <button key={s.value} type="button" role="radio" aria-checked={filter.state === s.value}
            className={filter.state === s.value ? 'chip on' : 'chip'}
            onClick={() => onChange({ ...filter, state: s.value })}>{s.label}</button>
        ))}
      </div>
      <div className="selects">
        <select value={filter.site} aria-label="Site" onChange={(e) => onChange({ ...filter, site: e.target.value })}>
          <option value="">All sites</option>
          {siteOptions.map((s) => <option key={s.site} value={s.site}>{s.site} ({s.count})</option>)}
        </select>
        <select value={filter.date} aria-label="Date" onChange={(e) => onChange({ ...filter, date: e.target.value })}>
          {DATES.map((d) => <option key={d.value} value={d.value}>{d.label}</option>)}
        </select>
        <select value={filter.sort} aria-label="Order" onChange={(e) => onChange({ ...filter, sort: e.target.value })}>
          {SORTS.map((o) => <option key={o.value} value={o.value}>{o.label}</option>)}
        </select>
      </div>
    </div>
  )
}
