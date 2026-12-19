import { useEffect, useRef, useState } from 'react'
import { dropPosition, placement } from './collectionOrder.js'

export default function useCollectionDrag(entries, expand, move, manage) {
  const session = useRef(null)
  const [drag, setDrag] = useState(null)

  function cancel() {
    if (!session.current) return
    cancelAnimationFrame(session.current.frame)
    clearTimeout(session.current.timer)
    session.current = null
    setDrag(null)
  }

  useEffect(() => {
    function escape(e) {
      if (session.current && e.key === 'Escape') {
        e.preventDefault()
        cancel()
      }
    }
    window.addEventListener('keydown', escape, true)
    window.addEventListener('blur', cancel)
    return () => {
      window.removeEventListener('keydown', escape, true)
      window.removeEventListener('blur', cancel)
      cancel()
    }
  }, [])

  function hit(s) {
    const el = document.elementFromPoint(s.x, s.y)
    const row = s.tree.contains(el) && el.closest('[data-entry]')
    const target = row && entries.find(c => c.id === Number(row.dataset.entry))
    const box = row && row.getBoundingClientRect()
    const position = target ? dropPosition(s.item, target, (s.y - box.top) / box.height)
      : el?.closest('.root-drop') ? 'root' : null
    if (target?.id !== s.target?.id || position !== s.position) {
      clearTimeout(s.timer)
      if (position === 'inside') s.timer = setTimeout(() => expand(target.id), 600)
      s.target = target
      s.position = position
    }
    setDrag({ item: s.item, target, position, x: s.x, y: s.y })
  }

  function scroll(s) {
    const { top, bottom, left, right } = s.tree.getBoundingClientRect()
    const delta = s.y < top + 36 ? -7 : s.y > bottom - 36 ? 7 : 0
    if (delta && s.x >= left && s.x <= right && s.y >= top && s.y <= bottom) {
      const previous = s.tree.scrollTop
      s.tree.scrollTop += delta
      if (previous !== s.tree.scrollTop) hit(s)
    }
    s.frame = requestAnimationFrame(() => scroll(s))
  }

  function grip(item) {
    return {
      onPointerDown(e) {
        if (!e.isPrimary || e.button !== 0 || session.current) return
        e.currentTarget.setPointerCapture(e.pointerId)
        session.current = { item, pointer: e.pointerId, tree: e.currentTarget.closest('.collection-tree'),
          x: e.clientX, y: e.clientY }
      },
      onPointerMove(e) {
        const s = session.current
        if (!s || s.pointer !== e.pointerId) return
        if (!s.active) {
          if (Math.hypot(e.clientX - s.x, e.clientY - s.y) < 5) return
          s.active = true
          scroll(s)
        }
        s.x = e.clientX
        s.y = e.clientY
        hit(s)
      },
      onPointerUp(e) {
        const s = session.current
        if (!s || s.pointer !== e.pointerId) return
        if (s.active) {
          s.x = e.clientX
          s.y = e.clientY
          hit(s)
          if (s.position) move(item, placement(entries, item, s.target, s.position))
        } else manage(item)
        cancel()
      },
      onLostPointerCapture: cancel,
      onPointerCancel: cancel,
    }
  }
  return { drag, grip }
}
