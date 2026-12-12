# 02: Page only where it helps (Site Verdicts)

Spec: `.scratch/fast-formats/spec.md`

**What to build:** `POST /api/formats` with a page and a media URL decides from the page host's Site Verdict: *media* → media URL only (page with generic as a last try); *page* → page first, as today; unknown → yt-dlp on the page with `--use-extractors default,-generic` at the same time as the media URL, verdict recorded from the page's outcome. Verdicts in memory, 500 hosts, 24 h. At most 3 yt-dlp format listings at once.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Parallel first try, verdict recorded, page result preferred when a real extractor worked
- [ ] Media verdict skips the page; page verdict tries it first; both failing → page with generic, error as today
- [ ] Page-only requests unchanged (generic included)
- [ ] 3-at-once limit for yt-dlp listings
- [ ] Fake yt-dlp understands `--use-extractors` (scenario `GenericOnly`)
- [ ] xUnit for each order and the limit
