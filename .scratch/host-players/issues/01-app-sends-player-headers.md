# 01: The App sends the player's headers to yt-dlp

Spec: `.scratch/host-players/spec.md`

**What to build:** List Formats and Create Download accept optional `referrer`, `origin`, `userAgent`, `cookies`, applied when the media URL is used. yt-dlp gets `--referer`, `--user-agent`, `--add-headers Origin:…` and a temporary cookie file scoped to the media URL's host. Video Downloads keep the headers (new `origin` column) for pause, resume, retry and restarts; cookies cleared at Done.

**Blocked by:** none

**Status:** resolved

- [x] List Formats: page URL tried bare, media URL with the headers
- [x] Create Download from the media URL stores the headers; from the page URL stores none
- [x] Download passes the headers on every run (first, resume, retry, after restart)
- [x] Cookies never on the command line; cookie file deleted after yt-dlp exits
- [x] Cookies cleared when Done; no headers → arguments unchanged
- [x] Tests via HTTP API + fake yt-dlp

## Answer

API: `POST /api/formats` and `POST /api/downloads` take optional `referrer`, `origin`, `userAgent`, `cookies` (blank values are dropped). They are used only for the media URL; a page URL is always tried bare. yt-dlp gets `--referer`, `--user-agent`, `--add-headers Origin:…` and `--cookies <temp file>` (Netscape format, scoped to the media URL's host, Secure when https, mode 0600, deleted in a `finally`). Video Downloads store Referrer, Origin, UserAgent and Cookies only when created from the media URL (new `origin` column); Cookies are cleared at Done. Tests: `HostPlayerTests` (fake yt-dlp logs argv and the cookie file contents).

Code review fixes (host-only cookies, cookies cleared on Fail, header checks, leftover files):
- yt-dlp's cookie jar sends a cookie that names no domain to every subdomain of its host. The App now passes `--plugin-dirs <settings dir>/yt-dlp/plugins` with a small plugin that makes such cookies host-only (Python's `DomainStrictNonDomain`), as Chrome does. Checked with real yt-dlp 2026.12.6 through the App: a redirect from `media.test` to `sub.media.test` no longer carries the cookie. Needs a yt-dlp with `--plugin-dirs` (2025 or later).
- Cookie files are written in `<settings dir>/yt-dlp/cookies` (0700), and any left there by a killed App are deleted at start, along with the old `dm-cookies-*.txt` in the temp folder.
- A Failed video forgets its cookies (a new click in the Extension sends fresh ones); Paused keeps them to resume. SQLite runs with `secure_delete` so cleared values are overwritten.
- `RequestHeaders.From` drops values with control characters, a Referer that isn't an absolute http(s) URL and an Origin that isn't `scheme://host[:port]`.

