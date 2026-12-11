# 04: Download List page

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** A React page served by the App shows the Download List (title, Format, state, progress, speed, size), newest first, updating about once a second by polling. The page authenticates with the token.

**Blocked by:** 02

**Status:** ready-for-agent

- [ ] React app built and served as static files by the App
- [ ] Shows every Download with title, Format, state, progress %, speed, size
- [ ] Polls List Downloads ~1/sec
- [ ] Page can call the API with the token (App's own page is trusted to get it)
- [ ] Manual check: start a Download via API, watch it progress on the page
