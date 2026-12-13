# 01: Search, filters and paging in the database

Spec: `.scratch/download-list-search/spec.md` (part 1)

**What to build:** The database side. `site` and `search_text` columns (with the upgrade of existing rows), one normalising function shared by the column and the query, indexes, the List Version, and the store queries the API needs (running block, keyset pages, refresh through a cursor, count, sites). Remove the whole-list reads from the Tray tooltip and the file name checks.

**Blocked by:** none

**Status:** ready-for-agent

- [ ] `SearchText.Normalize` (lower case, accents off, `œ`/`æ`/`ß`, non letters and digits → space, spaces collapsed) and `SearchText.Of(download)` (title + file name + site)
- [ ] `site` from page URL, else media URL, else referrer; lower case, no leading `www.`
- [ ] Columns added one at a time if missing; rows with `search_text IS NULL` filled at startup; rebuilt on every Insert and Update
- [ ] Indexes: `(created_at DESC, id DESC)`, `(state, waiting_order)`, `(site)`, `(output_stem COLLATE NOCASE)`
- [ ] `ListFilter(Query, States, Site, Since)`; word rule: every word (max 10) `LIKE '%word%'` on `search_text`
- [ ] `Running(filter)`, `Page(filter, after, limit)` (keyset on `created_at, id`, limit + 1), `Through(filter, cursor)`, `Count(filter)`, `Sites()`, `CountByState()`
- [ ] List Version in memory: raised by Insert, Delete, and an Update that changes state, title, file path or format label; not by progress saves
- [ ] `TrayActions.Counts` → `CountByState()`; `StemTaken`, `FilePathTaken`, `FilesOf` → SQL on `output_stem` instead of `All()`
- [ ] Tests (`DownloadListSearchTests`): normalising, search rule, upgrade of an old database, filters, paging with a Download added between pages, version rules, sites
- [ ] Speed test: 10,000 seeded rows, each query under 50 ms (median of 5 after a warm-up)
- [ ] Existing tests still pass
