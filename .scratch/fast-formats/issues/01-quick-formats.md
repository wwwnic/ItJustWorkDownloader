# 01: Quick Formats: the App lists plain files and HLS streams itself

Spec: `.scratch/fast-formats/spec.md`

**What to build:** A `QuickFormats` module in the App's Engine that lists the Formats of a media URL without yt-dlp when it is a plain video file or an HLS playlist (master or media), through the File Engine with the player's headers. `POST /api/formats` uses it for media URLs before yt-dlp, accepts `kind`, and answers `reader: "app" | "yt-dlp"`. Not quick (DASH, live, no `RESOLUTION`, HTML or error answers, timeout) → yt-dlp as today.

**Blocked by:** none

**Status:** ready-for-agent

- [ ] Master playlist: one Format per height, best first, ids `bv*[height=H]+ba/b[height=H]`, audio rendition → `ba`, sizes from bandwidth × duration of the best variant
- [ ] Media playlist and plain file: `"Original (ext)"` with `bv*+ba/b`, extracted-audio entry, probed size
- [ ] Live, DASH, no RESOLUTION, HTML / error / timeout → yt-dlp on the media URL
- [ ] Headers: Referer, Origin, User-Agent sent; cookie only on the media URL's host
- [ ] xUnit through the HTTP API (fake yt-dlp + local file server); real yt-dlp resolves the selectors to the same streams
