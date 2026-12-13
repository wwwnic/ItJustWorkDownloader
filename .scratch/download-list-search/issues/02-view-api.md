# 02: List view API

Spec: `.scratch/download-list-search/spec.md` (part 2)

**What to build:** `GET /api/downloads/view` (running block, a page of rows, `next`, `total`, `version`; `through` for a refresh), `GET /api/downloads/view/running` for the every-second poll, and `GET /api/downloads/sites`. Same filter parameters on all three. Only returned rows are decorated.

**Blocked by:** 01

**Status:** done (details that changed while building: see the spec, "What changed while building")

- [x] Filter parameters `q`, `state` (repeatable), `site`, `since` (ISO); bad value → 400 `{error, message}`
- [x] `view`: `limit` 1..200 (default 50), opaque `after` cursor; `running` and `total` on the first page only
- [x] `view?through=`: rows from the top through the cursor, capped at 2,000
- [x] `view/running` → `{ version, running }`
- [x] `sites` → `[{ site, count }]`, most first
- [x] Rows decorated as in `List()` (live progress, actions, play links), only the returned ones
- [x] `GET /api/downloads` unchanged
- [x] Tests: each endpoint over HTTP with the token (401 without), paging end to end, running rows never in `items`, counting fake: at most `limit` + running file checks per `view`
- [x] Speed test extended to the HTTP calls (first page, series search, running, through 500, sites)
