# 03: The App fetches videos itself (plain files, HLS, DASH)

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** At each run, `yt-dlp -J -f <format>` resolves the Tracks; plain files go through the File Engine's Segments, HLS (media playlist, byte ranges, init, AES-128) and DASH (`fragments`) are fetched Fragment by Fragment in order with *Stream connections*, Tracks side by side; assembly by concatenation + one ffmpeg stream copy (MP4 else MKV). Anything else falls back to yt-dlp. Resume keeps the Fragments on disk.

**Blocked by:** 01

**Status:** ready-for-agent

- [ ] Resolve via yt-dlp JSON (one or two Tracks), headers + host-only cookies
- [ ] HLS parsing and AES-128; DASH fragments; plain files with Segments
- [ ] Assembly MP4/MKV, two Tracks merged; fallback to yt-dlp for the rest
- [ ] Pause/resume/restart keep Fragments; a changed playlist starts the Track over
