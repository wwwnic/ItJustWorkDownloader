# 02: Watch a File Download while it downloads

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** Playback server (`/play/{key}/{id}/file`) with byte ranges that waits for missing Segments and moves the Play Position (far Segments in flight stopped, progress kept). `POST /play` starts VLC (`VlcPath` setting or usual places), starts a Paused/Waiting/Failed Download ahead of the queue. Download JSON: `playable`, `playUrl`, `buffered`. Web: buffer bar, Play, Copy link.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Ranges served while downloading, waiting for missing bytes; served from the final file when Done
- [ ] A read far ahead moves the connections there, then the rest is filled
- [ ] Play starts VLC; 422 when VLC is missing; unknown key → 404
- [ ] Buffer ranges in the API and on the row
