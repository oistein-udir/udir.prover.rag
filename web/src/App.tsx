import { useState } from 'react'
import { useMsal } from '@azure/msal-react'
import { normalizeSources, readErrorMessage, streamErrorMessage, type ApiError, type Source } from './api'

type Language = 'nb' | 'nn' | 'en'
type Message = { role: 'user' | 'assistant'; text: string; sources?: Source[]; error?: ApiError }

const labels = {
  nb: {
    title: 'Udir Prøver – chat', placeholder: 'Still et spørsmål om prøver…', send: 'Send', login: 'Logg inn med Microsoft', logout: 'Logg ut',
    genericError: 'Noe gikk galt.', invalidRequest: 'Forespørselen var ugyldig.', tooManyRequests: 'For mange forespørsler. Vent litt og prøv igjen.', requestFailed: (status: number) => `Forespørselen feilet (${status})`,
    errors: {
      vector_collection_missing: 'Kunnskapsbasen er ikke klar ennå. Prøv igjen senere.',
      ollama_model_missing: 'Språkmodellen er ikke tilgjengelig. Prøv igjen senere.',
      ollama_unreachable: 'Får ikke kontakt med språkmodellen. Prøv igjen senere.',
      qdrant_unreachable: 'Får ikke kontakt med kunnskapsbasen. Prøv igjen senere.',
      upstream_timeout: 'Svaret tok for lang tid. Prøv igjen.',
      ollama_error: 'Språkmodellen svarte med en feil. Prøv igjen.',
      qdrant_error: 'Kunnskapsbasen svarte med en feil. Prøv igjen.',
      internal_error: 'Det oppstod en uventet feil. Prøv igjen senere.',
    },
  },
  nn: {
    title: 'Udir Prøver – chat', placeholder: 'Still eit spørsmål om prøver…', send: 'Send', login: 'Logg inn med Microsoft', logout: 'Logg ut',
    genericError: 'Noko gjekk gale.', invalidRequest: 'Førespurnaden var ugyldig.', tooManyRequests: 'For mange førespurnader. Vent litt og prøv igjen.', requestFailed: (status: number) => `Førespurnaden feila (${status})`,
    errors: {
      vector_collection_missing: 'Kunnskapsbasen er ikkje klar enno. Prøv igjen seinare.',
      ollama_model_missing: 'Språkmodellen er ikkje tilgjengeleg. Prøv igjen seinare.',
      ollama_unreachable: 'Får ikkje kontakt med språkmodellen. Prøv igjen seinare.',
      qdrant_unreachable: 'Får ikkje kontakt med kunnskapsbasen. Prøv igjen seinare.',
      upstream_timeout: 'Svaret tok for lang tid. Prøv igjen.',
      ollama_error: 'Språkmodellen svarte med ein feil. Prøv igjen.',
      qdrant_error: 'Kunnskapsbasen svarte med ein feil. Prøv igjen.',
      internal_error: 'Det oppstod ein uventa feil. Prøv igjen seinare.',
    },
  },
  en: {
    title: 'Udir Tests – chat', placeholder: 'Ask a question about tests…', send: 'Send', login: 'Sign in with Microsoft', logout: 'Sign out',
    genericError: 'Something went wrong.', invalidRequest: 'The request was invalid.', tooManyRequests: 'Too many requests, please wait a moment and try again.', requestFailed: (status: number) => `Request failed (${status})`,
    errors: {
      vector_collection_missing: 'The knowledge base is not ready yet. Please try again later.',
      ollama_model_missing: 'The language model is not available. Please try again later.',
      ollama_unreachable: 'Could not reach the language model. Please try again later.',
      qdrant_unreachable: 'Could not reach the knowledge base. Please try again later.',
      upstream_timeout: 'The answer took too long. Please try again.',
      ollama_error: 'The language model returned an error. Please try again.',
      qdrant_error: 'The knowledge base returned an error. Please try again.',
      internal_error: 'An unexpected error occurred. Please try again later.',
    },
  },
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
    const showError = (error: ApiError) => setMessages((current) => current.map((message, index) => index === current.length - 1 ? { ...message, error } : message))
    try {
      const token = authDisabled ? undefined : await instance!.acquireTokenSilent({ scopes: [import.meta.env.VITE_API_SCOPE ?? 'api://replace-with-api-client-id/access_as_user'], account: accounts[0] })
      const response = await fetch(import.meta.env.VITE_API_URL ?? 'http://localhost:8080/api/chat', {
        method: 'POST', headers: { ...(token ? { Authorization: `Bearer ${token.accessToken}` } : {}), 'Content-Type': 'application/json' },
        body: JSON.stringify({ message: question, language }),
      })
      if (!response.ok) {
        showError(await readErrorMessage(response, copy))
        return
      }
      if (!response.body) {
        showError({ message: copy.requestFailed(response.status) })
        return
      }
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
            const sources = normalizeSources(JSON.parse(data))
            setMessages((current) => current.map((message, index) => index === current.length - 1 ? { ...message, sources } : message))
          } else if (type === 'error') {
            await reader.cancel().catch(() => undefined)
            showError(streamErrorMessage(data, copy))
            return
          }
        }
      }
    } catch (error) {
      showError({ message: copy.genericError, detail: error instanceof Error ? error.message : undefined })
    } finally { setBusy(false) }
  }

  return <main>
    {authDisabled && <aside className="auth-disabled">Auth disabled (dev)</aside>}
    <header><h1>{copy.title}</h1><label>Language <select value={language} onChange={(event) => setLanguage(event.target.value as Language)}><option value="nb">Bokmål</option><option value="nn">Nynorsk</option><option value="en">English</option></select></label>
      {!authDisabled && (accounts[0] ? <button onClick={() => instance!.logoutRedirect()}>{copy.logout}</button> : <button onClick={() => instance!.loginRedirect()}>{copy.login}</button>)}</header>
    {authDisabled || accounts[0] ? <>
      <section aria-live="polite">{messages.map((message, index) => <article key={index} className={message.role}><strong>{message.role === 'user' ? 'You' : 'Udir'}</strong>{message.text ? <p>{message.text}</p> : null}
        {message.sources?.length ? <ul>{message.sources.map((source, sourceIndex) => <li key={sourceIndex}>{source.url ? <a href={source.url} target="_blank" rel="noreferrer">{source.title}</a> : source.title}</li>)}</ul> : null}
        {message.error ? <div className="error" role="alert"><p>{message.error.message}</p>{import.meta.env.DEV && message.error.detail && message.error.detail !== message.error.message ? <p className="error-detail">{message.error.detail}</p> : null}</div> : null}</article>)}</section>
      <form onSubmit={(event) => { event.preventDefault(); void send() }}><input value={input} onChange={(event) => setInput(event.target.value)} placeholder={copy.placeholder} /><button disabled={busy}>{copy.send}</button></form>
    </> : <p>Sign in is required before using chat.</p>}
  </main>
}
