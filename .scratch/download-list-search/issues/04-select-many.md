# 04: Select many

Spec: `.scratch/download-list-search/spec.md` (part 4)

**What to build:** A checkbox on each row, "Select all N results", a selection bar with Pause, Resume, Retry, Open folder and Delete (with a confirmation that says how many and offers "also delete their files"), and the `POST /api/downloads/bulk` endpoint that runs the existing per-row actions for a list of ids or for the current search and filters.

**Blocked by:** 02, 03

**Status:** done (details that changed while building: see the spec, "What changed while building")

- [x] `POST /api/downloads/bulk`: `action`, `deleteFile`, either `ids` (≤ 10,000) or `filter` + `except`; both or neither → 400; unknown ids and rows whose state doesn't allow it are skipped
- [x] Each row through the existing scheduler method (same rules and locks); answer `{ done, skipped, filesNotDeleted, foldersOpened }`
- [x] Open folder: once per distinct folder of the selected Done Downloads with a file
- [x] Page: checkbox per row and card; Shift+click range (wide); selection bar (top wide, stuck to the bottom narrow) with "N selected", actions with their counts, Clear selection
- [x] "Select all N results" = the current filter minus unchecked rows (also rows not loaded); a new search or filter clears the selection
- [x] Delete dialog: "Delete N Downloads from the list?", "also delete their files" (off), Delete / Cancel; one message listing files that couldn't be deleted
- [x] More than 5 distinct folders → "Open N folders?" first
- [x] Selection model in `listQuery.js` (or `selection.js`) with `node --test`: toggle, range, all-results minus exceptions, cleared on new search
- [x] App tests: bulk by ids, by filter with except, skipped counts, delete with and without files (Download History kept), folders opened once each (`RecordingFolderOpener`), 400 cases
- [x] `GLOSSARY.md`: Selection
