# Spec: the download list in Chrome's side panel

Status: ready-for-agent

## Problem Statement

The download list opens as its own tab, so I leave the page I'm on to see how my downloads are going. Chrome lets an extension show a page in a side panel next to any tab. I'd like the list there. The list page is also hard to read when the window is narrow: its 8-column table squeezes and the text gets tiny.

## Solution

**The side panel shows the App's own page**, the one the tab shows today, in a narrow layout. One page, so the panel and the tab always match.

- "Open download list" (popup button, the button after a download starts, settings page link) and Alt+Shift+L open the side panel instead of a tab. The panel starts the App first if needed (start on demand), with the same messages as today when it can't.
- In the panel, an "Open in a tab" link opens the full page in a tab (the tab that already shows it, if any).
- When the window is narrow (side panel, small window, phone-sized), each download is a small card instead of a table row: title on its own line, state and progress, speed, connections and size, then the buttons. Same text size as the wide layout. Wide windows keep today's table, unchanged.

## How the App's page gets into the panel without loosening what websites can reach

A side panel must be an extension page, so the panel (`extension/src/sidepanel.html`) holds the App's page in an iframe.

- Today the App serves its page only to a top-level tab (any frame is refused) because the page carries the pairing token. That stays as is.
- New: `GET /panel` serves the same `index.html` **without the token** (the placeholder is emptied). Anyone may load it; it can do nothing without the token. Loopback `Host` only (DNS rebinding), `Cache-Control: no-store`, and `Content-Security-Policy: frame-ancestors chrome-extension: moz-extension:` so websites can't even frame it.
- The page, when it has no token and sits in a frame, asks its parent (`postMessage({type: 'dm-panel-ready'})`). The panel answers only that frame, only to the App's origin: `frame.contentWindow.postMessage({type: 'dm-token', token}, 'http://127.0.0.1:<port>')` (checks `event.source` is its frame and `event.origin` is the App). The page takes the first token from its parent and nothing from anyone else.
- So the token goes only from the Extension (which holds it) to the App's own origin. CORS, token auth and the App's other origin checks don't change.

## Implementation Decisions

### App
- `WebPage`: `/panel` route as above. `/` and `/index.html` unchanged.

### Web page (web/)
- `api.js`: the token is read from the meta tag, or, when the meta is empty and the page is in a frame, received once from the parent (`tokenReady()`).
- `main.jsx`: renders once the token is known. `embedded` mode (from `/panel`): an "Open in a tab" link by the heading, which asks the parent (`{type: 'dm-open-tab'}`); a 401 says to check the token in the Extension's settings instead of "reload the page".
- `style.css`: below 640 px wide, rows become cards (CSS only, each cell gets a `data-label`); padding shrinks, text stays at the normal size.

### Extension (0.6.0)
- Manifest: `sidePanel` permission, `side_panel.default_path` = `src/sidepanel.html`.
- `sidepanel.html/js/css`: asks the background to start the App (`start-app`, the existing `ensureApp`), shows "Starting the App…" meanwhile, then the App's `/panel` in a full-size iframe. If the App doesn't answer: the start message (same texts as the popup) and a "Try again" button. Not paired or wrong token: the Health text and a "Settings" button. If the App stops while the panel is open (Health goes offline), the message replaces the frame; when Health is paired again, the frame comes back.
- Pure parts in `panel.js` (view for a Health + start outcome, message checks), unit-tested.
- Opening: `chrome.sidePanel.open({windowId})` called straight from the click / command (Chrome needs the user's gesture, so nothing is awaited first). Without `chrome.sidePanel` (older Chrome) it falls back to today's tab.
- "Open in a tab" from the panel: background `open-list-tab` → today's `showList()` (reuses a tab, starts the App).

### Firefox later (not built)
Firefox has `sidebar_action` with the same kind of page: `"sidebar_action": {"default_panel": "src/sidepanel.html"}` and `browser.sidebarAction.open()` from a user action. The panel page only uses `runtime.sendMessage`, `storage` and an iframe + `postMessage`, which Firefox has; `frame-ancestors` already lists `moz-extension:`. Start on demand would need Firefox's own native host registration.

## Testing Decisions
- App: `/panel` has no token, has the frame-ancestors header, refuses a foreign Host; `/` still refuses a frame and still has the token.
- Extension: `panel.js` view and message checks; opening falls back to a tab without `chrome.sidePanel`.
- Real Chrome (Chrome for Testing 160, `.scratch/side-panel/e2e/run.mjs`): the popup button opens the real side panel; it shows the list with a download; Pause from the panel works; narrow layout readable (no sideways scroll at 360 px, text ≥ 14 px) and the wide tab still a table; a website can't frame `/panel` or `/`; App stopped → the panel starts it; App stopped while open → message, then the list again after a start; not set up → "Start it once yourself" and Try again; "Open in a tab" opens the full page.
- Not testable here: Windows, Firefox.
