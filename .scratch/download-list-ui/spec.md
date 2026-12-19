# Download List improvements

## Problem statement

When several Downloads are in progress, I want to see how fast they are moving, spot failures and pause or play one immediately. Today a row can show two copy buttons, collection controls and deletion options alongside those everyday actions. To find out how many Downloads need attention, I have to change filters or scan the list.

## Proposed experience

I open **Piano lessons** and search for “scales”. The summary shows two lessons Downloading and one Failed. I choose **Failed**, retry the lesson and see it leave the filtered results. The summary updates, so I can switch to **Downloading** without losing my Search. Later I choose **Failed** in the sidebar to check failures across the whole library.

Illustrative desktop view with a Collection open and no Search applied.

```text
Downloads                 │ Piano lessons                              + Add URLs
  All downloads      248  │ [ Search in Piano lessons          ]  Any time   Newest
  Downloading          3  │
  Waiting              2  │ In Piano lessons   ↓ 12.4 MB/s   2 Downloading   1 Waiting   1 Failed
  Paused               1  │ All (18)    Running (3)    Paused (1)    Done (13)
  Done               240  │
  Failed               2  │ □ Title                      Transfer                  Actions
                          │ □ Scales in C                Downloading  74%         Pause  Play  ⋯
Collections            +  │   1080p · 740 MB / 1000 MB   ━━━━━━━━━━━────
  Uncategorized       36  │                              10 MB/s · ~26s left
  Pinned                  │ □ Finger exercises           Waiting                       ⋯
  Piano lessons       18  │   720p · 320 MB              Site paused until 14:30
                          │ □ Scales in G                Failed                  Retry  ⋯
                          │   1080p                      Connection timed out
  Settings                │
```

## 1. Simplify download rows

Keep the selection checkbox and three aligned columns on desktop. In the existing narrow card layout, put the title and actions on top, followed by metadata and transfer information. Allow actions to wrap before they obscure the filename. Keep the Wrap filenames preference.

**Title** shows the file or video indicator and the existing title fallback. Put format and size beneath it, omitting unavailable values. Show transferred and total bytes when known, or just transferred bytes if the total is unknown. Show final size once Done. Put connection information in Details, including file format labels such as “4 connections”.

**Transfer** always names the state in text. Preserve the existing buffer visualization and playback information.

| State | What the row shows | Preferred action |
| --- | --- | --- |
| Downloading | Progress bar, percentage, speed and estimated time left when available | Pause |
| Waiting | Wait reason, site pause and next attempt time when applicable | Pause if allowed |
| Paused | Progress retained at the point of pause | Resume |
| Done | Done in Transfer and final size beneath the title, with no speed or ETA | Open folder |
| Failed | Short error with full message available in Details | Retry |

Use the App's allowed actions for each Download. Keep **Play** alongside the preferred action whenever available. Show at most two direct actions plus **More actions** (⋯). Keep these controls visible without hover. A row with no eligible direct action still has its menu.

- Estimate time left from remaining bytes divided by current bytes per second. Round to seconds below a minute and whole minutes above that. Omit the estimate when speed or total is unknown, speed is zero, remaining bytes are nonpositive or the Download is no longer Downloading. For an unknown total, show activity without a made-up percentage.
- **More actions** contains Details, Collections, available copy commands, any remaining allowed actions such as Download anyway, then a separated Delete download action when allowed. Keep copy feedback and errors visible after the menu closes.
- **Details** expands beneath the row. Show the full title, full error when present and the existing Connections control with its Auto, override, active count and continuous-transfer behavior. Hide inapplicable controls. Expansion follows the Download ID across refreshes.
- **Delete download** opens a confirmation naming the Download and explaining removal from All downloads and every Collection. Put **Also delete file** here, unchecked every time. The confirm button reads **Remove from list** or **Remove and delete file** accordingly. Cancel leaves both untouched. Preserve the warning if file deletion fails. Bulk deletion stays unchanged.
- Open only one row menu at a time. Escape returns focus to its trigger. Outside click dismisses it. If a refresh removes the row or changes its allowed actions, close the menu and prevent stale commands. Keep focus on the same Download when possible, otherwise move to the next row or list heading.

## 2. Add a live summary

Place one compact summary beneath Search, above the results and selection controls. Show combined speed and clickable **Downloading**, **Waiting** and **Failed** counts, including zeros. Use the existing filter area for **All**, **Running**, **Paused** and **Done** with counts. Together these form one single-choice state filter. Show the selected state clearly and expose it to assistive technology.

**Scope.** The summary covers the current location (All downloads, Uncategorized or a Collection), Search text, tags and date range, across every page. Ignore the selected state and sort order when computing it. Label the scope, for example “In Piano lessons” or “Matching search and date filters”. The existing results count continues to reflect the selected state.

- Choosing a count changes only the state filter. **Running** includes Downloading and Waiting. **All** clears the state restriction. Preserve Search, date, location and sort. Apply existing selection-clearing rules when the query changes.
- Count each Download once by its actual state. A site hold or scheduled retry does not create another state. Keep a selected zero-count filter active and show an empty result with **Show all states** that preserves the rest of the query.
- Sum fresh speeds for Downloading rows in scope, then format once using the existing units. Show **0 B/s** when none are Downloading. Show a dash if all active speeds are unknown and label the sum **partial** if only some are known.
- Update on the existing one-second refresh. Reserve space for changing numbers and avoid announcing every speed change to screen readers. On initial load show placeholders. On refresh failure retain the last values for the same scope, mark them stale and clear that warning on recovery. Never display previous-scope values under a new heading.

## 3. Improve the sidebar

**Downloads** appears above Collections. Show All downloads, Downloading, Waiting, Paused, Done and Failed, each with its library-wide count. The five state counts sum to All downloads. Counts are independent of Search and Collection membership.

- Choosing a Downloads entry opens All downloads with that state, clears Search and date, and retains sort. **All downloads** clears the state too. Highlight the matching global entry. For Running, highlight the All downloads location and show Running selected above the list. A Collection or Uncategorized stays highlighted when filtering within it.
- **Collections** retains creation, Uncategorized, pinned entries, name search and management controls. Show each Collection once in the navigation. Keep membership totals independent of state filters. Opening a Collection clears Search, date and state as today.
- Keep **Settings** at the bottom of the expanded sidebar with the navigation above it independently scrollable. Use the existing header trigger when the sidebar is hidden. Both open the same settings panel.
- Preserve collapse preference and current responsive breakpoints. Below 1240 px, when collapsed, and in the Chrome Side Panel, expose the same global destinations and counts in the compact location chooser. Let summary controls wrap without horizontal scrolling. Switching layouts preserves filters, selection and scroll position.

## Data and integration

Extend the initial and refreshed Download List responses with global state counts, scoped state counts, scoped bytes per second and the number of Downloading rows reporting speed. Derive All and Running from the five counts. Use the same query matching and state values for rows, counts and bulk selection. Support Downloading and Waiting separately through filter serialization, restoration and Select all.

Keep the existing Running block, pagination, List Version checks and scroll anchoring. Reuse counts while their scope and underlying data are unchanged. Refresh speeds from live transfers. Avoid scanning the entire history every second, fetching every page or starting a separate polling loop. Discard late responses for a previous query. Keep the existing navigation history behavior and restore the same filters when opening the Side Panel view in a tab.

## Acceptance checks

1. In a library of 248 Downloads with the counts shown above, opening Piano lessons shows 18 total, 3 Running and 1 Failed. Choosing the summary's Failed count returns one lesson. Choosing the sidebar's Failed entry returns both library failures.
2. With 300 matches across several pages and 12 failures beyond the first page, Failed shows 12 immediately. Select all in that view targets exactly those 12. Test Downloading and Waiting separately as well.
3. Two Downloading lessons reporting 10 and 2.4 MB/s show 12.4 MB/s even while viewing Failed. Pause one and verify its speed drops out on refresh. Retry the last failure and verify the empty state retains the Search.
4. Test unknown size, zero speed, a site hold, a retry countdown, a long error and a playable video. Each row exposes only permitted actions. A normal speed refresh leaves an open menu and expanded Details usable.
5. Remove one Download while retaining its file. Repeat with file deletion selected, cancel and reopen. Verify the checkbox resets. Simulate a locked file and verify the warning.
6. At 1440, 1024 and 360 px in both themes, verify long filenames, all navigation destinations, keyboard access, visible focus, menu dismissal and no horizontal overflow. Resize with a Selection active.
7. Change Collections during a slow refresh, then disconnect and reconnect the App. Verify counts never cross scopes, stale values are identified and recovery needs no reload.

## Out of scope

This change leaves scheduling, transfer behavior, file storage, Collection membership rules and bulk action semantics intact. Thumbnails, density modes and a separate Side Panel redesign are deferred.
