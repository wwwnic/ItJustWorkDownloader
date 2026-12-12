# 03: Resume Segments

Spec: `.scratch/file-downloads/spec.md`

**What to build:** A segmented File Download keeps each Segment's progress beside its partial file, so pause → resume, Failed → retry and App restart → resume continue every Segment where it stopped. If the file changed on the server (size, ETag or Last-Modified differ), it starts over. A Segment hitting a network error or a 5xx is retried a few times on its own before the File Download fails.

**Blocked by:** 02

**Status:** ready-for-agent

- [ ] Pause then resume: no byte range fetched twice (beyond what was in flight), final file byte-identical
- [ ] Retry after Failed continues the Segments
- [ ] App restart then resume continues the Segments
- [ ] File changed on the server → starts over, ends byte-identical to the new file
- [ ] A Segment failing once or twice is retried and the file completes; failing persistently → Failed with a readable reason
- [ ] Delete with file removes final, partial and Segment progress files
- [ ] Tests via HTTP API + local file server
