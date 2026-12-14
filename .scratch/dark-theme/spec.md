# Dark theme

Status: ready-for-human

## Ask
Nicolas (Dec 14): "can we add a dark theme". Everything he sees: the App's page (download list, its Settings, the
side panel), the popup, the Extension's settings. Default follows the system's light or dark mode, with a choice:
Same as the system / Light / Dark, shared between the App's page and the Extension.

## Design
- **Colours**: each stylesheet names its colours once as tokens, `light-dark(<light>, <dark>)` (Chrome 123+).
  `color-scheme: light dark` on `:root` follows the system; `<html data-theme="light|dark">` forces one. Chrome's
  own parts (fields, lists, checkboxes, scroll bars) follow `color-scheme`. Light colours are the ones before,
  except: the page's buttons are drawn by the page (Chrome's dark buttons are a mid grey that red "Delete" text can't
  be read on), and the popup's grey text is a little darker (it was just under the 4.5 contrast mark).
- **One choice, kept by the App**: `Theme` in settings.json ("system" default; "light", "dark"; anything else read
  as "system"). `GET/PUT /api/settings` carry `theme` (400 for another name, nothing changes). The App writes it in
  `<html data-theme="__DM_THEME__">` when it serves `/` and `/panel`, so the page has its colours before it runs.
  The page's Settings checks `/api/settings` again when the page is seen again (focus / visible): its list, and in a
  tab the colours. In the side panel the colours come only from the panel (`dm-theme`).
- **The Extension keeps a copy** in `chrome.storage.local.theme` so its pages have it at once, App running or not.
  Each page loads `theme-boot.js` first (plain script; localStorage copy for no flash) and follows changes.
  On each Health check while paired (`refreshHealth`, not waited for): a choice made in the Extension's settings
  (`themePending`) is sent to the App and cleared once the App takes it (2xx, or 400); otherwise the App's choice is
  copied. A choice made while the App is stopped waits and is sent once it's back. The side panel also hands the
  Extension's theme to its frame (`dm-theme` message, parent only), so the panel never waits on the copy.
- **Not themed**: Chrome notifications (drawn by the system); the on-page "⬇ Download" button stays a dark pill in
  both themes because it sits on the video, like a player's own controls.

## Checks
- App: ThemeTests (default, saved + in both pages, other settings leave it, bad name 400, file cleaned on start).
- Extension: theme.test.js (step: send / copy / nothing; when pending clears). Web: theme.test.js.
- Real Chrome: `.scratch/dark-theme/e2e/run.mjs` (both themes on every surface, sharing both ways, chosen while the
  App is stopped, WCAG contrast of every text on screen).

## Review (separate reviewer, Dec 14)
No high findings. Applied: Settings list kept current when the theme changes elsewhere (1); side panel colours from
the panel only (2); theme encoded when written in the page (3); `--on-accent` fails with the other tokens in a
browser without light-dark() (6). Not applied (reviewer: no): a millisecond race when a choice is made while the
App's is being copied (4), a silent retry while the App can't save (5), page buttons slightly larger in light (7),
no unit test of the background sync (8; covered by the real Chrome check).
