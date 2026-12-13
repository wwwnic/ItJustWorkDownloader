# Spec: One "already downloaded" check

Status: ready-for-agent

## Problem Statement

When I click Download in the popup, or click a download link that the App takes over from Chrome, I'm not always sure it started. Chrome shows its download for a moment, then it disappears (the App has it), so I click again, and I end up with the same file twice. Sometimes I also download a video I already got weeks or months ago without noticing.

What the App does today (master, 2a7fa1e):

- Create Download (popup) warns only for a video still in the Download List: same page URL, else same media URL, exact match minus `#fragment`. Once I delete the row, the App forgets it.
- Create File Download (Chrome downloads taken over by the App) never checks anything: a double click on a link gives two files.
- The popup says "Download accepted" in small text; a Captured Download only shows a notification once the App has probed the file.

## Solution

**One safety net**: the App remembers every Download it was asked for, in a small **Download History** that keeps the entry when the row is deleted from the list. Before adding any Download (video from the popup, or file taken over from Chrome) the App runs the same check: was this address asked for before? If yes, it answers 409 "duplicate" with what it knows: when, the title, whether it's still in the list, and whether the file is still on disk. Nothing is added unless the request says `force`.

That one check covers all three cases, with no special timer or double-click logic:

- **Double click**: the second request finds the first one (in the list, a second ago) and is refused.
- **Chrome downloads**: the Extension gets the 409, removes Chrome's copy, and shows a notification "You already have this" with a **Download anyway** button.
- **Weeks or months later**: the history entry is still there after the row was deleted: "You downloaded this on 3 Oct. The file is still in your folder." (or "is no longer there").

And a **clear sign it started**: the popup says "Added to your downloads" with an **Open download list** button; for a Chrome download, the toolbar icon shows a green ✓ for a few seconds (amber ! when it was already downloaded) next to the notification.

## User Stories

1. As a user, I want a second click on the same download to do nothing but tell me it's already there, so that a double click never gives me two files.
2. As a user, I want the same warning for links I click in Chrome that the App takes over, so that it doesn't matter how I started the download.
3. As a user, I want the App to remember what I downloaded even after I clear its row, so that it warns me weeks or months later.
4. As a user, I want the warning to say when I downloaded it and whether the file is still on disk, so that I can decide quickly.
5. As a user, I want a Download anyway button, so that I can still get it again when I mean to.
6. As a user, I want a clear sign that a download started, so that I don't click twice.

## Implementation Decisions

### App

- **Duplicate key**: the address the Download was asked for, trimmed, `#fragment` dropped, otherwise exact (as today).
  - Video: page URL, else media URL (as today).
  - File Download: the link Chrome started from (`linkUrl`, the address before redirects), else the final URL. Signed CDN addresses change at every click; the link doesn't.
  - Videos and files share one key space: a video's media URL that is the same file a link pointed to is the same thing.
- **Download History**: a new SQLite table `history (id, download_id, key, title, file_path, created_at)` next to `downloads`, indexed on `key`. One entry per Download created (forced ones too). Deleting a row from the list keeps its entry and copies the row's final file path into it. On first start after the upgrade, every existing row gets its entry (so the current list is remembered).
- **The check** (`DownloadScheduler`, inside the lock that inserts, so two requests at once can't both pass): the newest history entry for the key, preferring one whose Download is still in the list. Used by Create Download and Create File Download alike. `force: true` skips it (both endpoints).
- **409 body** (both endpoints): `{ error: "duplicate", message, download, previous }`.
  - `download`: the Download when it's still in the list (as today, so "Watch it" keeps working), else null.
  - `previous`: `{ title, downloadedAt, fileName, fileExists, inList }`. `fileExists` checks the disk now.
- Create File Download: the duplicate check runs after the probe (no change to the probe; the 422 path stays).
- Nothing else changes: deleting, the file names, the Download List page.

### Extension

- `capture.fileBody` sends `linkUrl` (item.url) next to `url` (final URL).
- `capture.captureOutcome`: 409 duplicate → `{ kind: 'duplicate', previous, download }`.
- `picker.duplicateText(previous, now)`: one sentence. "You added this a moment ago." (under a minute) / "It's already in your download list (Downloading)." / "You downloaded this on 3 Oct 2026. The file is still in your folder." / "... The file is no longer there."
- Captured Download, duplicate: Chrome's copy is cancelled and erased (as for a created one), and a notification "Already downloaded" says `duplicateText` with one button, **Download anyway**, which sends the same request with `force: true` (kept in `chrome.storage.session`, in memory, until the notification is closed). The notification stays until I close it.
- Captured Download, created: the notification as today, plus the icon's ✓ flash.
- Popup: created → "Added to your downloads: <title>" + **Open download list** button. Duplicate → `duplicateText` + **Download anyway** (+ **Watch it** when it's still in the list), as today.

## Testing Decisions

- App (xUnit, through the HTTP API): deleted row still warns with its date and `fileExists`; `fileExists` false after delete with the file; files taken over twice → 409, `force` → 201; same link with a different final URL → 409; two creates at once → one 201, one 409; older database rows are remembered after the upgrade; existing duplicate tests keep passing.
- Extension (node --test): `fileBody` link URL, `captureOutcome` duplicate, `duplicateText` cases.
- Real Chrome (Chrome for Testing 160, `.scratch/already-downloaded/e2e/run.mjs`): double click on a download link → one row in the App, no Chrome download, an "Already downloaded" notification; the same link after deleting the row → warning, Download anyway → second row; popup Download twice on the same video → second shows the warning with the date.

## Out of Scope

- Smarter matching (same YouTube video with another time stamp or tracking code). Exact address only.
- Showing or clearing the Download History on the web page.
- Comparing files by content.

## Comments

2026-12-13: the check now follows deletes, see `../only-what-i-have/spec.md`: the Download History is gone.
