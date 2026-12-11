# 02: First Download end-to-end

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** Through the HTTP API, Create Download with a page URL + Format id produces a file in the download folder, the Download moves to Done, and List Downloads returns it (newest first). The Download List is stored in SQLite and survives restart. Introduces the Engine (download operation), Download Store, and a minimal scheduler that starts Downloads immediately.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Create Download returns the new Download
- [ ] Engine runs yt-dlp, parses progress (percent, bytes, speed) into the Download
- [ ] Download reaches Done with file path set; file exists
- [ ] yt-dlp failure → Failed with error message
- [ ] List Downloads returns all Downloads newest first
- [ ] Download List persists across App restart (SQLite)
- [ ] Filename = sanitised title (safe on Windows + Linux); clash → " (1)", " (2)"
- [ ] Tests via HTTP API + fake yt-dlp (extend fake with scenario data only, per 01's contract)

Note: real yt-dlp isn't installed on the dev machine. Progress parsing must be checked against real yt-dlp output before manual testing.
