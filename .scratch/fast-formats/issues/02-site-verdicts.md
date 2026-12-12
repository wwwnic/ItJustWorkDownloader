# 02: Page only where it helps (Site Verdicts)

Spec: `.scratch/fast-formats/spec.md`

**What to build:** `POST /api/formats` with a page and a media URL decides from the page host's Site Verdict: *media* → media URL only (page with generic as a last try); *page* → page first, as today; unknown → yt-dlp on the page with `--use-extractors default,-generic` at the same time as the media URL, verdict recorded from the page's outcome. Verdicts in memory, 500 hosts, 24 h. At most 3 yt-dlp format listings at once.

**Blocked by:** 01

**Status:** done

- [x] Parallel first try, verdict recorded, page result preferred when a real extractor worked
- [x] Media verdict skips the page; page verdict tries it first; both failing → page with generic, error as today
- [x] Page-only requests unchanged (generic included)
- [x] 3-at-once limit for yt-dlp listings
- [x] Fake yt-dlp understands `--use-extractors` (scenario `GenericOnly`)
- [x] xUnit for each order and the limit

## Answer

- `Http/FormatsEndpoint.cs`: `FormatLister` (the order) and `SiteVerdicts` (in memory, `TimeProvider`, 500 hosts, 24 h). In the unknown case only Quick Formats runs beside the page; yt-dlp on the media URL waits for the page's outcome.
- `YtDlpEngine.ListFormatsAsync(..., realExtractorsOnly)` adds `--use-extractors default,-generic`; a semaphore keeps 3 listings at once.
- Fake yt-dlp: `GenericOnly`, `InfoDelayMs`, `--use-extractors`.
- Tests: `SiteVerdictTests` (8); two `FormatsTests` updated (a failing page is now asked twice: real extractors, then generic as the last try; one site's verdict applies to its other pages).
