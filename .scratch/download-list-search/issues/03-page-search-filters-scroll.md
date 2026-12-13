# 03: The page: search box, filters, loading as you scroll

Spec: `.scratch/download-list-search/spec.md` (part 3)

**What to build:** The Download List page on the new API. Search box and filters above the list, the running block on top, 50 rows at a time loaded as you scroll, the every-second poll on `view/running` with a refresh of what's shown when the version changes. Works in a tab and in the Side Panel (narrow layout).

**Blocked by:** 02

**Status:** done (details that changed while building: see the spec, "What changed while building")

- [x] `web/src/listQuery.js` (pure, `node --test`): filter ↔ address, date choice → `since` in local time, refresh decision from the version, merging a `through` answer (order kept, deleted ids dropped)
- [x] Bar: search box (250 ms after the last key, Escape clears, `/` focuses), State chips (All, Running, Paused, Done, Failed), Site select with counts, Date select (Any time, Today, Last 7 days, Last 30 days, This year)
- [x] Count line: "128 Downloads", or "30 match · Clear" when searching or filtering
- [x] Running block on top, then the rest newest first; no running block when the State filter excludes it
- [x] `IntersectionObserver` loads the next 50 about a screen before the end; "Loading…" while it comes; new search or filter starts over at the top
- [x] Poll every second (`setTimeout` after each answer) on `view/running`; version changed → one `through` call; scroll position kept; rows memoised
- [x] Search and filters in the address in a tab (`replaceState`), in `sessionStorage` in the Side Panel's frame
- [x] Empty states: no Downloads (today's text), nothing matches ("Nothing matches "…". Clear the search.")
- [x] Narrow (≤ 640 px): search full width, chips scroll sideways, Site and Date side by side, cards as today
- [x] `GLOSSARY.md`: Search, Running block
- [x] `WebPageTests` still pass; web build has no new dependency
