# Spec: Video info ready when the popup opens

Status: ready-for-agent

## Problem Statement

When I open a page with a video and click the Extension, I have to click the video and wait before I can pick a Format and download. The wait is a few seconds on every video, longer on hosting sites.

Measured on master (ea9e970) against a local video site that answers every request after 150 ms and builds each page in 1.5 s more, like a real site (`.scratch/fast-formats/e2e/server.mjs`, `measure.sh`):

| Video | List Formats |
| --- | --- |
| Plain MP4 file | 2.9 to 3.4 s |
| HLS stream (one playlist) | 4.1 s |
| HLS stream (qualities + separate sound) | 4.1 to 4.3 s |
| Hosting site player in an iframe (Referer checked) | 4.0 to 4.4 s |
| Page address only | 2.8 to 2.9 s |

Where the time goes:

1. **Nothing happens before the click.** The popup asks the App for Formats only when a Detected Video is clicked.
2. **The page is tried first, and fails.** For a Detected Video with a media URL, the App runs yt-dlp on the page address first. On sites yt-dlp has no extractor for (all hosting sites, most small sites), yt-dlp's generic extractor downloads the whole page, scans it, then fails. Then the App runs yt-dlp a second time on the media URL. That's two yt-dlp starts (each about 0.7 s here, and more on Windows, where yt-dlp.exe unpacks itself at every start) plus a full page download, in a row.
3. **yt-dlp for what the App can read itself.** For a plain file or an HLS playlist, yt-dlp only reads the playlist (or asks the file's size) and lists what it says. The App already reads HLS playlists itself (Stream Engine) and probes files (File Engine), in well under a second.

## Solution

Two changes that work together:

- **Prepare in advance (Extension).** As soon as the Extension spots a video in the active tab, it asks the App for its Formats in the background and keeps the answer: the **Prepared Formats**. When I click the video in the popup, the picker shows at once. The icon's badge turns green when a video is ready. Clicking a video that is still being prepared waits for that same request instead of starting a second one.
- **Skip yt-dlp when it isn't needed (App).**
  - **Quick Formats**: for a media URL that is a plain video file or an HLS playlist, the App lists the Formats itself: it reads the playlist (qualities, separate sound, duration → approximate size) or probes the file (size), with the player's headers, and answers. yt-dlp isn't started at all. Anything else (DASH, live streams, encrypted with something other than AES-128... and anything the quick read fails on) goes to yt-dlp as today.
  - **Page only where it helps**: the App remembers, per site, whether yt-dlp has a real extractor for its pages (a **Site Verdict**). For a site known to have none, the page isn't tried. For a site it doesn't know yet, it tries the page with yt-dlp's real extractors only (no generic page scan, so no page download) at the same time as the media URL, and keeps whichever is right: the page's answer when a real extractor worked (YouTube-like sites give every quality from the page), the media URL's otherwise.

Downloads themselves don't change: the Formats the App lists are yt-dlp format selectors, so Create Download, the Stream Engine and the yt-dlp fallback work exactly as today.

## User Stories

1. As a user, I want the Formats of a video ready by the time I open the popup, so that I can pick and download at once.
2. As a user, I want a sign on the icon when a video is ready, so that I know I can open the popup.
3. As a user, I want a click on a video still being prepared to show it as soon as it's ready, not start over, so that clicking early never makes it slower.
4. As a user, I want plain video files and HLS streams listed in well under a second even when I click straight away, so that the wait is gone even without preparing.
5. As a user, I want hosting-site videos (VOE-like players in an iframe) listed without the App first failing on the page, so that they're as fast as any other.
6. As a user, I want sites where yt-dlp knows the page (YouTube-like) to keep giving every quality from the page, so that nothing gets worse.
7. As a user, I want approximate sizes for HLS qualities, so that I know what I'm downloading.
8. As a user, I want preparing to stay light: only the tab I'm looking at, a few videos per page, a couple of requests at once, nothing for pages without a video, and nothing left running when I leave the page, so that browsing stays fast and sites aren't hammered.
9. As a user, I want to turn preparing off in the Extension's settings, so that nothing is asked in the background if I don't want it.
10. As a user, I want everything that works today to keep working when the quick ways don't (fallback to yt-dlp, to the page, errors as today), so that nothing regresses.

## Implementation Decisions

### App: List Formats (`POST /api/formats`)

- Request gains an optional `kind` (the Detected Video's kind from the Extension: `mp4`, `webm`, `mkv`... `video`, `hls`, `dash`). Without it the App guesses from the URL's extension (`.m3u8` → HLS, video file extensions → file). Older Extensions keep working.
- Response gains `reader`: `"app"` (Quick Formats) or `"yt-dlp"`. Everything else is unchanged (`title`, `formats`, `sourceUrl`, `source`).
- **Order** for a request with both a page and a media URL (page host = the page URL's host):
  - Site Verdict *media* → media URL only (Quick Formats, else yt-dlp). If that fails: the page with yt-dlp (generic included), as a last try.
  - Site Verdict *page* → page first with yt-dlp, then the media URL (as today).
  - No verdict → both at once: yt-dlp on the page with `--use-extractors default,-generic` (fails in under a second when no real extractor matches, and never downloads the page), and Quick Formats on the media URL. Page succeeded → verdict *page*, answer with it. Page failed → verdict *media*, answer with Quick Formats' result, else yt-dlp on the media URL (only then, so a page site never costs a second yt-dlp run); if that failed too, the page with yt-dlp (generic included), as a last try.
  - A page URL that is itself a video file or playlist (the tab shows the video) → Quick Formats first.
  - Request with a page URL only (the page entry): yt-dlp on the page with every extractor, generic included, as today.
  - Request with a media URL only: Quick Formats, else yt-dlp.
- **Site Verdicts** live in memory (lost at App restart), at most 500 hosts, each for 24 hours.
- **Load**: at most 3 yt-dlp format listings run at once; more wait their turn. A request cancelled by the Extension (tab closed, page left) kills its yt-dlp run (already the case through the request's cancellation).

### App: Quick Formats (new `QuickFormats` module, Engine folder)

- Fetches through the File Engine (`GetWithUrlAsync` / `ProbeAsync`): redirects followed, the cookie only on the media URL's host, Referer / Origin / User-Agent as the player sent them. Time limit 8 s for the whole listing.
- **HLS master playlist**: one Format per video height (`RESOLUTION`), best first, best bandwidth of each height kept. Id: `bv*[height=H]+ba/b[height=H]` (separate sound merged when there is one, else the variant's own sound). Label `"{H}p (mp4)"`, as yt-dlp's list. A separate audio rendition (`EXT-X-MEDIA TYPE=AUDIO` with a `URI`) adds `"Audio only"` with id `ba`; without one, `"Audio only"` with the extracted-audio id (`dm:extract-audio`), as today. The best variant's media playlist is read too: a live playlist (no `EXT-X-ENDLIST`) → not quick (yt-dlp); its duration × each variant's `BANDWIDTH` gives the approximate sizes. A variant without `RESOLUTION`, or none at all → not quick.
- **HLS media playlist**: one Format `"Original (mp4)"`, id `bv*+ba/b`, size unknown, plus the extracted-audio `"Audio only"`. Live → not quick.
- **Plain file** (`mp4`, `webm`, the other video file kinds, `video`): the File Engine probe (first byte). Answers with an HTML page or a non-success status → not quick. One Format `"Original ({ext})"` with the probed size, id `bv*+ba/b`, plus the extracted-audio `"Audio only"`.
- **DASH** and any other kind → not quick (yt-dlp).
- Title: the media URL's file name without extension (yt-dlp says the same for media URLs; the popup shows the page's title instead).
- Not quick = return null; the endpoint then runs yt-dlp on the media URL as today. A server error or timeout during the quick read is also "not quick", never an error of its own.

### Extension: Prepared Formats

- New pure module `prepare.js` (node --test): which entries to prepare, the cache, its keys and expiry. The background worker does the requests; the popup asks the worker.
- **When**: a tab gets a new Detected Video, becomes active, or the App becomes reachable → after 1.5 s without a new Detected Video in that tab (players load several files at first), prepare that tab if it is the active tab of its window, the App is paired, and preparing is on.
- **What**: the tab's first 3 media entries (in the order spotted; the master playlist usually comes first), each with the same request as a click (page URL, media URL, kind, player headers with cookies and user agent). Plus the page entry when the tab played a stream the Extension never lists itself (YouTube's googlevideo.com responses): that page is the video.
- **Limits**: at most 2 preparing requests at once across all tabs; an entry is never asked twice while a request for it runs or its answer is kept. Leaving the page (new page, query change that resets the list, tab closed) aborts its requests and drops its Prepared Formats.
- **Kept**: per tab in `chrome.storage.session` (survives the worker being stopped), key = media URL (or `page:` + page URL). A list of Formats and a "not supported" answer are kept 10 minutes; errors (App offline, timeout, bad token) aren't kept.
- **Popup**: the list shows each entry's state in its detail line (e.g. "Stream · master.m3u8 · up to 720p" once ready). A click on a ready entry draws the picker at once from the kept answer; on one being prepared it waits for that request; otherwise the worker starts the request at once (a click doesn't count against the 2-at-once limit and skips the active-tab and delay rules). The player headers for Create Download are read at Download time, as today.
- **Badge**: the count stays; its color is green when at least one entry of the tab is ready, blue otherwise.
- **Setting**: "Prepare video info in advance" on the Extension's settings page, on by default (`chrome.storage.local` `prepareEnabled`).

### Not in scope

- Faster Download start (Create Download still runs yt-dlp once to resolve the chosen Format's streams).
- A one-click "Download best quality" button and a right-click menu (possible later).
- Quick Formats for DASH manifests.
- Keeping Site Verdicts across App restarts.

## Testing Decisions

- **App (xUnit, existing seams)**: List Formats through the HTTP API with fake yt-dlp (Seam B) and the scripted local file server (Seam C) serving HLS master / media playlists and files: labels, ids, sizes, `reader`, headers sent (Referer, cookie host-only), fallback to yt-dlp for DASH, live, unreadable and failing media; Site Verdict order (unknown → parallel with `-generic`; media → page not run; page → page first), the 3-at-once limit. The fake learns `--use-extractors` (a scenario marked as generic-only fails with "No suitable extractor" when generic is excluded).
- **Extension (node --test)**: `prepare.js` choices, limits, keys, expiry, what's kept; badge color.
- **Real tools**: the formats chosen by Quick Formats download with real yt-dlp (the selectors resolve to the same streams as yt-dlp's own list) through the real App.
- **Real Chrome** (Chrome for Testing, `.scratch/fast-formats/e2e/run.mjs`): with the delayed local site, the Extension prepares in the background (App log / request), the badge turns green, the popup draws the picker without a spinner, a click during preparation doesn't send a second request, leaving the page aborts, a page with 8 videos sends at most 3, hosting-site player with Referer check works, and Download from the prepared picker still completes. Before/after timings recorded in ticket 04.
