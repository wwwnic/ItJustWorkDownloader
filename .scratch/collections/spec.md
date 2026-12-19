# Spec: Find a playlist again with Collections

## Problem Statement

I downloaded 48 videos from a course over several weeks. Some have the course name in the title and others have names like "Introduction" or "Part 2". I can find them today while I remember the site and dates. Next month I want to type the course name once and see all 48 together.

## Solution

A **Collection** is a named group of Downloads I choose. Opening one filters the existing Download List. Membership stays put when a title changes, a Download finishes or the App restarts. Files stay where they are.

### Putting an existing playlist together

1. Search All downloads for "Blender fundamentals". Select all 46 results and untick the two unrelated videos.
2. Choose **Add to collection → New collection**, type "Blender course" and choose **Create and add**. Show "Added 44 downloads to Blender course" with **Open collection**. Keep the current Search so I can keep sorting.
3. Find the four remaining videos by date and add them to the same Collection. Pin it.
4. Next month, open **Blender course (48)** from Pinned. Search for "lighting" within those 48. Clearing the Search shows the whole course again.

### Starting a new playlist

Create "Piano lessons" and open it. Click **Add URLs**, paste 12 links and submit. The dialog already shows **Collection** set to **Piano lessons**. Each accepted Download appears there immediately, including those still Waiting. Opening another Collection while they run has no effect on where they belong.

## User Stories

- I can find a Collection by its name even when none of its Downloads contain those words.
- I can file all matching Downloads at once, including results I haven't scrolled to.
- I can work through **Uncategorized** until every Download I care about has a home.
- I can keep a lesson in both "Piano lessons" and "Practice this week" without downloading it twice.
- I can move a Selection from one Collection to another in one operation.
- I can add a list of URLs to a new or existing Collection without leaving the dialog.
- I can remove a lesson from a Collection or delete the entire Collection without losing a file or stopping a Download.
- I can use the same Collections in the full page and Chrome's Side Panel.

## Implementation Decisions

### 1. Finding and opening Collections

Use a collapsible sidebar on the full page. Use a single searchable chooser above Search in the Side Panel and when the sidebar is collapsed. Both show the current location and offer the same actions.

~~~text
All downloads      8,216  |  Blender course                    Add URLs
Uncategorized      1,304  |  48 downloads
                          |  [ Search in Blender course...            ]
Pinned                    |  [ State ]  [ Date ]  [ Sort ]
  Blender course      48  |
                          |  3 selected    Add to collection    Move to
Collections            +  |                Remove from collection   ...
  [ Find collection ]     |
  Piano lessons       12  |  [x] Introduction                     Done
  Practice this week   5  |  [x] Setting up the scene             Done
                          |  [x] Lighting basics                Paused
~~~

- **All downloads** includes every Download once. **Uncategorized** means zero memberships. Both are permanent views. Counts show the full size of each group, independent of Search. The list header shows the filtered result count.
- Show pinned Collections first, then the rest, alphabetically within each section. Show each once. The name finder searches both sections, ignoring case and accents.
- In All downloads, show up to five matching Collection names above the results while typing. Choosing a name opens that Collection. Enter still creates a Search tag. Name matches never add rows to the results or change Select all.
- Switching locations clears Search, Search tags, State, Date and Selection, keeps the sort choice and starts at the top. Within a location, clearing filters keeps the location. An empty Collection offers **Add URLs** and **Find existing downloads**. The latter opens All downloads with that Collection preselected in the next Add to collection dialog.
- Store the location by stable ID alongside the existing filters in the page address and Side Panel state. Back restores the previous location and filters. If the Collection disappeared, clear the Selection, explain what happened and return to All downloads.

### 2. Creating and managing Collections

Use **+** to create and open an empty Collection. Offer **New collection** in every destination picker. Trim names, reject blank names and prevent duplicate names ignoring case, including the two permanent view names. On a conflict, offer the existing destination. Renaming keeps the same ID.

Each Collection has a menu with Rename, Pin or Unpin, and Delete collection. Confirm deletion with the name and count, for example "Delete Blender course? All 48 downloads will stay in All downloads. Their files will stay on disk." Keep empty Collections until explicitly deleted.

### 3. Filing a Selection

Offer the same actions for one row and for a Selection. A row's menu also lists its current Collections so I can see where it belongs and open one.

| Action | Where available | Effect |
| --- | --- | --- |
| Add to collection | Everywhere | Add membership in the chosen destination. Keep all existing memberships. |
| Move to | Inside a named Collection | Add to the destination and remove from the open Collection atomically. Keep any other memberships. |
| Remove from collection | Inside a named Collection | Remove only the open membership. The last removal makes the Download Uncategorized. |
| Delete download | Everywhere | Use the existing confirmation and optional file deletion. Remove all memberships for the deleted Download. |

Exclude the open Collection as a destination. Adding twice is harmless. Moving to a Collection that already contains the Download still removes the source membership. In Uncategorized, Add to collection naturally removes the row from view.

Keep **Delete download** visibly separate from **Remove from collection**. Its confirmation must say that the Download disappears from All downloads and every Collection. After a successful filing action, clear the Selection, refresh rows and counts, and report how many changed and how many were already present. On failure, keep the Selection available for correction or review.

### 4. Adding URLs

- Add one searchable, optional Collection field to **Add URLs**. Default to the open named Collection, otherwise **None**. Choosing None creates uncategorized Downloads. A choice applies only to this submission and its **Download anyway** actions.
- Keep the existing mode, per-line results and Already downloaded check. Only newly accepted Downloads get the chosen membership. A skipped duplicate stays untouched. When the App identifies an existing Download, offer **Add existing to collection** alongside **Download anyway** so completing a playlist doesn't require another copy.
- Save each new Download and its membership together before it can start. Preserve the chosen destination through preparation, retries and restart. If the destination disappears before submission, ask for a new choice and keep the pasted URLs. Never silently submit to All downloads.
- Browsing a Collection has no effect on unrelated Captured Downloads or Detected Videos sent by the Extension.

### 5. Storage and list queries

- Add a SQLite table for Collections (ID, name, normalized unique name, pinned flag) and a membership table with a unique pair of Collection ID and Download ID. Index the reverse pair for Uncategorized and membership lookups. Enforce cleanup on deletion of either parent. Existing installations start with every Download Uncategorized.
- Use one optional location filter for the Download List and bulk actions. Omitted means All downloads. Use an indexed membership check for a named Collection and an absence check for Uncategorized. Reject unknown IDs. Never broaden an invalid filter to All downloads.
- Apply the location before counting, sorting and paging, including the Running block, refreshes and all-results Selection. Intersect it with the existing Search, State and Date filters. Keep the current sort options. Membership in multiple Collections must never duplicate a row.
- Reuse the existing bulk targets, explicit IDs or all results minus exclusions. Resolve the Selection once inside the write transaction before changing memberships. Honor the existing expected-count check. If the count changed, return the existing conflict response and write nothing. Validate source and destination before moving anything.
- Advance the List Version on Collection and membership changes so other open views refresh. Read counts together. Avoid a query per Collection or Download and avoid loading every matching ID into the browser.

## Testing Decisions

- **Storage** — Upgrade a populated database, assign one Download to two Collections, restart, rename, unpin and delete one Collection. Verify the other membership, Download state and file path survive. Delete the Download and check for orphaned memberships.
- **Selection** — With 10,000 Downloads, select all matching Uncategorized results across multiple pages, untick two and file the rest. Verify the exact IDs, counts and exclusions. Repeat with a changed count and verify no writes. Check that Pause and Delete also respect the open Collection.
- **Move** — Move from A to B where some Downloads already belong to B and C. Check B contains each once, C is unchanged and A loses only the Selection. Repeat with B deleted in another window and verify A stays intact.
- **Add URLs** — Mix accepted, invalid and duplicate lines. Check Waiting and Failed Downloads appear in the chosen Collection, adding an existing Download starts no transfer, and Download anyway assigns the new copy. Verify a deleted destination preserves the form.
- **Page and Side Panel** — Run both examples above. Check keyboard access, narrow layouts, Back, restoring a renamed Collection, and another view deleting the open Collection. Verify an unrelated running Download never appears in the scoped Running block.
- **Safety** — Remove the last membership and delete a Collection containing a running Download. Check the Download keeps running and no files are moved or deleted.

## Out of Scope

- Physical folders, file moves and changes to where the App saves files.
- Playlist URL expansion, playback queues and manual episode ordering. The first version groups individual Downloads and uses the existing list sorts.
- Nested Collections, drag and drop, custom icons and colors.

## Later

- **Extension destination** — Let me explicitly choose a Collection in the popup for a series of Detected Videos. Keep the destination visible and easy to clear.
- **Playlist import** — Preview the playlist name and entries, create a Collection from the name, link existing Downloads and preserve source order.
- **Smart Collections** — Save a Search and its filters as a live view. Matching Downloads enter and leave automatically. Keep these separate from manual destinations so filing a Download always has a predictable result.
