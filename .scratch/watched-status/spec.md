# Watched status

As someone browsing downloads, I want to see which media I have played and correct an accidental Play without changing the download.

## Behavior

- Each download starts unwatched, including rows created before the upgrade. A watched row displays a check and the word **Watched** alongside its metadata. Its download state and available actions remain independent.
- In Settings under Playback, **Mark as watched on Play** defaults to on. Switching it off affects future Play actions and preserves existing marks and manual controls.
- With the setting enabled, Play marks playable media (video or audio, including streams during download) when the app successfully launches VLC. A failed launch leaves the previous status unchanged. Playback outside the app and copying a link have no effect.
- Store the time of the first mark in UTC and show it in local time on hover. Replaying a watched item preserves its timestamp. Clearing and marking again creates a fresh timestamp.
- Offer **Undo** on the row after Play creates a mark. Undo clears that mark only. Replaying an already watched item must never offer to undo an earlier mark.
- More actions offers **Mark as watched** on playable unwatched rows and **Mark as unwatched** on every watched row, even if playback becomes unavailable. Neither action opens VLC, changes the file, nor removes the download. Show errors when a change fails.
- Status and preference survive refresh and restart. Download progress, completion and stale saves must preserve the latest mark or clearing.

## Acceptance checks

1. Upgrade a populated library. Confirm existing items are unwatched. Play a finished video, verify the badge and immediately undo. Refresh and verify it stays cleared.
2. Play while downloading. Let progress update and the download finish. Verify the mark persists. Replay, check the original time and clear via More actions after restarting.
3. Disable automatic marking, restart, play an unwatched item and confirm it stays unwatched. Manually mark and clear it with the setting still off.
4. Try a missing VLC executable, copying a player link and a nonplayable file. Confirm none creates a mark.
5. Open two lists. Clear and re-mark an item in one. A stale Undo in the other must preserve the newer mark.

## Limits

Watched records a launch or a manual choice. The app cannot infer viewing duration or completion. Filters, bulk actions, collection totals and a separate watchlist are outside this feature.
