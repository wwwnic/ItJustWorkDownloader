import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import DownloadList from './DownloadList.jsx'
import { api, embedded, tokenReady } from './api.js'
import { applyTheme, followPanelTheme } from './theme.js'
import './style.css'

if (embedded) followPanelTheme()

// In the side panel, wait for the panel to hand over the token before the first request.
tokenReady().then(() => {
  createRoot(document.getElementById('root')).render(
    <StrictMode>
      <DownloadList />
    </StrictMode>,
  )
  // The theme may have changed elsewhere (the Extension's settings, another tab): check when the page is seen again.
  let checked = 0
  const recheck = () => {
    if (document.visibilityState !== 'visible' || Date.now() - checked < 1000) return
    checked = Date.now()
    api('/settings').then((s) => applyTheme(s?.theme), () => {})
  }
  document.addEventListener('visibilitychange', recheck)
  window.addEventListener('focus', recheck)
})
