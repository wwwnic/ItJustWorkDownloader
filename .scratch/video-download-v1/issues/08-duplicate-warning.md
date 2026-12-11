# 08: Duplicate warning

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** Create Download for a video already in the Download List (same page URL, or same media URL when there's no page URL) returns 409 with the existing Download, unless the "force" flag is set.

**Blocked by:** 02

**Status:** ready-for-agent

- [ ] Duplicate without force → 409 + existing Download
- [ ] Duplicate with force → new Download created
- [ ] Applies regardless of the existing Download's state
- [ ] Tests via HTTP API
