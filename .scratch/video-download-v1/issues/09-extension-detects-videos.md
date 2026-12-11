# 09: Extension detects videos

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** A Chrome Manifest V3 Extension that spots Detected Videos on each tab (sniffed .mp4/.webm/.m3u8/video responses, plus the page URL itself), shows a badge count, lists the current tab's Detected Videos in its popup, and shows "offline" when the App's Health check fails. A settings page stores the token and port and shows pairing status.

**Blocked by:** 01

**Status:** resolved (manual Chrome check pending)

- [ ] Background worker records Detected Videos per tab, deduped by URL
- [ ] Tab navigation clears its Detected Videos
- [ ] Badge shows count; "offline" style when Health fails or token wrong
- [ ] Popup lists current tab's Detected Videos with readable labels
- [ ] Settings page: token + port, pairing status
- [ ] Manual check: load unpacked in Chrome, open a video page, see badge + list
