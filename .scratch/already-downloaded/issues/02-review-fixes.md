# Review fixes for the Download History

Status: resolved

Nicolas asked to fix all 8 findings of the review of f603ae3.

1. **Kept requests raced on one shared map.** Each "Already downloaded" notification now keeps its request under its own session-storage key (`already-<uuid>`), so two warnings at once can't overwrite each other.
2. **A download that never finished counted as downloaded.** Deleting a row that isn't Done also forgets its history entry.
3. **Download anyway could fail with an expired signed link.** If the App can't take the kept request, Chrome downloads it from the link itself (started by the Extension, so it isn't taken over again).
4. **The probe ran before the check.** The File Download endpoint checks the Download History first, so a repeat click doesn't fetch the file again.
5. **Seeding wasn't safe to stop halfway.** Every start now adds history for rows that have none.
6. **Delete used two separate statements.** It now runs in one transaction.
7. **Old File rows were remembered by their final address.** A new File Download is checked by its link and by its final address.
8. **Outdated doc comment** on DownloadStore.

Checks: App 322/322, Extension 115/115, real Chrome 26/26 (adds the Chrome fallback for Download anyway).
