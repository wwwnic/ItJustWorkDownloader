// Use the same cancel path as Escape, including unsaved-change and busy checks.
const backdropPress = new WeakSet()

function outside(event) {
  if (event.target !== event.currentTarget) return false
  const { left, right, top, bottom } = event.currentTarget.getBoundingClientRect()
  return event.clientX < left || event.clientX >= right || event.clientY < top || event.clientY >= bottom
}

// Older browsers need both ends of the click checked so a drag out of
// a text field or a click on the dialog's padding doesn't dismiss it.
export const dialogDismiss = 'closedBy' in HTMLDialogElement.prototype ? { closedby: 'any' } : {
  onPointerDownCapture(event) {
    if (event.button === 0 && outside(event)) backdropPress.add(event.currentTarget)
    else backdropPress.delete(event.currentTarget)
  },
  onClick(event) {
    const dialog = event.currentTarget
    if (!backdropPress.delete(dialog) || !outside(event)) return
    if (dialog.dispatchEvent(new Event('cancel', { cancelable: true }))) dialog.close()
  },
}
