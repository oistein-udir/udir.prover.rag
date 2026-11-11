import React from 'react'
import ReactDOM from 'react-dom/client'
import { PublicClientApplication } from '@azure/msal-browser'
import { MsalProvider } from '@azure/msal-react'
import App from './App'
import './style.css'

const renderApp = () => ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode><App /></React.StrictMode>,
)

if (import.meta.env.VITE_AUTH_DISABLED === 'true') {
  renderApp()
} else {
  const msal = new PublicClientApplication({
    auth: {
      clientId: import.meta.env.VITE_ENTRA_CLIENT_ID ?? 'replace-with-client-id',
      authority: import.meta.env.VITE_ENTRA_AUTHORITY ?? 'https://login.microsoftonline.com/organizations',
      redirectUri: window.location.origin,
    },
  })

  void msal.initialize().then(() => {
  ReactDOM.createRoot(document.getElementById('root')!).render(
    <React.StrictMode><MsalProvider instance={msal}><App /></MsalProvider></React.StrictMode>,
  )
  })
}
