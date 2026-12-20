import Dropdown from './Dropdown.jsx'
import { DateSort } from './SearchBar.jsx'
import { STATES, searchText, stateTotals } from './listQuery.js'
import { summarySpeed } from './units.js'

export default function LiveSummary({ filter, heading, summary, stale, onChange, total, allSelected, selectAll, compact }) {
  const totals = stateTotals(summary?.counts)
  const restrictions = [searchText(filter) && 'search', filter.date !== 'any' && 'date', filter.watched != null && (filter.watched === 'progress' ? 'in progress' : filter.watched ? 'watched' : 'unwatched')].filter(Boolean)
  const scope = `In ${heading}` + (restrictions.length ? ` · Matching ${restrictions.join(' and ')}` : '')

  function choice({ value, label }) {
    const checked = filter.state === value
    return (
      <label key={value} className={checked ? 'chip on' : 'chip'}>
        <input type="radio" name="download-state" value={value} checked={checked}
          onChange={() => onChange({ ...filter, state: value })} />
        {label} <span>{totals[value] ?? '…'}</span>
      </label>
    )
  }
  return (
    <div className="live-summary" role="group" aria-label={scope}>
      <div className="summary-bar">
        <label className="compact-all" title="Select all results">
          <input type="checkbox" checked={allSelected} disabled={!total} aria-label="Select all results" onChange={selectAll} />
        </label>
        <div className="chips" role="radiogroup" aria-label="Download state">{STATES.map(choice)}</div>
        <select className="compact-state" aria-label="Download state" value={filter.state}
          onChange={e => onChange({ ...filter, state: e.target.value })}>
          {STATES.map(({ value, label }) => (
            <option key={value} value={value}>{label} ({totals[value] ?? '…'})</option>
          ))}
        </select>
        {compact && <Dropdown label={filter.date !== 'any' || filter.sort !== 'newest' || filter.watched != null ? 'Filters •' : 'Filters ▾'} title="Filters and sorting">
          <DateSort filter={filter} onChange={onChange} />
        </Dropdown>}
        <strong className="summary-speed" title={scope}><span aria-hidden="true">↓ </span>{summarySpeed(summary)}</strong>
      </div>
      {stale && summary && <span role="status" className="error">Summary out of date</span>}
    </div>
  )
}
