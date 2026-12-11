# 03: List Formats

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** Through the HTTP API, List Formats for a page URL (+ optional media URL) returns the title and Formats with best first plus an audio-only entry. If the page URL yields nothing, it falls back to the media URL. If neither works, a "not supported" error.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Engine "list Formats" operation (yt-dlp metadata), callers never see flags
- [ ] Response: title + Formats (id, label, approximate size if known), best first
- [ ] Audio-only Format included
- [ ] Page URL fails → media URL tried
- [ ] Both fail → "not supported" error response
- [ ] Tests via HTTP API + fake yt-dlp (extend fake with scenario data only, per 01's contract)

Note: real yt-dlp isn't installed on the dev machine. Formats JSON parsing must be checked against real yt-dlp output before manual testing.
