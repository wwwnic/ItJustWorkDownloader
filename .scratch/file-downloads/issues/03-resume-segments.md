# 03: Resume Segments

Spec: `.scratch/file-downloads/spec.md`

**What to build:** A segmented File Download keeps each Segment's progress beside its partial file, so pause → resume, Failed → retry and App restart → resume continue every Segment where it stopped. If the file changed on the server (size, ETag or Last-Modified differ), it starts over. A Segment hitting a network error or a 5xx is retried a few times on its own before the File Download fails.

**Blocked by:** 02

**Status:** resolved

- [x] Pause then resume: no byte range fetched twice (beyond what was in flight), final file byte-identical
- [x] Retry after Failed continues the Segments
- [x] App restart then resume continues the Segments
- [x] File changed on the server → starts over, ends byte-identical to the new file
- [x] A Segment failing once or twice is retried and the file completes; failing persistently → Failed with a readable reason
- [x] Delete with file removes final, partial and Segment progress files
- [x] Tests via HTTP API + local file server

## Answer

Each run probes again and loads `*.part.ctrl` only if size, ETag and Last-Modified match and the partial file has the full size; otherwise a new plan over a fresh partial file (start over). Control saved about once a second and when a run ends (pause, failure, App stopping); the final progress report is forced then, so a Paused/Failed Download's downloadedBytes matches the bytes on disk.

Segment retries: 5xx, network errors, dropped connections and 30 s silences are retried up to 3 times per Segment (waits 0.5, 1, 2 s), from where the Segment stopped; the counter resets once bytes flow. 4xx and wrong ranges fail at once.

Note: on a server without ranges the first-byte probe gets a 200 and starts sending the whole body; the App drops it after the headers.

Tests: `app/DownloadManager.Tests/ResumeSegmentsTests.cs` (pause/retry fetch exactly the missing bytes, restart continues, changed ETag or size starts over, transient 503 and cut connections recover, persistent 500 fails, delete leaves nothing). Test server: `DropConnections()`, `CutBodyRequests`, `RangeOnlyForProbe`.
