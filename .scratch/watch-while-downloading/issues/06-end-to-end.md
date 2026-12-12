# 06: End to end with real yt-dlp, ffmpeg, VLC and Chrome

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** A script with local pages (plain MP4 with moov at the end, HLS TS, HLS fMP4 with separate audio, AES-128 HLS, DASH) served slowly: VLC (`cvlc`, dummy outputs) started by Play decodes video and audio while the Download runs, a jump is served, final files decode without errors; real Chrome for Testing runs *Download & watch*.

**Blocked by:** 04, 05

**Status:** done

**Result (2026-12-12):** `e2e/run.mjs` 50/50, twice. Site paced to 250 KB/s per connection, 60 s clip: VLC decodes picture and
sound 4 s after Create for the plain MP4 (index at the end), HLS TS and AES-128 HLS, 6.6 s for fMP4 HLS and DASH with separate
picture and sound, every time while the Download is still going. A jump to 44 s reaches the site in under 0.1 s once playback
has started. All final files decode with no error. In Chrome for Testing the popup's *Download & watch* starts VLC in 0.9 s, and
*Watch it* with VLC missing shows a working link.
