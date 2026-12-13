# The "already downloaded" check follows my deletes

Status: resolved

See `../spec.md`. App: duplicate key on the row, history table migrated and dropped, Done rows count only while their
file is on disk. Extension: new sentence. Tests: App, Extension, real Chrome (`../e2e/run.mjs`).

## Comments

Done on branch warn-only-what-i-have: App 438 tests, Extension, real Chrome 29/29. Code review fixes: an unplugged
drive or offline share isn't a delete (keeps warning); the disk is only checked for Done rows; the Extension keeps the
old wording with an older App. Going back to an older App after this one is not supported (its history table is gone,
so File Downloads made before are found by their final address only).

Separate review (2026-12-13): no real bugs found. App 438, Extension 149, real Chrome 29/29 again; a database made
by the master App opened by this one keeps the listed rows (a File Download still found by its link), forgets the
deleted ones and drops the history table; going back to the master App afterwards starts fine. Fix: the duplicate
check asks the disk once per row (a slow or offline drive is asked less, under the scheduler lock). Not checked here:
an unplugged drive or offline share (Linux only; on Linux an unmounted disk under / counts as deleted), Windows.
