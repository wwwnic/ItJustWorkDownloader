# 10: Extension sends Download

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** In the popup, clicking a Detected Video asks the App for Formats (spinner while loading), shows them with best preselected, and confirming creates a Download. A duplicate warning offers "download anyway". Clear message when no Formats are found.

**Blocked by:** 03, 08, 09

**Status:** ready-for-agent

- [ ] Click Detected Video → List Formats call, spinner shown
- [ ] Formats listed, best preselected, audio-only available
- [ ] Confirm → Create Download; popup confirms acceptance
- [ ] 409 → warning with "download anyway" (resend with force)
- [ ] "Not supported" → clear message
- [ ] Manual check in Chrome end-to-end with the App running
