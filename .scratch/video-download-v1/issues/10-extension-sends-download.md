# 10: Extension sends Download

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** In the popup, clicking a Detected Video asks the App for Formats (spinner while loading), shows them with best preselected, and confirming creates a Download. A duplicate warning offers "download anyway". Clear message when no Formats are found.

**Blocked by:** 03, 08, 09

**Status:** ready-for-human (code done; manual Chrome check left)

- [x] Click Detected Video → List Formats call, spinner shown
- [x] Formats listed, best preselected, audio-only available
- [x] Confirm → Create Download; popup confirms acceptance
- [x] 409 → warning with "download anyway" (resend with force)
- [x] "Not supported" → clear message
- [ ] Manual check in Chrome end-to-end with the App running

## Answer

`POST /api/formats` 200 now also returns `sourceUrl` + `source` (`"page"`|`"media"`): the URL that yielded the Formats. Test: `FormatsTests.Says_which_url_yielded_the_formats`.

Popup sends Create Download with only that URL, in the matching field (`pageUrl` or `mediaUrl`). So a media fallback dedupes by media URL.

Pure logic: `extension/src/picker.js` (+ `picker.test.js`). UI: `popup.js`. Calls: `listFormats` (190s timeout), `createDownload` (10s) in `api.js`.
