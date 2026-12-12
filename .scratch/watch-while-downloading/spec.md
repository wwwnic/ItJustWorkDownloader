# Spec: Choose the connection count, watch in VLC while it downloads

Status: ready-for-agent

## Problem Statement

A File Download always uses 8 connections, and a video stream 3. I want to choose. More than that: when I open a page with a video, I want to start watching right away in VLC while the App downloads it, like a YouTube buffer that never stops: all connections at full speed, in order, until the whole video is on disk. Today that's impossible: a File Download's 8 Segments all finish at about the same time, so the start of the file is only ready at the very end, and a plain-file video goes through yt-dlp over one connection. A video with separate video and audio streams only gets its sound when yt-dlp merges them at the end.

## Solution

- **Connections**: two settings on the web page, *File connections* (default 8) and *Stream connections* (default 3), from 1 to 16. Each Download can override the count from its row, also while it is Downloading (the change applies at once).
- **In order**: a File Download is cut into small Segments (1 to 8 MiB) instead of one per connection. The connections always take the next missing Segment after the **Play Position**, so the file fills from its start like a buffer, at full speed. Nothing slows down when nobody watches.
- **The App fetches videos itself**: yt-dlp still finds the video (title, Formats, and at download time the real stream URLs with their headers). Then the App fetches it: a plain file as Segments, an HLS or DASH stream as **Fragments** (yt-dlp's term), several at once, in order. A video with separate video and audio fetches both **Tracks** side by side. At the end the App assembles the file (ffmpeg stream copy, never re-encoding) into MP4, else MKV, as today. Anything the App can't fetch itself (encrypted with something else than AES-128, live streams, other protocols, "Audio only" extracted from a file) still goes through yt-dlp, as today, with *Stream connections* as its `--concurrent-fragments`.
- **Watch**: each Download that holds a video has a **Playback Link** on 127.0.0.1. A *Play* button starts VLC on it (and a *Copy link* button gives it for any player). A plain file is served with byte ranges; a stream is served as a local HLS playlist whose Fragments come from disk, with a separate audio Track as an HLS audio rendition so the sound plays from the start. When the player asks for something not downloaded yet, the App waits for it and moves the connections there: the Play Position follows what the player reads. Jumping ahead works: the connections in flight elsewhere stop at once (their progress is kept) and start from the new position, then fill the rest afterwards.
- **Buffer bar**: the row shows which parts are on disk, like a video player's buffer.
- **Extension**: the popup gets *Download & watch* next to *Download*: it creates the Download and starts VLC at once.

## User Stories

1. As a user, I want to set the number of connections for files and for streams on the web page, so that I can go faster or spare a server.
2. As a user, I want to change one Download's connections from its row, even while it downloads, so that I can tune a slow one.
3. As a user, I want a File Download to fill from its start, at full speed, so that a video file can be watched while it downloads.
4. As a user, I want plain-file videos (Streamtape-like) fetched over several connections, not one, so that they download faster.
5. As a user, I want HLS and DASH videos fetched Fragment by Fragment in order, several at once, so that they can be watched while they download.
6. As a user, I want a video with separate video and audio to have its sound from the start, so that I can watch it right away.
7. As a user, I want a Play button that starts VLC on the Download within seconds, so that I don't wait for the end.
8. As a user, I want a Copy link button, so that I can open the video in another player.
9. As a user, I want to jump ahead in VLC and have the App fetch that part first, then the rest, so that skipping works.
10. As a user, I want a buffer bar on the row, so that I see what is already on disk.
11. As a user, I want *Download & watch* in the popup, so that I arrive on the page and start watching in one click.
12. As a user, I want the finished file to be the same as today (MP4, else MKV, no re-encoding), so that nothing changes for my library.
13. As a user, I want pause, resume, retry and App restarts to keep what was fetched, so that nothing is fetched twice.
14. As a user, I want Play to start a Paused or Waiting Download right away, so that I can watch it now.
15. As a user, I want videos the App can't fetch itself to still download through yt-dlp, so that nothing regresses.

## Implementation Decisions

### Settings and API
- `AppSettings`: `FileConnections` (8), `StreamConnections` (3), `VlcPath` ("" = look in the usual places: Program Files, /Applications, PATH). Values clamped to 1..16 when loaded and saved.
- `GET /api/settings` → `{ fileConnections, streamConnections, vlcPath, vlcFound }`; `PUT /api/settings` with any of the three saves settings.json and applies to running Downloads that use the default.
- Download store: new nullable column `connections` (override). API: `POST /api/downloads/{id}/connections { connections: n | null }`.
- Download JSON gains `connections` (the count in use), `connectionsOverride`, `playable`, `playUrl`, `buffered` (list of `[from, to]` fractions of the main Track, merged, at most 100 ranges).
- `POST /api/downloads/{id}/play` → starts it if Paused, Waiting or Failed (ahead of the queue, even when 3 already run), starts VLC on the Playback Link, answers `{ playUrl }`; `422 vlc_not_found` (with `playUrl`) when VLC can't be found.

### Segments in order (File Engine)
- Segment size: file size / 4096, clamped to 1..8 MiB. A **Segment Queue** hands each connection the first Segment that is neither on disk nor in flight, starting at the Play Position and wrapping round to the start. Each Segment keeps how many of its bytes are on disk, so a stopped Segment continues.
- When the Play Position moves outside the Segments in flight, those further than *connections × 2* Segments away are stopped (their progress kept) and the connections start again from the new position.
- Control file version 2 (`.part.ctrl`): validators, Segment size and the bytes done per Segment. A version 1 file (8 big Segments) is converted, keeping every byte already on disk.
- Connection count can change while running: extra connections start, surplus ones stop after their current Segment.

### Videos fetched by the App (Stream Engine)
- At each run, `yt-dlp -J -f <format>` with the player headers gives the stream URLs: `requested_formats` (two Tracks) or the selected format itself (one Track). Per Track: `protocol` `http`/`https` → a plain file through the File Engine's Segments; `m3u8_native` → the App reads the media playlist; `http_dash_segments` → `fragments` + `fragment_base_url`. Headers: the format's `http_headers`, plus the Download's cookies on the media URL's host only. Anything else → yt-dlp as today.
- HLS: `EXTINF`, `EXT-X-BYTERANGE`, `EXT-X-MAP`, `EXT-X-KEY` (`NONE`, `AES-128` decrypted by the App), `EXT-X-DISCONTINUITY`; a live playlist (no `EXT-X-ENDLIST`) or any other key method → yt-dlp.
- Fragments are saved one file each in `<stem>.parts/<track>/` (written to `.tmp`, renamed when complete, decrypted); `track.json` records the Fragment count and durations, and a different count on resume starts that Track over.
- Assembly: each Track's Fragments concatenated (init segment first), then one ffmpeg stream copy into `stem.mp4` (`-movflags +faststart`), else `stem.mkv`; both Tracks merged in the same step. The `.parts` folder is deleted when no player has asked for it for a minute (and at App start for Done Downloads).

### Playback server
- `GET /play/{key}/{id}/...`, `key` = first 32 hex of HMAC-SHA256(token, "play:{id}") (VLC can't send the X-Token header). Routes: `file` (byte ranges; waits for missing Segments), `index.m3u8` (master: video Track + audio rendition), `t{n}.m3u8` (VOD media playlist per Track), `t{n}/{i}` (one Fragment; waits for it), `t{n}/init`.
- A Download that is Done serves its final file with byte ranges. Two plain-file Tracks (video-only + audio-only) are served as `t0`/`t1` files and VLC is started with `--input-slave`.
- The Play Position of a Track is where the latest read is (byte offset or Fragment index).

### Web page and Extension
- A Settings section (file connections, stream connections, VLC path). Row: buffer bar instead of the plain progress bar, a connections selector (default, 1..16), *Play* and *Copy link*.
- Popup: *Download & watch* calls Create Download then Play.

### Not in scope
- A player in the web page; subtitles; DRM (never worked around); live streams (still yt-dlp, no Play until Done).

## Testing Decisions

- External behaviour through the existing seams: the HTTP API with fake yt-dlp and a scripted local file server (Seam C). New test servers serve HLS (TS and fMP4, AES-128), DASH and plain files with ranges, slowly enough to watch the order.
- Segment Queue: unit tests on its order (from the Play Position, wrap round, stop far Segments).
- Real tools: real yt-dlp + ffmpeg + VLC 3 (`cvlc` with dummy outputs) against local pages: VLC must decode video and audio within seconds of Play while the Download is still running, a jump must be served, and the final file must decode without errors. Then real Chrome for Testing for *Download & watch*.
