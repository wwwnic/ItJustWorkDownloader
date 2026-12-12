# 06: End to end with real yt-dlp, ffmpeg, VLC and Chrome

Spec: `.scratch/watch-while-downloading/spec.md`

**What to build:** A script with local pages (plain MP4 with moov at the end, HLS TS, HLS fMP4 with separate audio, AES-128 HLS, DASH) served slowly: VLC (`cvlc`, dummy outputs) started by Play decodes video and audio while the Download runs, a jump is served, final files decode without errors; real Chrome for Testing runs *Download & watch*.

**Blocked by:** 04, 05

**Status:** ready-for-agent
