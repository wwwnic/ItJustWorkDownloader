# Spec: Only warn about downloads I still have

Status: ready-for-agent

## Problem Statement

The "already downloaded" warning (already-downloaded) remembers every Download forever, in a Download History kept
after I delete the row. So once I delete something, the App still says "You downloaded this on 3 Oct" and refuses it
until I press Download anyway. I want the warning to follow my deletes: it should mean "I currently have it".

## Solution

The check reads the Download List itself. A Download counts as "I have it" when its row is in the list and:

- it isn't finished (Waiting, Downloading, Paused, Failed): adding it again would only make a second copy; resume or
  retry the one there. Same as today.
- it is Done and its file is still on disk. If I deleted the file outside the App (Explorer), I no longer have it.
  An unplugged drive or offline share is not a delete: it still warns.

Deleting the row forgets it, with or without "also delete file". There is no separate history any more, so nothing
to view or clear (this replaces the "Download History page" idea).

## User Stories

1. As a user, I want a download I deleted from the list to download again without a warning, so that the warning
   matches what I have.
2. As a user, I want a download whose file I deleted on disk to download again without a warning, even if its row is
   still listed.
3. As a user, I still want the double-click and "already in my list" warnings, with Download anyway.
4. As a user, I want the warning to say plainly that I already have it, and since when.

## Implementation Decisions

### App

- `downloads.duplicate_key` (new column, indexed): the address the Download was asked for (`DuplicateKey`, the
  former `HistoryKey`: page URL else media URL; files: the link Chrome started from, else the final URL). Written on
  insert, under the scheduler lock, so two requests at once still can't both pass.
- The check (`FindPrevious`): rows with that key, newest first; the first one that counts (above) answers 409. A
  File Download is looked up by its link, then by its final URL (rows from before were keyed by URL).
- Upgrade: an existing `history` table gives its key to rows still listed (keeps a File Download's link), then is
  dropped (entries of deleted rows are forgotten). Rows still without a key get `DuplicateKey.Of(row)`. Both steps are
  safe to stop halfway and finish on the next start.
- Delete is a plain row delete.
- "Deleted on disk" means the file is missing while its drive or share root is there: an unplugged drive or an
  offline share still warns.
- Going back to an App from before this change is not supported: the history table is gone.
- 409 body unchanged in shape: `{ error: "duplicate", message, download, previous }`. `download` is always the row;
  `previous.inList` is always true (kept for compatibility); `message` "You already have this" when Done, else "This
  is already in the Download List".

### Extension (0.7.1)

- `duplicateText`: Done → "You already have this. You downloaded it on 3 Oct 2026." (or "a moment ago"); not Done
  → "It's already in your download list (Paused), added on 3 Oct 2026." as before. The "file is no longer there"
  sentence goes: that case no longer warns.
- Notification title stays "Already downloaded"; Download anyway and Watch it unchanged.

## Testing Decisions

- App (xUnit): deleted row (with or without file) → 201; Done with file → 409 "You already have this" with date and
  file; Done file deleted on disk → 201; older database with a history table → listed file still found by its link,
  listed video found from its row, deleted entry forgotten, table dropped; existing duplicate tests keep passing.
- Extension (node --test): `duplicateText` cases.
- Real Chrome (`e2e/run.mjs`, test site from already-downloaded): click again (still listed) → warned; delete rows →
  taken again without a warning; file deleted on disk → taken again; popup after deleting the video row → added again.

## Out of Scope

- A page that lists or clears what the App remembers (nothing is remembered beyond the list).
- Smarter matching (same video with other tracking codes).
