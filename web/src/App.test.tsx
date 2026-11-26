// @vitest-environment jsdom
import { act } from 'react'
import { createRoot, type Root } from 'react-dom/client'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason: unknown) => void
  const promise = new Promise<T>((resolvePromise, rejectPromise) => {
    resolve = resolvePromise
    reject = rejectPromise
  })
  return { promise, resolve, reject }
}

function streamedResponse() {
  let controller!: ReadableStreamDefaultController<Uint8Array>
  const cancel = vi.fn()
  const body = new ReadableStream<Uint8Array>({
    start(value) { controller = value },
    cancel,
  })
  return {
    response: new Response(body),
    controller,
    cancel,
    event(type: string, data: string) {
      controller.enqueue(new TextEncoder().encode(`event: ${type}\ndata: ${data}\n\n`))
    },
  }
}

describe('query duration', () => {
  let container: HTMLDivElement
  let root: Root
  let mounted: boolean
  let now: number
  let request: ReturnType<typeof deferred<Response>>
  let fetchMock: ReturnType<typeof vi.fn<typeof fetch>>

  beforeEach(async () => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] })
    now = 10_000
    vi.spyOn(performance, 'now').mockImplementation(() => now)
    vi.stubGlobal('IS_REACT_ACT_ENVIRONMENT', true)
    request = deferred<Response>()
    fetchMock = vi.fn<typeof fetch>().mockReturnValue(request.promise)
    vi.stubGlobal('fetch', fetchMock)
    container = document.createElement('div')
    document.body.append(container)
    root = createRoot(container)
    mounted = true
    await act(async () => { root.render(<App />) })
  })

  afterEach(async () => {
    if (mounted) await act(async () => { root.unmount() })
    container.remove()
    vi.useRealTimers()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
  })

  async function submit(question = 'What are tests?') {
    const input = container.querySelector('input')!
    await act(async () => {
      Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')!.set!.call(input, question)
      input.dispatchEvent(new Event('input', { bubbles: true }))
    })
    await act(async () => {
      container.querySelector('form')!.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }))
    })
  }

  async function advance(ms: number) {
    await act(async () => {
      now += ms
      vi.advanceTimersByTime(ms)
    })
  }

  function timers() {
    return Array.from(container.querySelectorAll('[role="timer"]'))
  }

  it('counts from submission through fetch, tokens and sources until stream EOF, then preserves old durations', async () => {
    await submit()
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(timers()[0].textContent).toBe('Svartid: 0.00 s')
    expect(timers()[0].getAttribute('aria-live')).toBe('off')
    expect(timers()[0].closest('article')?.className).toBe('assistant')
    expect(vi.getTimerCount()).toBe(1)

    await advance(1250)
    expect(timers()[0].textContent).toBe('Svartid: 1.25 s')
    const stream = streamedResponse()
    await act(async () => { request.resolve(stream.response) })
    await act(async () => { stream.event('token', JSON.stringify('Answer')) })
    expect(container.querySelector('article.assistant p')?.textContent).toBe('Answer')
    await advance(750)
    expect(timers()[0].textContent).toBe('Svartid: 2.00 s')
    await act(async () => { stream.event('sources', JSON.stringify([{ title: 'Guide' }])) })
    await advance(250)
    expect(timers()[0].textContent).toBe('Svartid: 2.25 s')
    expect(container.querySelector('button')?.disabled).toBe(true)
    await advance(95)
    await act(async () => { stream.controller.close() })
    expect(timers()[0].textContent).toBe('Svartid: 2.35 s')
    expect(vi.getTimerCount()).toBe(0)
    expect(container.querySelector('button')?.disabled).toBe(false)

    await advance(5000)
    expect(timers()[0].textContent).toBe('Svartid: 2.35 s')
    request = deferred<Response>()
    fetchMock.mockReturnValueOnce(request.promise)
    await submit('Another question')
    await advance(1000)
    expect(timers().map((timer) => timer.textContent)).toEqual(['Svartid: 2.35 s', 'Svartid: 1.00 s'])
    const secondStream = streamedResponse()
    await act(async () => {
      request.resolve(secondStream.response)
      secondStream.controller.close()
    })
    await advance(2000)
    expect(timers().map((timer) => timer.textContent)).toEqual(['Svartid: 2.35 s', 'Svartid: 1.00 s'])
    expect(vi.getTimerCount()).toBe(0)
  })

  it.each(['HTTP', 'network', 'missing body', 'SSE', 'stream read', 'invalid token'] as const)('freezes the timer after a %s error', async (kind) => {
    await submit()
    const stream = streamedResponse()
    if (kind === 'SSE' || kind === 'stream read' || kind === 'invalid token') {
      await act(async () => { request.resolve(stream.response) })
    }
    await advance(1234)
    await act(async () => {
      if (kind === 'HTTP') request.resolve(new Response('unavailable', { status: 503 }))
      else if (kind === 'network') request.reject(new Error('offline'))
      else if (kind === 'missing body') request.resolve(new Response(null))
      else if (kind === 'SSE') stream.event('error', JSON.stringify({ status: 504, code: 'upstream_timeout' }))
      else if (kind === 'stream read') stream.controller.error(new Error('disconnected'))
      else stream.event('token', 'invalid JSON')
    })
    expect(container.querySelector('[role="alert"]')).not.toBeNull()
    expect(timers()[0].textContent).toBe('Svartid: 1.23 s')
    expect(container.querySelector('button')?.disabled).toBe(false)
    expect(vi.getTimerCount()).toBe(0)
    if (kind === 'SSE') expect(stream.cancel).toHaveBeenCalledOnce()
    await advance(5000)
    expect(timers()[0].textContent).toBe('Svartid: 1.23 s')
  })

  it.each([
    ['nb', 'Svartid'],
    ['nn', 'Svartid'],
    ['en', 'Response time'],
  ])('localizes the timer for %s', async (language, label) => {
    await act(async () => {
      const select = container.querySelector('select')!
      select.value = language
      select.dispatchEvent(new Event('change', { bubbles: true }))
    })
    await submit()
    expect(timers()[0].textContent).toBe(`${label}: 0.00 s`)
    await act(async () => { request.resolve(new Response(new ReadableStream({ start(controller) { controller.close() } }))) })
  })

  it('cleans up the running interval when unmounted before the response arrives', async () => {
    await submit()
    await advance(250)
    expect(vi.getTimerCount()).toBe(1)
    await act(async () => { root.unmount() })
    mounted = false
    expect(vi.getTimerCount()).toBe(0)
    await advance(1000)
    await act(async () => { request.resolve(new Response(null)) })
    expect(vi.getTimerCount()).toBe(0)
  })
})
