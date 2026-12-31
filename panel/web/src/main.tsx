import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { App } from './App'
import { listenForMistakes } from './mistakes'
import { AppealPage } from './pages/Appeal'
import './style.css'

listenForMistakes()
createRoot(document.getElementById('root')!).render(
  <StrictMode>
    {location.pathname === '/appeal' ? <AppealPage /> : <App />}
  </StrictMode>,
)
