import './index.css'
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router-dom'
import { AppProvider } from './context/AppContext'
import { initI18n } from './i18n'
import App from './App'

// Theme before first paint (dark unless the user chose light).
document.documentElement.setAttribute('data-theme', localStorage.getItem('redish_theme') || 'dark');

// The active locale is resolved and loaded before the first render, so the UI never flashes English.
initI18n().finally(() => {
  createRoot(document.getElementById('root')).render(
    <StrictMode>
      <BrowserRouter>
        <AppProvider>
          <App />
        </AppProvider>
      </BrowserRouter>
    </StrictMode>,
  )
})
