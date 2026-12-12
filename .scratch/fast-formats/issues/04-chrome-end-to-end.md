# 04: Check in real Chrome, timings before and after

Spec: `.scratch/fast-formats/spec.md`

**What to build:** `.scratch/fast-formats/e2e/run.mjs`: Chrome for Testing with the Extension and the real App + yt-dlp against the delayed local site (`server.mjs`): background preparing, green badge, instant picker, no double request, abort on leaving, 8-video page limited to 3, hosting player with Referer check, Download from the prepared picker completes. Record List Formats timings before (ea9e970) and after with `measure.sh`, and the popup's click-to-picker time.

**Blocked by:** 02, 03

**Status:** ready-for-agent

- [ ] run.mjs passes twice
- [ ] Timings recorded below

## Timings
