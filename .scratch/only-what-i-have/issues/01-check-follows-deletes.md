# The "already downloaded" check follows my deletes

Status: resolved

See `../spec.md`. App: duplicate key on the row, history table migrated and dropped, Done rows count only while their
file is on disk. Extension: new sentence. Tests: App, Extension, real Chrome (`../e2e/run.mjs`).

## Comments

Done on branch warn-only-what-i-have: App 438 tests, Extension, real Chrome 29/29. Code review fixes: an unplugged
drive or offline share isn't a delete (keeps warning); the disk is only checked for Done rows; the Extension keeps the
old wording with an older App. Going back to an older App after this one is not supported (its history table is gone,
so File Downloads made before are found by their final address only).
