import { describe, expect, it } from 'vitest'
import { normalizeSources, readErrorMessage, streamErrorMessage } from './api'

const copy = {
  genericError: 'generic',
  invalidRequest: 'invalid',
  tooManyRequests: 'too many',
  requestFailed: (status: number) => `failed ${status}`,
  errors: {
    vector_collection_missing: 'collection missing',
    ollama_model_missing: 'model missing',
    ollama_unreachable: 'ollama unreachable',
    qdrant_unreachable: 'qdrant unreachable',
    upstream_timeout: 'timeout',
    ollama_error: 'ollama error',
    qdrant_error: 'qdrant error',
    internal_error: 'internal',
  },
}

function problemResponse(status: number, body: object): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/problem+json' } })
}

describe('readErrorMessage', () => {
  it('localises a known problem code and keeps the detail as a diagnostic', async () => {
    const response = problemResponse(503, { type: 'about:blank', title: 'Service Unavailable', status: 503, detail: 'Connection refused (localhost:11434)', code: 'ollama_unreachable', traceId: '00-abc' })
    expect(await readErrorMessage(response, copy)).toEqual({ message: 'ollama unreachable', detail: 'Connection refused (localhost:11434)' })
  })

  it('falls back to detail for an unknown code', async () => {
    const response = problemResponse(500, { title: 'Server Error', status: 500, detail: 'Something specific broke.', code: 'brand_new_code' })
    expect(await readErrorMessage(response, copy)).toEqual({ message: 'Something specific broke.' })
  })

  it('falls back to title when an unknown problem has no detail', async () => {
    const response = problemResponse(500, { title: 'Server Error', status: 500 })
    expect(await readErrorMessage(response, copy)).toEqual({ message: 'Server Error' })
  })

  it('localises a 400 and keeps the detail as a diagnostic', async () => {
    const response = problemResponse(400, { title: 'Bad Request', status: 400, detail: 'Message is required.' })
    expect(await readErrorMessage(response, copy)).toEqual({ message: 'invalid', detail: 'Message is required.' })
  })

  it('uses the status fallback for a non-JSON 502', async () => {
    const response = new Response('<html>Bad Gateway</html>', { status: 502, headers: { 'Content-Type': 'text/html' } })
    expect(await readErrorMessage(response, copy)).toEqual({ message: 'failed 502' })
  })

  it('uses the too-many-requests message for an empty 429', async () => {
    expect(await readErrorMessage(new Response(null, { status: 429 }), copy)).toEqual({ message: 'too many' })
  })
})

describe('streamErrorMessage', () => {
  it('localises a known code and keeps the detail as a diagnostic', () => {
    const data = JSON.stringify({ status: 504, code: 'upstream_timeout', title: 'Gateway Timeout', detail: 'Ollama did not respond within 100s.' })
    expect(streamErrorMessage(data, copy)).toEqual({ message: 'timeout', detail: 'Ollama did not respond within 100s.' })
  })

  it('falls back to detail, then title, for an unknown code', () => {
    expect(streamErrorMessage(JSON.stringify({ status: 500, code: 'other', title: 'Error', detail: 'Details here.' }), copy)).toEqual({ message: 'Details here.' })
    expect(streamErrorMessage(JSON.stringify({ status: 500, title: 'Error' }), copy)).toEqual({ message: 'Error' })
  })

  it('uses the status fallback when the event has no message', () => {
    expect(streamErrorMessage(JSON.stringify({ status: 503 }), copy)).toEqual({ message: 'failed 503' })
    expect(streamErrorMessage(JSON.stringify({ status: 429 }), copy)).toEqual({ message: 'too many' })
  })

  it('uses the generic message for data that is not a problem object', () => {
    expect(streamErrorMessage('not json', copy)).toEqual({ message: 'generic' })
    expect(streamErrorMessage('null', copy)).toEqual({ message: 'generic' })
    expect(streamErrorMessage('"boom"', copy)).toEqual({ message: 'generic' })
  })
})

describe('normalizeSources', () => {
  it('accepts camelCase sources', () => {
    expect(normalizeSources([{ title: 'Guide', url: 'https://example.org/guide', path: 'docs/guide.md' }]))
      .toEqual([{ title: 'Guide', url: 'https://example.org/guide', path: 'docs/guide.md' }])
  })

  it('accepts PascalCase sources', () => {
    expect(normalizeSources([{ Title: 'Guide', Url: 'https://example.org/guide', Path: 'docs/guide.md' }]))
      .toEqual([{ title: 'Guide', url: 'https://example.org/guide', path: 'docs/guide.md' }])
  })

  it('falls back to url, then path, when the title is missing', () => {
    expect(normalizeSources([{ url: 'https://example.org/a' }, { Path: 'docs/b.md', Title: '  ' }]))
      .toEqual([{ title: 'https://example.org/a', url: 'https://example.org/a', path: undefined }, { title: 'docs/b.md', url: undefined, path: 'docs/b.md' }])
  })

  it('drops invalid entries', () => {
    expect(normalizeSources([null, 'text', 42, {}, { title: '' }, { title: 'Kept' }])).toEqual([{ title: 'Kept', url: undefined, path: undefined }])
  })

  it('returns an empty list for non-array input', () => {
    expect(normalizeSources({ title: 'Not a list' })).toEqual([])
    expect(normalizeSources(null)).toEqual([])
  })
})
