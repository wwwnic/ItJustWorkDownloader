# 03: Extension prepares Formats in advance

Spec: `.scratch/fast-formats/spec.md`

**What to build:** The background worker asks the App for the Formats of the active tab's videos 1.5 s after they're spotted (first 3 media entries, plus the page entry for pages playing googlevideo.com streams), at most 2 at once, keeps the answers per tab in session storage for 10 minutes, aborts and drops them when the page changes. The popup draws a ready picker at once, waits for a running request, or asks the worker to start one. Badge green when one is ready. Setting "Prepare video info in advance" (on by default). `kind` sent to the App.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] `prepare.js` (pure): entries to prepare, keys, kept answers, expiry, limits
- [ ] Worker: debounce, active tab only, paired only, 2 at once, abort on page change / tab close, popup requests join running ones
- [ ] Popup: ready / preparing / not asked yet; detail line shows the best quality once ready
- [ ] Badge color, options page switch
- [ ] node --test
