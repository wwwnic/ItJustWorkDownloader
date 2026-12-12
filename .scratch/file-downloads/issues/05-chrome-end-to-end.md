# 05: Check in real Chrome

Spec: `.scratch/file-downloads/spec.md`

**What to build:** In real Chrome (Chrome for Testing in the cloud), a download from a local test page is captured and completed by the App with Segments; the same with a server without ranges; offline App → Chrome keeps it; App refusal → Chrome restarts it once; switch off → Chrome keeps it; notification click opens the page; Detected Videos still work. Windows checked by hand by the user afterwards.

**Blocked by:** 03, 04

**Status:** resolved

- [x] Captured download with ranges → Done, byte-identical, Chrome's entry erased
- [x] Captured download without ranges → Done over one connection
- [x] App offline → Chrome keeps the download
- [x] App refuses (422) → Chrome restarts it, not captured twice
- [x] Switch off → Chrome keeps the download
- [x] Detected Videos flow unchanged

## Answer

Run on 2026-12-12 in Chrome for Testing 160 (Linux, under Xvfb) with the unpacked Extension and the published App, driven over the DevTools port (Playwright `connectOverCDP` with `noDefaults`, so Chrome's own download handling is untouched; Playwright's own download handling bypasses `onDeterminingFilename`). Script and test site: `.scratch/file-downloads/e2e/` (paths are those of the cloud run). 25/25 checks passed (30/30 after the review fixes):

- 16 MiB file with ranges: captured, shown with 8 connections, server saw 8 requests at once, Done, byte-identical; cookie, referrer and Chrome's user agent reached the server; Chrome's entry erased; notification created.
- File without ranges: Done over 1 connection, byte-identical. Cookie-protected file: Done.
- App refuses (422): Chrome keeps its own download, same name, not restarted, byte-identical; not in the App.
- Form POST download: stays in Chrome with the real file; the App never requests it.
- Switch off, and App offline: Chrome keeps the download.
- Popup switch shows and saves. Detected Videos badge still counts the page's video. App page lists the files with the file icon.
- App stopped during a Captured Download: Paused after restart, resumed to Done, byte-identical.

Not checked here: clicking the notification (it was created, not clicked) and Windows. Nicolas checks Windows by hand.

