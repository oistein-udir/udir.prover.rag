export type Source = { title: string; url?: string; path?: string }

/** A user-facing error: a localised `message`, plus the server's `detail` as an optional diagnostic. */
export type ApiError = { message: string; detail?: string }

const errorCodes = [
  'vector_collection_missing',
  'ollama_model_missing',
  'ollama_unreachable',
  'qdrant_unreachable',
  'upstream_timeout',
  'ollama_error',
  'qdrant_error',
  'internal_error',
] as const

type ErrorCode = (typeof errorCodes)[number]

type ErrorCopy = {
  genericError: string
  invalidRequest: string
  tooManyRequests: string
  requestFailed: (status: number) => string
  errors: Record<ErrorCode, string>
}

type Problem = { status?: unknown; code?: unknown; title?: unknown; detail?: unknown }

function nonEmptyString(value: unknown): string | undefined {
  return typeof value === 'string' && value.trim() ? value : undefined
}

function isErrorCode(value: string | undefined): value is ErrorCode {
  return (errorCodes as readonly string[]).includes(value ?? '')
}

function parseProblem(text: string): Problem | undefined {
  try {
    const parsed: unknown = JSON.parse(text)
    return parsed && typeof parsed === 'object' ? parsed as Problem : undefined
  } catch {
    return undefined
  }
}

function describeProblem(problem: Problem | undefined, status: number, copy: ErrorCopy): ApiError {
  const code = nonEmptyString(problem?.code)
  const detail = nonEmptyString(problem?.detail)
  const title = nonEmptyString(problem?.title)
  if (isErrorCode(code)) return { message: copy.errors[code], detail }
  if (status === 429) return { message: copy.tooManyRequests, detail }
  if (status === 400) return { message: copy.invalidRequest, detail }
  const message = detail ?? title
  if (message) return { message }
  return { message: status ? copy.requestFailed(status) : copy.genericError }
}

/** Reads a user-facing error from a non-OK response, localised by the problem `code` or HTTP status. */
export async function readErrorMessage(response: Response, copy: ErrorCopy): Promise<ApiError> {
  const text = await response.text().catch(() => '')
  return describeProblem(parseProblem(text), response.status, copy)
}

/** Reads a user-facing error from the data of an SSE `error` event, localised by its `code` or `status`. */
export function streamErrorMessage(data: string, copy: ErrorCopy): ApiError {
  const problem = parseProblem(data)
  const status = typeof problem?.status === 'number' ? problem.status : 0
  return describeProblem(problem, status, copy)
}

/** Accepts a source object with camelCase or PascalCase property names. */
function normalizeSource(raw: unknown): Source | undefined {
  if (!raw || typeof raw !== 'object') return undefined
  const source = raw as Record<string, unknown>
  const url = nonEmptyString(source.url ?? source.Url)
  const path = nonEmptyString(source.path ?? source.Path)
  const title = nonEmptyString(source.title ?? source.Title) ?? url ?? path
  if (!title) return undefined
  return { title, url, path }
}

export function normalizeSources(raw: unknown): Source[] {
  if (!Array.isArray(raw)) return []
  return raw.map(normalizeSource).filter((source): source is Source => source !== undefined)
}
