# 06: Pause / resume / retry

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The user can pause, resume and retry Downloads from the Download List page, following the spec's state machine. Failed Downloads show their error message. On App startup, Downloading and Waiting Downloads become Paused.

**Blocked by:** 04, 05

**Status:** resolved

- [x] Pause: Downloading/Waiting → Paused; Engine run cancelled, partial files kept
- [x] Resume: Paused → Waiting (scheduler picks it up; yt-dlp continue behaviour)
- [x] Retry: Failed → Waiting
- [x] Invalid transition → 409
- [x] Startup: Downloading, Waiting → Paused
- [x] Page: pause / resume / retry buttons per row; Failed rows show error message
- [x] Tests via HTTP API + fake yt-dlp

## Answer

API: POST `/api/downloads/{id}/pause|resume|retry` → 200 + Download; unknown id → 404; wrong state → 409 `{error:"invalid_transition",message}`.
Pause of a Downloading Download answers after yt-dlp has exited (Paused). Pause racing a natural end → 409.

Resume/retry put the Download at the BACK of the Waiting queue: new `queue_order` column (added by `ALTER TABLE` on old databases, backfilled = id). Retry clears the error message. Same output stem → `--continue`.

Startup: `DownloadScheduler.StartAsync` turns Downloading/Waiting into Paused.

For 07: `DownloadScheduler.StopRunAsync(id)` kills yt-dlp and awaits its exit (files unlocked), frees the slot (next Waiting starts) and leaves the row **Paused**. Returns false if it wasn't running. Do the delete itself under the scheduler `gate`, re-checking state, so a resume can't slip in between.

Real yt-dlp (merged `397+251`): resume works in stream 1, stream 2 and during the merge. Details + one transient 403 in `app/FakeYtDlp/README.md`.

Tests: `app/DownloadManager.Tests/PauseResumeRetryTests.cs`. Page: `web/src/RowActions.jsx`.
