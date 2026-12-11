# 07: Delete + open folder

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The user can delete a Download from the Download List page, with an "also delete file" checkbox (off by default), and open the folder containing a Done Download.

**Blocked by:** 04

**Status:** resolved

- [x] Delete removes the Download from the list; file kept by default
- [x] "Also delete file" flag removes the file too
- [x] Deleting a Downloading Download cancels it first
- [x] Open folder: Windows Explorer / Linux xdg-open at the file
- [x] Page: delete button with checkbox; open-folder button on Done rows
- [x] Tests via HTTP API (open folder: only that the request is accepted for valid ids, 404 otherwise)

## Answer

Delete: DELETE `/api/downloads/{id}?deleteFile=true` → 200 `{id, fileDeleted}`; unknown → 404.
Downloading → `StopRunAsync` (next Waiting starts), then row removed under scheduler `gate` (re-checked; loops if a resume restarted it).

"Also delete file": final file + that stem's partials only (`stem.part`, `stem.fNNN.ext[.part]`, `.part-FragN`, `.ytdl`, `stem.temp.ext`; `fNNN` = digits or a token of its own Format id, so `Clip.final.mp4` is safe); files claimed by another Download's longer stem (`Clip.v2.*` vs `Clip`) are skipped. File list taken under `gate`; deletes retried ~1 s. Still locked → row removed anyway, `fileDeleted:false` (page shows an alert).

Open folder: POST `/api/downloads/{id}/open-folder` → 204; 404 unknown; 409 no file. Seam `IFolderOpener` (`OsFolderOpener`: `explorer /select,"file"`, `xdg-open dir`, macOS `open -R`). Tests swap in a recorder (`AppFactory.FolderOpener`). Real Explorer / xdg-open not checked automatically: manual check pending.

Tests: `app/DownloadManager.Tests/DeleteOpenFolderTests.cs`. Page: `web/src/RowActions.jsx`.
