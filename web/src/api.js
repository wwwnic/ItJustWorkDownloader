// HTTP API client for the App's own page. The token comes from <meta name="dm-token">,
// filled in by the App when it serves index.html.

const token = document.querySelector('meta[name="dm-token"]')?.content ?? ''

export class ApiError extends Error {
  constructor(status, message) {
    super(message)
    this.status = status
  }
}

/** fetch() against /api with the X-Token header; JSON in, JSON out. */
export async function api(path, { method = 'GET', body } = {}) {
  const res = await fetch(`/api${path}`, {
    method,
    headers: {
      'X-Token': token,
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  const data = res.status === 204 ? null : await res.json().catch(() => null)
  if (!res.ok) throw new ApiError(res.status, data?.message ?? data?.error ?? res.statusText)
  return data
}

/** List Downloads: the whole Download List, newest first. */
export const listDownloads = () => api('/downloads')
