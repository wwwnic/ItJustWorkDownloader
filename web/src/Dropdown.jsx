import { useLayoutEffect, useRef, useState } from 'react'

export default function Dropdown({ label, title, disabled, children }) {
  const [open, setOpen] = useState(false)
  const root = useRef(null)
  const trigger = useRef(null)
  const panel = useRef(null)

  function close() {
    setOpen(false)
    trigger.current.focus()
  }

  useLayoutEffect(() => {
    if (!open) return
    function outside(event) {
      if (!root.current.contains(event.target)) setOpen(false)
    }
    function position() {
      const box = trigger.current.getBoundingClientRect()
      const menu = panel.current
      menu.style.left = Math.min(0, window.innerWidth - 24 - box.left - menu.offsetWidth) + 'px'
      menu.classList.toggle('above', box.bottom + menu.offsetHeight > window.innerHeight && box.top > window.innerHeight / 2)
    }
    position()
    panel.current.querySelector('button, select')?.focus({ preventScroll: true })
    document.addEventListener('pointerdown', outside)
    document.addEventListener('focusin', outside)
    window.addEventListener('resize', position)
    return () => {
      document.removeEventListener('pointerdown', outside)
      document.removeEventListener('focusin', outside)
      window.removeEventListener('resize', position)
    }
  }, [open])

  return (
    <div ref={root} className="dropdown" onKeyDown={e => {
      if (open && e.key === 'Escape') { e.preventDefault(); close() }
    }}>
      <button type="button" ref={trigger} disabled={disabled} aria-label={title} title={title}
        aria-expanded={open} onClick={() => setOpen(!open)}>{label}</button>
      {open && <div className="row-menu" role="group" aria-label={title || label} ref={panel}
        onClick={e => { if (e.target.closest('button')) close() }}>
        {children}
      </div>}
    </div>
  )
}
