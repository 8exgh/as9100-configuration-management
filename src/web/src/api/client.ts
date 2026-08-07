/**
 * The one place the read-your-write contract lives (spec §9.1).
 *
 * Every command returns the global `eventSequence` of its last event. We remember the highest one
 * seen and pass it to every subsequent query as `minEventSequence`, so a query never returns a
 * projection that predates a command this session already issued.
 */

let bearerToken: string | null = null
let lastEventSequence: number | null = null
let onUnauthorized: (() => void) | null = null

export function setBearerToken(token: string | null): void {
  bearerToken = token
}

/** Called on any authenticated 401 — an expired token or a disabled account ends the session. */
export function setOnUnauthorized(callback: (() => void) | null): void {
  onUnauthorized = callback
}

/** Event sequences are per-organization; call when the session changes so barriers don't leak across. */
export function resetEventSequence(): void {
  lastEventSequence = null
}

export function getLastEventSequence(): number | null {
  return lastEventSequence
}

/** Errors carrying the API's status code, so the UI can explain 403/409/413/422 specifically. */
export class ApiError extends Error {
  constructor(
    readonly status: number,
    message: string,
  ) {
    super(message)
  }

  /** Plain-language message keyed off the spec's status-code conventions (§7.1). */
  get friendlyMessage(): string {
    switch (this.status) {
      case 401:
        return 'Your session has expired. Sign in again.'
      case 403:
        return `Your role does not permit this. ${this.message}`
      case 404:
        return 'That item or revision no longer exists.'
      case 409:
        return `Invalid state transition. ${this.message}`
      case 413:
        // The server states the limit ("Attachments are limited to 10 MB." / "Logos are limited to 2 MB.")
        return this.message || 'That file is too large.'
      case 422:
        return `Segregation of duties: ${this.message}`
      case 504:
        return 'Timed out waiting for the read model to catch up.'
      default:
        return this.message
    }
  }
}

function headers(extra: Record<string, string> = {}): Record<string, string> {
  return bearerToken ? { ...extra, Authorization: `Bearer ${bearerToken}` } : extra
}

async function toError(response: Response): Promise<ApiError> {
  if (response.status === 401) onUnauthorized?.()

  let detail = response.statusText
  try {
    const body = await response.json()
    detail = body.detail ?? body.error ?? detail
  } catch {
    // Non-JSON error body; the status code carries the meaning.
  }
  return new ApiError(response.status, detail)
}

/** Authenticated GET returning JSON, without the read-your-write barrier (for auth/session calls). */
export async function authenticatedJson(path: string): Promise<Record<string, any>> {
  const response = await fetch(path, { headers: headers() })
  if (!response.ok) throw await toError(response)
  return (await response.json()) as Record<string, any>
}

/** Authenticated non-command mutation (admin PUT/POST/DELETE); returns the JSON body. */
export async function mutate(
  path: string,
  method: 'POST' | 'PUT' | 'DELETE',
  body?: unknown,
): Promise<Record<string, any>> {
  const response = await fetch(path, {
    method,
    ...(body === undefined
      ? { headers: headers() }
      : { headers: headers({ 'Content-Type': 'application/json' }), body: JSON.stringify(body) }),
  })
  if (!response.ok) throw await toError(response)
  return (await response.json()) as Record<string, any>
}

/**
 * Fetches an image (or other blob) through the bearer-authenticated API and returns an object URL
 * for it, or null on 404. Callers own the URL and must revoke it when done.
 */
export async function fetchBlobUrl(path: string): Promise<string | null> {
  const response = await fetch(path, { headers: headers() })
  if (response.status === 404) return null
  if (!response.ok) throw await toError(response)
  return URL.createObjectURL(await response.blob())
}

function noteEventSequence(sequence: number | undefined): void {
  if (typeof sequence === 'number') {
    lastEventSequence = Math.max(lastEventSequence ?? 0, sequence)
  }
}

/** Appends the read-your-write barrier to a query URL. */
function withBarrier(path: string): string {
  if (lastEventSequence === null) return path
  return `${path}${path.includes('?') ? '&' : '?'}minEventSequence=${lastEventSequence}`
}

export async function query<T>(path: string): Promise<T> {
  const response = await fetch(withBarrier(path), { headers: headers() })
  if (!response.ok) throw await toError(response)
  return (await response.json()) as T
}

export interface CommandResult {
  eventSequence: number
  [key: string]: unknown
}

export async function command(path: string, body?: unknown): Promise<CommandResult> {
  const response = await fetch(path, {
    method: 'POST',
    headers: headers({ 'Content-Type': 'application/json' }),
    body: JSON.stringify(body ?? {}),
  })
  if (!response.ok) throw await toError(response)

  const result = (await response.json()) as CommandResult
  noteEventSequence(result.eventSequence)
  return result
}

export async function upload(path: string, file: File, method: 'POST' | 'PUT' = 'POST'): Promise<CommandResult> {
  const form = new FormData()
  form.append('file', file)

  const response = await fetch(path, { method, headers: headers(), body: form })
  if (!response.ok) throw await toError(response)

  const result = (await response.json()) as CommandResult
  noteEventSequence(result.eventSequence)
  return result
}

/** Fetches a blob through the bearer-authenticated API and hands it to the browser to save. */
export async function download(path: string, fallbackName: string): Promise<void> {
  const response = await fetch(withBarrier(path), { headers: headers() })
  if (!response.ok) throw await toError(response)

  const disposition = response.headers.get('Content-Disposition') ?? ''
  const named = /filename="?([^";]+)"?/.exec(disposition)
  const blob = await response.blob()

  const url = URL.createObjectURL(blob)
  const anchor = document.createElement('a')
  anchor.href = url
  anchor.download = named?.[1] ?? fallbackName
  anchor.click()
  URL.revokeObjectURL(url)
}
