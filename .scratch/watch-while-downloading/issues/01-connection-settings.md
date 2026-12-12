# 01: Connection settings, Segments in order

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** `FileConnections` / `StreamConnections` settings (1..16) with `GET/PUT /api/settings`; per-Download override (`connections` column, `POST /api/downloads/{id}/connections`), applied live. File Engine: small Segments taken in order from a Play Position by a Segment Queue, per-Segment progress, control file v2 (v1 converted). yt-dlp gets `--concurrent-fragments` from the setting. Web page: Settings section, connections selector on each row.

**Blocked by:** none

**Status:** ready-for-agent

- [ ] Settings defaults, clamping, API, saved to settings.json
- [ ] Override per Download, live change while Downloading
- [ ] Segments fill in order; a stopped Segment continues; v1 control files converted
- [ ] Tests via HTTP API + scripted file server; Segment Queue unit tests
