# 04: Download List page

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** A React page served by the App shows the Download List (title, Format, state, progress, speed, size), newest first, updating about once a second by polling. The page authenticates with the token.

**Blocked by:** 02

**Status:** resolved

- [x] React app built and served as static files by the App
- [x] Shows every Download with title, Format, state, progress %, speed, size
- [x] Polls List Downloads ~1/sec
- [x] Page can call the API with the token (App's own page is trusted to get it)
- [x] Manual check: start a Download via API, watch it progress on the page (real yt-dlp; page rendered in headless Edge, 20.6 % → 33.6 % between dumps; no human visual check yet)

Notes: token injected into served index.html (`<meta name="dm-token">`) only for loopback Host + same-origin/direct navigation. Bundle builds into `app/DownloadManager.App/wwwroot/` (git-ignored); see `web/README.md`. Per-row action slot for 06/07: `web/src/RowActions.jsx`.
