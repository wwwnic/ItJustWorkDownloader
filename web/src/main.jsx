import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import DownloadList from './DownloadList.jsx'
import { tokenReady } from './api.js'
import './style.css'

// In the side panel, wait for the panel to hand over the token before the first request.
tokenReady().then(() =>
  createRoot(document.getElementById('root')).render(
    <StrictMode>
      <DownloadList />
    </StrictMode>,
  ),
)
