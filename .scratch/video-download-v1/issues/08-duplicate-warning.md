# 08: Duplicate warning

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** Create Download for a video already in the Download List (same page URL, or same media URL when there's no page URL) returns 409 with the existing Download, unless the "force" flag is set.

**Blocked by:** 02

**Status:** resolved

- [x] Duplicate without force → 409 + existing Download
- [x] Duplicate with force → new Download created
- [x] Applies regardless of the existing Download's state
- [x] Tests via HTTP API

## Answer

`POST /api/downloads` duplicate → 409:

`{ "error": "duplicate", "message": "...", "download": { <same shape as List Downloads item> } }`

Resend with `"force": true` → 201 + new Download.

Duplicate key: request has page URL → match existing page URL; else match existing media URL. Any state. Newest match returned.

URL normalisation: trim + drop `#fragment`. Otherwise exact (case-sensitive, query kept).

Check lives in `DownloadEndpoints` (not scheduler). Tests: `app/DownloadManager.Tests/DuplicateTests.cs`.
