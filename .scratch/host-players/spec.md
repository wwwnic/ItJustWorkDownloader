# Spec: Videos from hosting-site players (VOE, Streamtape, Filemoon...) playable in VLC

Status: resolved

## Problem Statement

Many sites show their videos through a player embedded from a hosting site (VOE, Streamtape, Filemoon and the like), inside an iframe. yt-dlp has no extractor for these hosts, so the page URL gives nothing, and the media URL the Extension spots fails too: the hosts' servers only serve the stream to requests that look like they come from their own player (the Referer of the iframe, sometimes its Origin, cookies and the browser's user agent). Some players also use DASH (.mpd), which the Extension doesn't spot at all. And when a stream ends up in a container like MPEG-TS or FLV, the file is less handy than an MP4. Ant Download Manager handles all this; I want the same: press play, pick the video in the popup, get a file VLC plays.

## Solution

- The **Extension** remembers, for each Detected Video, the headers Chrome actually sent with the media request (Referer, Origin) and spots DASH manifests. When I pick such a video, the popup sends the App those headers plus Chrome's user agent and the cookies Chrome has for the media URL.
- The **App** hands them to yt-dlp whenever it works from the media URL (List Formats and the Download itself), keeps them with the Download so pause, resume, retry and App restarts still work, and forgets the cookies once the Download is Done or deleted.
- After yt-dlp finishes, a video in a container that isn't widely playable (MPEG-TS, FLV...) is remuxed by ffmpeg into MP4, or into MKV when the codecs don't fit in MP4. Stream copy only: no re-encoding, no quality loss. If neither works, the original file is kept.
- No site-specific code: the stream is caught from the network once the player plays. DRM-protected streams (licence-based encryption such as Widevine) are not supported and never worked around.

## User Stories

1. As a user, I want a video playing in a hosting site's iframe player to download from the media URL the Extension spotted, so that hosts yt-dlp doesn't know still work.
2. As a user, I want the App to send the same Referer and Origin Chrome sent for that stream, so that servers that check them serve the file.
3. As a user, I want the App to send Chrome's user agent and the cookies Chrome has for the stream's site, so that servers checking them serve the file too.
4. As a user, I want those headers used for listing Formats and for every segment of the download, so that HLS and DASH streams don't fail half-way.
5. As a user, I want pause, resume, retry and App restarts to keep using those headers, so that a paused stream continues.
6. As a user, I want the cookies forgotten once the Download is Done or deleted, so that they don't stay around longer than needed.
7. As a user, I want DASH manifests (.mpd) spotted like HLS playlists, so that players using DASH work.
8. As a user, I want a DASH video's separate video and audio merged into one file, so that VLC plays it with sound.
9. As a user, I want MPEG-TS and FLV results turned into MP4 (or MKV when MP4 can't hold the codecs) without re-encoding, so that the file is handy and loses no quality.
10. As a user, I want the original file kept when that remux fails, so that I never lose a finished download.
11. As a user, I want MP4, MKV, WebM and audio files left untouched, so that nothing is converted needlessly.
12. As a user, I want videos the page URL already works for (YouTube...) to behave exactly as before, so that nothing regresses.

## Implementation Decisions

### Extension

- **Detection** (pure): `.mpd` and `application/dash+xml` → kind `dash` (popup shows "dash"). Segments (`.m4s`, `.ts`) still ignored.
- **Request headers**: the background worker listens to `webRequest.onSendHeaders` (`requestHeaders`, `extraHeaders`) and keeps the Referer and Origin of recent requests by request id (in memory, short-lived). When `onResponseStarted` turns a response into a Detected Video, those headers are stored with it; when none were seen, the request's initiator (origin of the frame that asked) is the Referer. The per-tab state keeps `{ mediaUrl, kind, referrer, origin }`.
- **Popup → App**: for a Detected Video with a media URL, List Formats and Create Download carry `referrer`, `origin`, `userAgent` (navigator.userAgent) and `cookies` (Cookie header built from `chrome.cookies.getAll({url: mediaUrl})`, same builder as Captured Downloads). The page entry sends none.

### App

- **API**: List Formats and Create Download accept optional `referrer`, `origin`, `userAgent`, `cookies`. They apply only to the media URL: the page URL is still tried bare first, as today. Create Download stores them only when the Download's source is its media URL.
- **Download Store**: one new column `origin` (ALTER TABLE, like the others). Video Downloads reuse `referrer`, `cookies`, `user_agent`. Cookies cleared at Done (as for File Downloads) and gone with the row on delete.
- **Engine**: `ListFormatsAsync` and `DownloadRequest` take optional request headers. yt-dlp gets `--referer`, `--user-agent`, `--add-headers Origin:...`, and the cookies as a temporary Netscape cookie file (`--cookies`) scoped to the media URL's host, written in the system temp folder and deleted when yt-dlp exits (so they never appear on a command line). No headers → same arguments as today.
- **Playable container**: after yt-dlp reports the final file, the Engine checks its extension. `ts`, `m2ts`, `mts`, `flv`, `f4v` → `ffmpeg -c copy` into `stem.mp4`; if that fails, into `stem.mkv`; if that fails too, keep the original. Output is written to a `.part` file and renamed when complete; the source is deleted on success. Everything else is left as is.

### Not in scope

- Site-specific extraction or de-obfuscation for any host. "myTV" (no address yet).
- Playlists disguised as text or image files (option 3), container choice in the popup and re-encoding (option 2).
- DRM.

## Testing Decisions

- External behaviour only, through the existing seams.
- **Seam A, HTTP API + fake yt-dlp**: headers reach yt-dlp as the right flags for List Formats (media URL only) and Download, also after pause/resume and App restart; no headers → arguments unchanged; cookies cleared at Done; cookie file deleted after the run. Remux: a `.ts` result with a real ffmpeg becomes a playable `.mp4` (test skipped when ffmpeg isn't on PATH); with a broken ffmpeg the `.ts` is kept and the Download is Done.
- **Extension, node --test**: detection of DASH; per-tab state keeps referrer/origin; request body builder adds headers and cookies for media entries only.
- **Real tools**: real yt-dlp + ffmpeg against a local server that refuses requests without the right Referer (HLS, DASH, and a redirected MP4 like Streamtape's), then real Chrome for Testing with a page embedding a cross-origin iframe player.
