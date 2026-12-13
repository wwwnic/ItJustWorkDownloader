# 01: Search, filters and paging in the database

Spec: `.scratch/download-list-search/spec.md` (part 1)

**What to build:** The database side. `site` and `search_text` columns (with the upgrade of existing rows), one normalising function shared by the column and the query, indexes, the List Version, and the store queries the API needs (running block, keyset pages, refresh through a cursor, count, sites). Remove the whole-list reads from the Tray tooltip and the file name checks.

**Blocked by:** none

**Status:** done (details that changed while building: see the spec, "What changed while building")

- [x] `SearchText.Normalize` (lower case, accents off, `œ`/`æ`/`ß`, non letters and digits → space, spaces collapsed) and `SearchText.Of(download)` (title + file name + site)
- [x] `site` from page URL, else media URL, else referrer; lower case, no leading `www.`
- [x] Columns added one at a time if missing; rows with `search_text IS NULL` filled at startup; rebuilt on every Insert and Update
- [x] Indexes: `(created_at DESC, id DESC)`, `(state, waiting_order)`, `(site)`, `(output_stem COLLATE NOCASE)`
- [x] `ListFilter(Query, States, Site, Since)`; word rule: every word (max 10) `LIKE '%word%'` on `search_text`
- [x] `Running(filter)`, `Page(filter, after, limit)` (keyset on `created_at, id`, limit + 1), `Through(filter, cursor)`, `Count(filter)`, `Sites()`, `CountByState()`
- [x] List Version in memory: raised by Insert, Delete, and an Update that changes state, title, file path or format label; not by progress saves
- [x] `TrayActions.Counts` → `CountByState()`; `StemTaken`, `FilePathTaken`, `FilesOf` → SQL on `output_stem` instead of `All()`
- [x] Tests (`DownloadListSearchTests`): normalising, search rule, upgrade of an old database, filters, paging with a Download added between pages, version rules, sites
- [x] Speed test: 10,000 seeded rows, each query under 50 ms (median of 5 after a warm-up)
- [x] Existing tests still pass
