# Spec: find any Download fast, even with thousands in the list

Status: ready-for-human (built on branch download-list-search; Nicolas tests on Windows)

## Problem Statement

Over the years the Download List will hold thousands of Downloads (5,000 after five years is a fair guess). Two things go wrong then.

**It gets slow.** Today the page asks the App for the whole Download List every second (`GET /api/downloads`, `POLL_MS = 1000`) and draws every row. For each row the App reads the database and checks the file on disk (`Decorate`, `File.Exists`), so 5,000 Downloads means 5,000 rows read, 5,000 file checks and a few MB of JSON every second, and a page with 5,000 table rows redrawn every second. The Tray Icon's tooltip and every new Download also read the whole list (`store.All()` in `TrayActions.Counts` and in the file name checks).

**It gets hard to find things.** The only search is the browser's own find (Ctrl+F), which jumps to one match at a time. A whole series of 30 episodes means pressing Enter 30 times, and there is no way to act on all of them at once.

## Solution

1. **Search box** above the list. Typing "show s01" shows every Download whose title, file name or site contains both words, at once, in list order. Case and accents don't matter ("episode" finds "Épisode").
2. **Quick filters** beside it: state (All, Running, Paused, Done, Failed), site (a list of the sites in the Download List, most used first) and date (Any time, Today, Last 7 days, Last 30 days, This year). They combine with the search.
3. **Loads as you scroll.** The page asks the App for 50 rows at a time and asks for the next 50 when you near the bottom. Downloading and Waiting Downloads always stay on top, whatever you scrolled. The live updates (progress every second) only fetch those running rows, plus a refresh of what's on screen when something changed.
4. **Select many.** A checkbox on each row and a "Select all N results" box, then Delete (with "also delete their files"), Pause, Resume, Retry and Open folder for the whole selection in one go.

The search, filters and paging all run in the App's database (SQLite), so the page stays fast however long the list gets. The existing `GET /api/downloads` stays as it is (tests and scripts use it); the page stops calling it.

Tickets: 01 the database side, 02 the API, 03 the page (search, filters, scrolling), 04 select many, 05 the check in a real browser with thousands of rows.

## User Stories

1. As a user, I want the Download List to open quickly and scroll smoothly with thousands of Downloads, so that it stays pleasant to use for years.
2. As a user, I want to type a few words and see every matching Download at once, so that I find a whole series without pressing Enter for each episode.
3. As a user, I want the search to ignore case and accents, so that I don't have to remember how a title was written.
4. As a user, I want the search to look at the title, the file name and the site, so that I find a Download whichever of those I remember.
5. As a user, I want to filter by state, so that I can see only what failed or only what's paused.
6. As a user, I want to filter by site, so that I can see everything I took from one site.
7. As a user, I want to filter by date, so that I can find what I downloaded this week.
8. As a user, I want running Downloads to stay on top, so that I always see what's in progress.
9. As a user, I want more rows to appear as I scroll, so that I never wait for thousands of rows I won't look at.
10. As a user, I want to see how many Downloads match, so that I know whether the series is complete.
11. As a user, I want to select many Downloads, or every result of a search, so that I can act on a whole series at once.
12. As a user, I want to delete a selection (and optionally its files) with one confirmation that says how many, so that I can clean up quickly without deleting more than I meant.
13. As a user, I want to pause, resume, retry or open the folder of a selection, so that I don't repeat the same click 30 times.
14. As a user, I want all of this to work in the Side Panel too, so that the narrow view isn't left behind.
15. As a user, I want my search and filters kept when I reload the page, so that I don't type them again.

## Implementation Decisions

### 1. Database (`DownloadStore`)

- **New columns** on `downloads`, added like the earlier upgrades (each column on its own, `IF !HasColumn`), filled for existing rows at startup (`WHERE search_text IS NULL`):
  - `site TEXT NULL`: the host of the page URL, else the media URL, else the referrer, lower case, without a leading `www.` (`youtube.com`, `cdn.example.net`). Null when there is no usable URL.
  - `search_text TEXT NULL`: what the search looks at, built in C# by one function (`SearchText.Of(download)`): title + file name (`Path.GetFileName(FilePath ?? OutputStem)`) + site, normalised. Rebuilt on every Insert and Update (the title and file name can change; it costs nothing).
- **Normalising** (`SearchText.Normalize`, used for the column and for what the user types): lower case (invariant), accents removed (Unicode FormD, drop non-spacing marks; `œ`→`oe`, `æ`→`ae`, `ß`→`ss`), and every character that isn't a letter or digit becomes a space, then spaces collapsed. So `Show.Name.S01E02.1080p.mkv` is stored as `show name s01e02 1080p mkv` and "Show S01" finds it.
- **Search rule**: the typed text is normalised and split into words; a row matches when every word appears in `search_text` (`search_text LIKE '%' || $w1 || '%' AND ...`; normalising already turned `%` and `_` into spaces, so no escaping is needed). At most 10 words. No ranking: results keep the list order. "s01" finds "s01e02"; "s1" doesn't find "s01" (see Later).
- **Why not FTS5**: SQLite's full-text index finds whole words or prefixes only ("01" wouldn't find "s01e02"), needs triggers or a second table kept in step, and isn't needed: a `LIKE` scan of 5,000 short strings takes about a millisecond. The speed test (below) holds us to it; FTS5 is the answer if a list ever reaches hundreds of thousands.
- **Indexes**: `downloads_created ON downloads (created_at DESC, id DESC)` (the list order and paging), `downloads_state ON downloads (state, waiting_order)` (running block, state filter, `OldestWaiting`), `downloads_site ON downloads (site)` (site filter and site list). `output_stem` lookups get `downloads_stem ON downloads (output_stem COLLATE NOCASE)`.
- **List Version**: a number kept in memory by the store, raised on Insert, Delete, and on an Update that changes the state, title, file path or format label. Progress saves (every few seconds while Downloading) don't raise it. The page uses it to know when the rows it shows are out of date (part 3). Starts at 1 on every App start, so a page that saw an older App refreshes once.
- **Queries** (one filter record `ListFilter(Query, States, Site, Since)` shared by all):
  - `Running(filter)`: Downloading then Waiting (by `waiting_order`), matching the filter. Never paged: it's at most a few dozen rows.
  - `Page(filter, after, limit)`: the other rows (Paused, Done, Failed) matching the filter, newest first, after a cursor (keyset paging: `(created_at, id) < ($at, $id)`), `limit` + 1 read to know whether there's more. Keyset, not `OFFSET`, so page 80 is as fast as page 1 and a new Download arriving doesn't shift rows between pages.
  - `Through(filter, cursor)`: the same rows from the top through a cursor (refreshing what the page already shows).
  - `Count(filter)`: how many rows match (running ones included).
  - `Sites()`: each site with its number of Downloads, most first.
  - `CountByState()`: Downloading and Waiting counts (Tray tooltip).
- **No more whole-list reads in hot paths**: `TrayActions.Counts` uses `CountByState()`; the file name clash checks (`StemTaken`, `FilePathTaken`, `FilesOf` on delete) ask SQL for the few rows whose `output_stem` starts with the stem instead of filtering `All()` in C#. `All()` stays for startup (`StartAsync`) and `GET /api/downloads`.

### 2. HTTP API

All under `/api` with the token, as today. Filter parameters, the same on every call below: `q` (search text), `state` (repeatable: `Downloading`, `Waiting`, `Paused`, `Done`, `Failed`; the page's "Running" sends the first two), `site`, `since` (ISO time; the page computes "Today" etc. in local time and sends the instant). A bad value → 400 with the usual `{error, message}`.

- `GET /api/downloads/view?{filter}&limit=50&after={cursor}` → `{ version, running: [Download], items: [Download], next: cursor|null, total }`.
  - `running` and `total` only on the first page (no `after`); later pages answer `items` and `next`.
  - `limit` 1..200, default 50. The cursor is opaque to the page (`created_at` and id, base64).
  - `through={cursor}` instead of `after`/`limit`: every row from the top through that cursor (the page's refresh), plus `running`, `total`, `next`. Capped at 2,000 rows; beyond that the page starts over from the top.
  - Rows are the same Download JSON as today, decorated the same way (live progress, `actions`, play links), so the row components don't change. Only the returned rows are decorated (at most `limit` file checks).
- `GET /api/downloads/view/running?{filter}` → `{ version, running }`. The page's every-second poll: cheap whatever the list size.
- `GET /api/downloads/sites` → `[{ site, count }]`, most Downloads first.
- `POST /api/downloads/bulk` (part 4) → see below.
- Unchanged: `GET /api/downloads` (whole list), every per-row endpoint, the Extension's calls.

### 3. The page: search, filters, scrolling

- **Layout** (wide): under the title, one bar: search box (grows, placeholder "Search title, file name or site"), then State chips (All, Running, Paused, Done, Failed; one at a time), Site select ("All sites", then each site with its count), Date select. A line under the bar: "128 Downloads" or, when searching or filtering, "30 match · Clear" (Clear empties the search and resets the filters).
- **Narrow** (the Side Panel, ≤ 960 px since building; was 640 px): the search box takes the full width; under it the State chips in one row that scrolls sideways, then Site and Date side by side. Rows stay cards as today.
- **Typing**: the search runs 250 ms after the last key (no button, no Enter needed); Escape clears it. `/` focuses the box when focus isn't in a field.
- **Kept on reload**: in a tab, search and filters live in the page's address (`?q=show+s01&state=Done`, `history.replaceState`), so a reload or a bookmark keeps them. In the Side Panel's frame, in `sessionStorage`, so they survive the panel's reloads until Chrome closes.
- **Order on screen**: the running block (Downloading, then Waiting in start order) on top, then the rest newest first. When the State filter excludes running states, no running block.
- **Scrolling**: the first call loads the running block and 50 rows. An `IntersectionObserver` on a marker near the end of the list asks for the next 50 (`after=next`) when it comes within about a screen of view. "Loading…" under the list while a page is on its way; nothing more when `next` is null. A new search or filter starts over from the top and scrolls back up. No virtual list: 50 rows at a time stay light, and someone who scrolls through all 5,000 still has a usable page (the speed check below loads 5,000 rows in the page).
- **Live updates**: every second (as today, `setTimeout` after each answer) the page calls `view/running` with the current filter and replaces the running block. When the answer's `version` differs from the one the page holds, it also refreshes what it shows with `through=<last loaded cursor>` (one call, the rows already on screen, in their new state): a Download that finished moves from the running block into the list, a deleted one disappears, a new one appears on top. The scroll position is kept (rows are keyed by id; the page doesn't jump). Row components are memoised (`React.memo` on a row whose JSON didn't change), so the every-second update only redraws the running rows.
- **Empty states**: no Downloads at all → today's text. Nothing matches → "Nothing matches "show s01". Clear the search." Error → today's error line.
- **Row actions** (Pause, Delete, …) call `onChanged` as today, which now does the version-driven refresh.
- Plain React and CSS, no new library.

### 4. Select many

- **Checkbox** at the start of each row (each card on narrow). Clicking it selects the row; Shift+click selects every row between the last one clicked and this one (wide view only).
- **Selection bar** appears when at least one row is selected, above the list (wide) or stuck to the bottom of the panel (narrow): "3 selected", then the actions, then "Clear selection". The search bar's line shows "Select all 30 results" when some but not all results are selected; with it the selection is "every row matching the current search and filters" (also rows not loaded yet), minus any you then uncheck. Changing the search or a filter clears the selection.
- **Actions** (each shows how many selected rows it applies to, and is hidden when none):
  - **Pause** (Downloading, Waiting), **Resume** (Paused), **Retry** (Failed): the existing transitions, row by row.
  - **Open folder**: opens the folder of each selected Done Download that has a file, once per distinct folder (a series in one folder opens one window). More than 5 distinct folders → "Open 12 folders?" first.
  - **Delete**: a dialog "Delete 30 Downloads from the list?" with the "also delete their files" checkbox (off by default) and Delete / Cancel. Deleting from the list keeps the Download History, as today. When files couldn't be deleted (in use), one message lists those titles.
- **API**: `POST /api/downloads/bulk` with `{ action: "pause"|"resume"|"retry"|"open-folder"|"delete", deleteFile?: bool, ids?: [id], filter?: {q, state, site, since}, except?: [id] }`. Either `ids` (at most 10,000) or `filter` (+ `except`), not both → 400 otherwise. The App resolves the filter at the time of the call, then runs the existing scheduler method for each row (same rules and locks as one click), skipping rows whose state doesn't allow the action. Answer `{ done, skipped, filesNotDeleted: [{id, title}], foldersOpened }`. One call, so 30 deletes don't mean 30 requests; rows are handled one after another (no new parallelism in the scheduler).
- Row actions on a single row stay exactly as they are.

### Glossary

Add **Search** (words typed above the Download List; a Download matches when its title, file name or site contains every word, ignoring case and accents), **Running block** (the Downloading and Waiting Downloads, always shown on top of the Download List) and **Selection** (the Downloads ticked in the list, or "all results" of the current search and filters). Keep "Running" in the State filter's chip label only (the glossary's state names stay Downloading and Waiting).

### Not changed

The Download states and transitions, the Download History and the "already downloaded" check, `GET /api/downloads`, the Extension (it doesn't read the list), the Side Panel's token handoff, Linux and Windows behaviour (nothing here is OS-specific).

## Testing Decisions

Through the App's public seams, as before: the in-process test host (`AppFactory`) over HTTP, and the store directly for the speed test.

- **App** (`DownloadListSearchTests`):
  - Normalising: case, accents (`Épisode`, `Ça`, `œ`), separators (`Show.Name.S01E02.mkv`), empty and whitespace-only queries.
  - Search: every word must match; matches on title, on file name only, on site only; a query of only punctuation (`%_-.`) means no search; 11 words → the first 10 used.
  - Upgrade: a database made with the current schema (no `site`/`search_text`) opens, gets the columns, existing rows are searchable; an upgrade cut short finishes next start.
  - Filters: each state, Running = Downloading + Waiting, site, since; combined with a search; bad values → 400.
  - Paging: 120 rows → pages of 50, 50, 20 with `next` null at the end; no row twice or missing when a new Download is added between two pages; `through` returns exactly the loaded rows; running rows never appear in `items`.
  - Version: raised by create, delete, pause / resume / retry / done / failed; not raised by a progress save.
  - Sites: counts, `www.` dropped, rows with no URL left out.
  - Bulk: by ids and by filter with `except`; skipped rows counted; delete with and without files (files gone / kept, Download History kept); open-folder once per distinct folder (`RecordingFolderOpener`); both `ids` and `filter` → 400; unknown ids skipped.
  - Tray counts and file name checks give the same answers as before (existing tests keep passing).
- **Speed** (same test class, store and HTTP through the test host): seed 10,000 Downloads (60 sites, titles with series and accents, 30 Running) straight into `DownloadStore`, then each must answer under 50 ms on the build machine (measured as the median of 5 calls, after a warm-up): first `view` page, a search for a series, `view/running`, `through` 500 rows, `sites`, `Count`, a new Download's file name check. The test also checks, with a counting fake behind the file check, that one `view` call checks at most `limit` + running files on disk.
- **Page** (`web`, `node --test` on the pure parts, new `web/src/listQuery.js`): filter ↔ address round trip, date choices → `since` in local time, the refresh decision (version changed → `through`), merging a `through` answer keeps the order and drops deleted ids, selection model (toggle, Shift range, "all results" minus exceptions, cleared on a new search).
- **Real browser** (Chrome for Testing, Linux, `.scratch/download-list-search/e2e/run.mjs`, built on the earlier e2e scripts): a seed script fills a fresh settings folder's `downloads.db` with 5,000 Downloads (Node's `node:sqlite`, or the App's own store from a tiny test console if that's simpler), then the App starts on it. Checks: the page shows its first rows within 1 s of opening; typing "show s01" shows the 30 episodes and "30 match"; scrolling to the bottom loads more until all 5,000 are there with no row twice, and scrolling stays smooth (no long task over 200 ms in the performance timeline while a Download runs); a Download created during the test appears in the running block and, when Done, moves into the list without the page jumping; select all 30 results → Delete → they're gone and the count says so; reload keeps the search in the address; the same page at 380 px wide (the Side Panel's width) shows the bar and the cards without sideways scrolling.
- **By hand** (checklist in ticket 05): the Side Panel in Chrome on Windows and Linux with Nicolas's real list, the dark corners: a series spread over two sites, searching while a Download finishes, deleting with "also delete their files" for a file in use.

## Later (not in this spec)

- **Sort by name** (episodes in order rather than in the order they were added). See question 2.
- **Search the Download History** (Downloads deleted from the list): another view over the same search; not asked for.
- **Smarter matching** ("s1" finding "s01", typos): FTS5 or a small fuzzy step, if plain words ever fall short.
- **Saved searches** or a "series" grouping in the list.
- **Play a selection in VLC** as a playlist. See question 1.

## Answers from Nicolas (2026-12-13)

He kept all three picks: 1. Open folder once per distinct folder (VLC playlist later). 2. A Newest / Name switch next to the filters. 3. Paused Downloads stay in the list, not in the Running block.

## What changed while building

- **Order switch** ("Newest first" / "Name A to Z", `sort=newest|name`): by name sorts on the search text (title first, then file name), so case and accents don't count. Cursors carry their order (`n:` + search text for name); a cursor from the other order → 400 and the page starts over. Index `(search_text, id)`. Clear keeps the order.
- **`last`** in every view answer: the cursor of the last row, used by the page for its refresh (`through`).
- **Long refresh in parts**: a refresh answers at most 2,000 rows and then `rest`; the page asks again with `after=rest` until done, so rows far down never drop out (found by the 5,000-row check: the list was cut at 2,000 and the view jumped).
- **Fixed table columns** (`table-layout: fixed`): a running row's speed or buttons used to widen columns for all rows, so thousands of rows moved and the layout took ~300 ms. Rows on screen are also kept in place by the page itself when rows come or go above them. Cards from 960 px down (titles had no room below that).
- **Paged reads use `+state`** so SQLite walks the list-order index instead of sorting every match (first page 17 ms → 0.6 ms with 10,000 rows).
- **List Version** moves on state, title, file path or connections (not on the format label, which never changes after creation).
- The "counting fake" for file checks was dropped: the test checks a view returns only `limit` rows, and only returned rows are decorated.
- Action counts in the selection bar show for ticked rows; with "all results" the buttons show without a count. Open folder on more than 5 folders answers 409 `confirm` and the page asks first.

- **From the code review**: a bulk action on "all results" sends the number the person saw (`expect`); if the matches changed meanwhile the App answers 409 `changed` and does nothing (a Download added during the Delete dialog is never deleted unseen). The List Version starts at a random number each run, so an open page can't mistake a new run's number for an old one. By-name cursors use the first 200 characters of the search text (index on `substr(search_text, 1, 200), id`), so a very long title can't make a cursor too long. Ticked rows that leave the view leave the Selection. The Site filter accepts `www.` hosts.

## After Nicolas's first test (2026-12-13)

It works on Windows. He found the search more advanced than it looks and asked for something more intuitive, and for the All sites menu to go:

- **Search tags**: the list still follows the box as you type. Enter turns the typed text into a round tag with an x and empties the box; several tags must all match ("great show" then "e0" gives episodes 1 to 9). The x, or Backspace in an empty box, removes a tag; Escape empties the box, then removes the tags. Tags are kept in the address (`?tag=great+show&tag=e0`) or, in the Side Panel, in the session. The App matches at most 10 words: a tag that would go past them is refused (its text stays in the box) and the page says "Only the first 10 words count". Holding Backspace erases the text but stops at the tags; Enter that picks a word in an input method doesn't make a tag; Clear right after typing stays cleared; a search the App refuses (400) says so instead of "Cannot reach the App". Pure helpers `addTag`, `removeTag`, `searchText`, `wordCount`, `tooLong` in `listQuery.js`.
- **No Site menu**: typing a site's name finds its Downloads (the search text holds the site). The page no longer asks `/downloads/sites`; the App's `site=` parameter and `/downloads/sites` stay for now (tested, unused by the page).
- Nothing else in the search syntax: words are separated by spaces and must all match; `&&` worked only because symbols count as spaces, and isn't mentioned anywhere.

## Questions for Nicolas (answered above)

1. **"Open" for many selected Downloads**: my pick is Open folder, once per distinct folder, so a series in one folder opens one window. The other choice is Play: send the selected videos to VLC as one playlist, in list order. Both can come later; which one first?
2. **Order within a search**: my pick is to add a small "Newest / Name" switch next to the filters, so a series can be read in episode order. Otherwise results stay newest first like the rest of the list.
3. **Paused Downloads on top?** My pick is no: only Downloading and Waiting stay on top; Paused ones stay in date order and the Paused chip finds them. The other choice is to keep Paused ones in the top block too, so nothing unfinished gets buried.
