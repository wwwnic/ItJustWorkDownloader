// The page's theme: "system" (the system's light or dark mode), "light" or "dark". The App writes the saved one in
// <html data-theme> when it serves the page (no flash of the wrong colours); style.css does the rest.

export const THEMES = ['system', 'light', 'dark']

/** A known theme, or "system". */
export function themeOf(value) {
  return THEMES.includes(value) ? value : 'system'
}

/** Shows the page in this theme. A missing value (an older App) leaves the page as it is. */
export function applyTheme(theme, root = document.documentElement) {
  if (theme === undefined || theme === null) return
  root.dataset.theme = themeOf(theme)
}

/**
 * In the Extension's side panel: the panel also hands over the Extension's theme (the same choice, but it has it at
 * once, even before the App has the newest one). Only from the frame's own parent.
 */
export function followPanelTheme(win = window) {
  win.addEventListener('message', (event) => {
    if (event.source !== win.parent || event.data?.type !== 'dm-theme') return
    applyTheme(themeOf(event.data.theme), win.document.documentElement)
  })
}
