# 04: Real tools and real Chrome against a local "hosting site"

Spec: `.scratch/host-players/spec.md`

**What to build:** A local site with a page embedding a cross-origin iframe player whose media server refuses requests without the iframe's Referer: HLS through hls.js, a DASH manifest, and an MP4 behind a redirect (like Streamtape). Check with real yt-dlp + ffmpeg and with Chrome for Testing that each one is spotted, its Formats listed and its Download Done with a file ffprobe reads without errors.

**Blocked by:** 01, 02, 03

**Status:** resolved

## Answer

`.scratch/host-players/e2e/` (`npm i`, then `xvfb-run -a node run.mjs`): 44/44 with yt-dlp 2026.12.6, ffmpeg and Chrome for Testing 160. Part 1 (API + real yt-dlp): bare request refused (422); HLS, DASH and MP4-behind-302 each end Done with a decodable `.mp4` with video and audio; every CDN request carried Referer, Origin, UA and the cookie; a raw `.ts` was remuxed. Part 2 (real Chrome, extension and popup): the three players in a cross-origin iframe were spotted with the player's Referer, Formats listed, Downloads Done and playable; every App request carried the player Referer, Chrome's UA and Chrome's cookie.
