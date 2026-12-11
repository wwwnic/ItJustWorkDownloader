# 07: Delete + open folder

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The user can delete a Download from the Download List page, with an "also delete file" checkbox (off by default), and open the folder containing a Done Download.

**Blocked by:** 04

**Status:** ready-for-agent

- [ ] Delete removes the Download from the list; file kept by default
- [ ] "Also delete file" flag removes the file too
- [ ] Deleting a Downloading Download cancels it first
- [ ] Open folder: Windows Explorer / Linux xdg-open at the file
- [ ] Page: delete button with checkbox; open-folder button on Done rows
- [ ] Tests via HTTP API (open folder: only that the request is accepted for valid ids, 404 otherwise)
