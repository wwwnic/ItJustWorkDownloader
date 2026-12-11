# 05: Max 3 at once

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The Download Scheduler runs at most 3 Downloads at once. Extra Downloads become Waiting and start automatically in the order they were added when a slot frees.

**Blocked by:** 02

**Status:** resolved

- [x] 4th Download created while 3 Downloading → Waiting
- [x] When one finishes or fails, the oldest Waiting starts
- [x] Tests via HTTP API + fake yt-dlp (hang-until-killed / scripted durations)

## Answer

Max = `DownloadScheduler.MaxDownloading` (const 3).

Create always inserts Waiting, then `StartWaiting()` fills free slots oldest first (by id), so a new Download never jumps ahead of older Waiting ones. Create's 201 shows Downloading when it got a slot.

`Finish()` (Done/Failed) frees the slot and calls `StartWaiting()`. Nothing starts once the App is stopping.

Each run has its own `Cancel` (linked to App stop), ready for pause (06).

Tests: `app/DownloadManager.Tests/MaxDownloadingTests.cs`.
