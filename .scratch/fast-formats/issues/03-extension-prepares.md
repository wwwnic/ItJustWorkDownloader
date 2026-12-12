# 03: Extension prepares Formats in advance

Spec: `.scratch/fast-formats/spec.md`

**What to build:** The background worker asks the App for the Formats of the active tab's videos 1.5 s after they're spotted (first 3 media entries, plus the page entry for pages playing googlevideo.com streams), at most 2 at once, keeps the answers per tab in session storage for 10 minutes, aborts and drops them when the page changes. The popup draws a ready picker at once, waits for a running request, or asks the worker to start one. Badge green when one is ready. Setting "Prepare video info in advance" (on by default). `kind` sent to the App.

**Blocked by:** 01

**Status:** done

- [x] `prepare.js` (pure): entries to prepare, keys, kept answers, expiry, limits
- [x] Worker: debounce, active tab only, paired only, 2 at once, abort on page change / tab close, popup requests join running ones
- [x] Popup: ready / preparing / not asked yet; detail line shows the best quality once ready
- [x] Badge color, options page switch
- [x] node --test

## Answer

- `extension/src/prepare.js` (pure, `prepare.test.js`): entries to prepare (first 3 media entries; the page entry when the page played a googlevideo.com stream or its address is itself a video file or playlist), keys, kept answers (Formats and "not supported", 10 min), 2 at once, pruning, ready count, detail text.
- `background.js`: debounce 1.5 s after a *new* Detected Video (repeated range requests don't restart it), tab activation and the App becoming paired schedule it; active tab, paired and setting on; requests in memory with an AbortController, aborted and dropped when the tab no longer lists the entry; `prepared` in `chrome.storage.session`; message `formats` for popup clicks (kept answer, the running request's, or a new uncounted one). Stale "preparing" hints cleared when the worker starts.
- `tabs.js`: `pagePlayer` flag (`pagePlayerSeen`), reset with the page.
- `popup.js`: reads `prepared` from session storage, detail line "Stream · master.m3u8 · up to 720p" kept live; a ready entry draws the picker without a spinner; otherwise asks the worker, and the App directly if the worker can't be reached.
- `api.js`: `listFormats` sends `kind` (with a media URL) and takes an abort signal. `health.js`: green badge when one entry is ready. Settings page: "Prepare video info in advance" (`prepareEnabled`, on).
- Manifest 0.3.0.
