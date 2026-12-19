// HTTP API client for the App's own page. The token comes from <meta name="dm-token">, filled in by the App
// when it serves index.html in a tab. In the Extension's side panel the App serves the page without it
// (/panel): the panel hands it over once (postMessage), see tokenReady().

let token = document.querySelector('meta[name="dm-token"]')?.content ?? ''

/** In the Extension's side panel: the page sits in a frame and the App served it without the token. */
export const embedded = token === '' && window.parent !== window

/** The pairing token this page uses (the App put it in the page). Shown on the Settings section for pairing by hand. */
export function pairingToken() {
  return token
}

export let canClosePanel = false

/** Resolves once the token is known: at once in a tab; in the side panel, when the panel sends it. */
export function tokenReady() {
  if (!embedded) return Promise.resolve()
  return new Promise((resolve) => {
    function onMessage(event) {
      // Only the frame's own parent (the side panel), and only the first token.
      if (event.source !== window.parent || event.data?.type !== 'dm-token' || typeof event.data.token !== 'string') return
      window.removeEventListener('message', onMessage)
      canClosePanel = event.data.canClosePanel === true
      token = event.data.token
      resolve()
    }
    window.addEventListener('message', onMessage)
    window.parent.postMessage({ type: 'dm-panel-ready' }, '*') // nothing secret: just "send me the token"
  })
}

export function closePanel() {
  if (canClosePanel) window.parent.postMessage({ type: 'dm-close-panel' }, '*')
}

/** Side panel: ask the panel to open the full page in a tab. */
export function openInTab(query) {
  window.parent.postMessage({ type: 'dm-open-tab', query }, '*')
}

/** Side panel: tell the panel the App isn't answering, so it checks at once and says so. */
export function reportUnreachable() {
  window.parent.postMessage({ type: 'dm-unreachable' }, '*')
}

export class ApiError extends Error {
  constructor(status, message, code = null) {
    super(message)
    this.status = status
    this.code = code // the App's error name ("confirm", "changed", ...), when it gave one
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
  if (!res.ok) {
    const error = new ApiError(res.status, data?.message ?? data?.error ?? res.statusText, data?.error ?? null)
    error.id = data?.id
    throw error
  }
  return data
}

/** List Downloads: the whole Download List, newest first. */
export const listDownloads = () => api('/downloads')
