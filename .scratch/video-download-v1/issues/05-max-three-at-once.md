# 05: Max 3 at once

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The Download Scheduler runs at most 3 Downloads at once. Extra Downloads become Waiting and start automatically in the order they were added when a slot frees.

**Blocked by:** 02

**Status:** ready-for-agent

- [ ] 4th Download created while 3 Downloading → Waiting
- [ ] When one finishes or fails, the oldest Waiting starts
- [ ] Tests via HTTP API + fake yt-dlp (hang-until-killed / scripted durations)
