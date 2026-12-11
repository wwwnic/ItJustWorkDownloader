# 06: Pause / resume / retry

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The user can pause, resume and retry Downloads from the Download List page, following the spec's state machine. Failed Downloads show their error message. On App startup, Downloading and Waiting Downloads become Paused.

**Blocked by:** 04, 05

**Status:** ready-for-agent

- [ ] Pause: Downloading/Waiting → Paused; Engine run cancelled, partial files kept
- [ ] Resume: Paused → Waiting (scheduler picks it up; yt-dlp continue behaviour)
- [ ] Retry: Failed → Waiting
- [ ] Invalid transition → 409
- [ ] Startup: Downloading, Waiting → Paused
- [ ] Page: pause / resume / retry buttons per row; Failed rows show error message
- [ ] Tests via HTTP API + fake yt-dlp
