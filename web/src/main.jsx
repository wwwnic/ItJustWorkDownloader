import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import DownloadList from './DownloadList.jsx'
import { embedded, tokenReady } from './api.js'
import { followPanelTheme } from './theme.js'
import './style.css'

// In the side panel the colours follow the Extension's theme, handed over by the panel (theme.js).
if (embedded) followPanelTheme()

// In the side panel, wait for the panel to hand over the token before the first request.
tokenReady().then(() =>
  createRoot(document.getElementById('root')).render(
    <StrictMode>
      <DownloadList />
    </StrictMode>,
  ),
)
