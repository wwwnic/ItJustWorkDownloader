# 01: Quick Formats: the App lists plain files and HLS streams itself

Spec: `.scratch/fast-formats/spec.md`

**What to build:** A `QuickFormats` module in the App's Engine that lists the Formats of a media URL without yt-dlp when it is a plain video file or an HLS playlist (master or media), through the File Engine with the player's headers. `POST /api/formats` uses it for media URLs before yt-dlp, accepts `kind`, and answers `reader: "app" | "yt-dlp"`. Not quick (DASH, live, no `RESOLUTION`, HTML or error answers, timeout) → yt-dlp as today.

**Blocked by:** none

**Status:** done

- [x] Master playlist: one Format per height, best first, ids `bv*[height=H]+ba/b[height=H]`, audio rendition → `ba`, sizes from bandwidth × duration of the best variant
- [x] Media playlist and plain file: `"Original (ext)"` with `bv*+ba/b`, extracted-audio entry, probed size
- [x] Live, DASH, no RESOLUTION, HTML / error / timeout → yt-dlp on the media URL
- [x] Headers: Referer, Origin, User-Agent sent; cookie only on the media URL's host
- [x] xUnit through the HTTP API (fake yt-dlp + local file server); real yt-dlp resolves the selectors to the same streams

## Answer

- `Engine/QuickFormats.cs`: `ShapeOf` (kind, else URL extension), master (`HlsMaster`), media playlist (`HlsPlaylist.Parse` refuses live / other keys), plain file (File Engine probe, now with `ContentType`; text/HTML/JSON/XML/playlist types refused). 8 s limit; any failure → null → yt-dlp.
- `POST /api/formats` accepts `kind`, answers `reader`.
- Tests: `QuickFormatsTests` (13). Real yt-dlp 2026.12.06 resolves the selectors on the local test media: master → `1800+aud-English`, media playlist → `0`, mp4 → `mp4`, `ba` → `aud-English`.
