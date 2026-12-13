# 02: List view API

Spec: `.scratch/download-list-search/spec.md` (part 2)

**What to build:** `GET /api/downloads/view` (running block, a page of rows, `next`, `total`, `version`; `through` for a refresh), `GET /api/downloads/view/running` for the every-second poll, and `GET /api/downloads/sites`. Same filter parameters on all three. Only returned rows are decorated.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Filter parameters `q`, `state` (repeatable), `site`, `since` (ISO); bad value → 400 `{error, message}`
- [ ] `view`: `limit` 1..200 (default 50), opaque `after` cursor; `running` and `total` on the first page only
- [ ] `view?through=`: rows from the top through the cursor, capped at 2,000
- [ ] `view/running` → `{ version, running }`
- [ ] `sites` → `[{ site, count }]`, most first
- [ ] Rows decorated as in `List()` (live progress, actions, play links), only the returned ones
- [ ] `GET /api/downloads` unchanged
- [ ] Tests: each endpoint over HTTP with the token (401 without), paging end to end, running rows never in `items`, counting fake: at most `limit` + running file checks per `view`
- [ ] Speed test extended to the HTTP calls (first page, series search, running, through 500, sites)
