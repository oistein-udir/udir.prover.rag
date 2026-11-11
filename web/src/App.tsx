import { useState } from 'react'
import { useMsal } from '@azure/msal-react'

type Language = 'nb' | 'nn' | 'en'
type Source = { title: string; url?: string; path?: string }
type Message = { role: 'user' | 'assistant'; text: string; sources?: Source[] }

const labels = {
  nb: { title: 'Udir Prøver – chat', placeholder: 'Still et spørsmål om prøver…', send: 'Send', login: 'Logg inn med Microsoft', logout: 'Logg ut' },
  nn: { title: 'Udir Prøver – chat', placeholder: 'Still eit spørsmål om prøver…', send: 'Send', login: 'Logg inn med Microsoft', logout: 'Logg ut' },
  en: { title: 'Udir Tests – chat', placeholder: 'Ask a question about tests…', send: 'Send', login: 'Sign in with Microsoft', logout: 'Sign out' },
}

export default function App() {
  if (import.meta.env.VITE_AUTH_DISABLED === 'true') return <ChatApp authDisabled />
  return <AuthenticatedApp />
}

function AuthenticatedApp() {
  const { instance, accounts } = useMsal()
  return <ChatApp instance={instance} accounts={accounts} />
}

function ChatApp({ authDisabled = false, instance, accounts = [] }: {
  authDisabled?: boolean
  instance?: ReturnType<typeof useMsal>['instance']
  accounts?: ReturnType<typeof useMsal>['accounts']
}) {
  const [language, setLanguage] = useState<Language>('nb')
  const [messages, setMessages] = useState<Message[]>([])
  const [input, setInput] = useState('')
  const [busy, setBusy] = useState(false)
  const copy = labels[language]

  async function send() {
    const question = input.trim()
    if (!question || busy || (!authDisabled && !accounts[0])) return
    setInput('')
    setBusy(true)
    setMessages((current) => [...current, { role: 'user', text: question }, { role: 'assistant', text: '' }])
    try {
      const token = authDisabled ? undefined : await instance!.acquireTokenSilent({ scopes: [import.meta.env.VITE_API_SCOPE ?? 'api://replace-with-api-client-id/access_as_user'], account: accounts[0] })
      const response = await fetch(import.meta.env.VITE_API_URL ?? 'http://localhost:8080/api/chat', {
        method: 'POST', headers: { ...(token ? { Authorization: `Bearer ${token.accessToken}` } : {}), 'Content-Type': 'application/json' },
        body: JSON.stringify({ message: question, language }),
      })
      if (!response.ok || !response.body) throw new Error(`Request failed (${response.status})`)
      const reader = response.body.getReader()
      const decoder = new TextDecoder()
      let buffer = ''
      while (true) {
        const { value, done } = await reader.read()
        if (done) break
        buffer += decoder.decode(value, { stream: true })
        const events = buffer.split('\n\n')
        buffer = events.pop() ?? ''
        for (const event of events) {
          const type = event.match(/^event: (.+)$/m)?.[1]
          const data = event.match(/^data: (.+)$/m)?.[1]
          if (!type || !data) continue
          if (type === 'token') {
            const text = JSON.parse(data) as string
            setMessages((current) => current.map((message, index) => index === current.length - 1 ? { ...message, text: message.text + text } : message))
          } else if (type === 'sources') {
            const sources = JSON.parse(data) as Source[]
            setMessages((current) => current.map((message, index) => index === current.length - 1 ? { ...message, sources } : message))
          }
        }
      }
    } catch (error) {
      setMessages((current) => current.map((message, index) => index === current.length - 1 ? { ...message, text: error instanceof Error ? error.message : 'Something went wrong.' } : message))
    } finally { setBusy(false) }
  }

  return <main>
    {authDisabled && <aside className="auth-disabled">Auth disabled (dev)</aside>}
    <header><h1>{copy.title}</h1><label>Language <select value={language} onChange={(event) => setLanguage(event.target.value as Language)}><option value="nb">Bokmål</option><option value="nn">Nynorsk</option><option value="en">English</option></select></label>
      {!authDisabled && (accounts[0] ? <button onClick={() => instance!.logoutRedirect()}>{copy.logout}</button> : <button onClick={() => instance!.loginRedirect()}>{copy.login}</button>)}</header>
    {authDisabled || accounts[0] ? <>
      <section aria-live="polite">{messages.map((message, index) => <article key={index} className={message.role}><strong>{message.role === 'user' ? 'You' : 'Udir'}</strong><p>{message.text}</p>
        {message.sources?.length ? <ul>{message.sources.map((source, sourceIndex) => <li key={sourceIndex}>{source.url ? <a href={source.url} target="_blank" rel="noreferrer">{source.title}</a> : source.title}</li>)}</ul> : null}</article>)}</section>
      <form onSubmit={(event) => { event.preventDefault(); void send() }}><input value={input} onChange={(event) => setInput(event.target.value)} placeholder={copy.placeholder} /><button disabled={busy}>{copy.send}</button></form>
    </> : <p>Sign in is required before using chat.</p>}
  </main>
}
