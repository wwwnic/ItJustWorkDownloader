# 05: Real browser check with thousands of rows, and by hand

Spec: `.scratch/download-list-search/spec.md` (Testing Decisions)

**What to build:** `.scratch/download-list-search/e2e/run.mjs` on Chrome for Testing (Linux), like the earlier e2e scripts, with a seed of 5,000 Downloads; then a short checklist for Nicolas with his real list.

**Blocked by:** 03, 04

**Status:** done (e2e: `e2e/run.mjs`, 18/18); ready-for-human (by hand, on Windows)

- [x] Seed script: fresh settings folder, `downloads.db` with 5,000 Downloads (a 30-episode series, accents, 60 sites, a few Failed and Paused), App started on it
- [x] First rows visible within 1 s of opening the page
- [x] "show s01" → the 30 episodes and "30 match"
- [x] Scroll to the end: all 5,000 loaded, none twice; no long task over 200 ms while a Download runs
- [x] A Download created during the run shows in the running block, then moves into the list when Done, without the page jumping
- [x] Select all 30 results → Delete → gone, count updated, Download History kept
- [x] Reload keeps the search (address)
- [x] 380 px wide: bar and cards fit, no sideways scrolling of the page

By hand (Nicolas, Windows and Linux, real list):

- [ ] Side Panel: search, filters, scrolling, selecting, all usable at its width
- [ ] A series spread over two sites: the search finds both parts; the Site filter narrows to one
- [ ] Searching while a Download finishes: the row moves without losing the search or the scroll
- [ ] Delete a selection with "also delete their files" while one file is open in VLC: the message names it
