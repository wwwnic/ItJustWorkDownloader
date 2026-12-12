# 04: Check in real Chrome, timings before and after

Spec: `.scratch/fast-formats/spec.md`

**What to build:** `.scratch/fast-formats/e2e/run.mjs`: Chrome for Testing with the Extension and the real App + yt-dlp against the delayed local site (`server.mjs`): background preparing, green badge, instant picker, no double request, abort on leaving, 8-video page limited to 3, hosting player with Referer check, Download from the prepared picker completes. Record List Formats timings before (ea9e970) and after with `measure.sh`, and the popup's click-to-picker time.

**Blocked by:** 02, 03

**Status:** done

- [x] run.mjs passes twice
- [x] Timings recorded below

## Timings

Delayed local site (`server.mjs`, 150 ms per request, 1.5 s more per page), real yt-dlp 2026.12.06, Chrome for Testing 160.

**List Formats through the API** (`measure.sh`, 3 runs; before = ea9e970):

| Video | Before | After |
|---|---|---|
| Plain mp4 file | 2.9–3.4 s (yt-dlp, page) | 0.16–0.17 s (App, media) |
| HLS stream (one quality) | 4.1–4.2 s | 0.16–0.18 s |
| HLS master playlist | 4.1–4.3 s | 0.32–0.33 s |
| Hosting site's player (Referer checked) | 4.0–4.4 s | 0.32–0.33 s |
| Page address only | 2.8–3.0 s | 2.9–3.1 s (unchanged: yt-dlp on the page) |

**Popup, click on the video to the picker** (`run.mjs old` / `run.mjs new`, measured in the popup):

| Video | Before | After, popup opened 4 s after the video was found | After, opened at once |
|---|---|---|---|
| Plain mp4 file | 3.1–3.3 s | 2 ms | 0.17 s |
| HLS stream | 4.3–4.4 s | 1 ms | 0.17 s |
| HLS master playlist | 4.3–4.6 s | 1 ms | 0.32 s |
| Hosting site's player | 4.2–4.3 s | 1 ms | 0.32 s |
| YouTube-style page (page entry) | 2.9–3.3 s | 0 ms | 3.1 s (yt-dlp on the page) |

`run.mjs new`: 33/33 checks (prepared before the popup opens, green badge, picker without spinner, detail line "up to 720p", no second request for a click right away or during preparing, Download from the prepared picker completes with real yt-dlp, 8-video page asks 3 with at most 2 at once, leaving the page aborts and drops, setting off asks nothing, settings switch on by default). Test site fix on the way: the hosting player's own same-origin requests carry the full page URL as Referer, so the site accepts any Referer from the player's origin.
