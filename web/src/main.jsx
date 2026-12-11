import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import DownloadList from './DownloadList.jsx'
import './style.css'

createRoot(document.getElementById('root')).render(
  <StrictMode>
    <DownloadList />
  </StrictMode>,
)
