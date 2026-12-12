# 01: One "already downloaded" check (App + Extension)

Status: resolved

Build everything in `../spec.md`: Download History + the one check in the App, 409 `previous` on both create endpoints, `force` and `linkUrl` for File Downloads, the Extension's notification with Download anyway, the popup texts, the icon flash. Tests as listed in the spec, including the real Chrome run.

## Answer

Built as specified.

- App: `history` table in `DownloadStore` (seeded from existing rows on first start), `HistoryKey`, `DownloadScheduler.FindPrevious` used by `Create` and `CreateFile` under the scheduler lock, 409 `previous` on both endpoints, `force` + `linkUrl` on Create File Download. Existing tests that create the same file URL twice on purpose now pass `force`.
- Extension 0.4.0: `fileBody.linkUrl`, `captureOutcome` duplicate, `duplicateText`, "Already downloaded" notification (stays until closed) with Download anyway, ✓ / ! icon flash, popup "Added to your downloads" + Open download list.
- Tests: App 318/318 (8 new in `AlreadyDownloadedTests`), extension 115/115, real Chrome `e2e/run.mjs` 24/24. Older real-Chrome checks: fast-formats 33/33; file-downloads 29/30, its one miss ("server saw 8 connections at once", max=16) fails the same way on master 2a7fa1e, so it isn't from this change. file-downloads G now uses another link (`#big2`), since clicking `#big` again is now "already downloaded".
- A real double click on a link starts only one Chrome download in Chrome 160; the check is exercised with a second click 0.4 s later, the "not sure it started" case.
- Not checked: the notification button press itself (headless Chrome can't press it; the e2e sends the kept request with force the same way), Windows notifications.
