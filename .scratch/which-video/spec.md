# Spec: Which video is which in the popup

Status: ready-for-agent

## Problem Statement

On a page with many videos (a Facebook feed can have 20), the popup lists them by file name ("master.m3u8",
"123456_n.mp4") under the same page title. I can't tell which row is the video I'm watching, so I don't know what I'm
about to download.

## Solution

Two changes (items 1 and 2 of the plan Nicolas picked; 3 "show on page", 4 "right-click to download" and 5 "less
noise" are not part of this):

1. **Playing now on top.** The row of the video I'm watching, or watched last, comes first in the popup, marked
   "Playing now" or "Played last".
2. **Picture, length and quality per row.** Each row shows a small picture of the video (a frame from it, or its
   poster), its length, and its quality, where the Extension can find them.

Both rest on one new piece: the Extension watches the `<video>` elements of the page (a content script in every
frame) and links each Detected Video to the element that plays it.

## User Stories

1. As a user on a page with many videos, I want the one I'm watching listed first and marked, so I download the right one.
2. As a user who paused or scrolled past a video, I want the one I watched last listed first ("Played last").
3. As a user, I want each row to show a picture, the length and the quality, so I can tell rows apart without starting them.
4. As a user, I want a row the Extension can't match to keep working as today (file name, kind), with no wrong picture.
5. As a user, I want the popup to say so when the video playing now couldn't be matched to a row, instead of pinning a
   wrong one.

## Implementation Decisions

### Glossary

- **Player**: a `<video>` element on the page, as the Extension sees it (its address, whether it plays, a picture).
  Not VLC: VLC is "the media player" in Watch While Downloading.

### The content script (`extension/src/players.content.js`)

- Declared in the manifest: `<all_urls>`, all frames, `match_origin_as_fallback` (about:blank / srcdoc frames),
  `run_at: document_start`. No new permission: the Extension already has `<all_urls>` host access.
- It only reads `<video>` elements. Listeners in the capture phase on `document` for `loadstart`, `loadedmetadata`,
  `loadeddata`, `playing`, `pause`, `ended`, `emptied` (media events don't bubble but do pass through the capture
  phase), plus one scan of the videos already there. Videos inside shadow roots are not seen (their events don't leave
  the shadow root). The first event of a video also adds the same listeners on the video itself: a feed takes videos
  out of the page, and their `pause` no longer reaches `document`. Only real events count (`isTrusted`).
- Each element gets an id for its document: a random prefix per script run + a counter.
- It sends `{ type: 'player', id, event, src, stream, playing, duration, width, height, poster, thumb? }` to the worker:
  - `src`: `currentSrc` when it is an http(s) address, else '' ; `stream` true when the source is a `blob:` (Media
    Source: hls.js, dash.js, Facebook) or a `srcObject`.
  - `duration`: seconds when finite, `'live'` when infinite, else null. `width`/`height`: `videoWidth`/`videoHeight`.
  - `poster`: the poster address when http(s).
  - `thumb`: a frame grabbed on a canvas, 160 px wide, JPEG: on `loadeddata`, one second after `playing`, and on
    `pause`, at most once every 10 s per element (the one after `playing` always). None for a protected video
    (`mediaKeys`: its frames draw black). A video from another site without CORS can't be read (the canvas is
    "tainted"): no frame then, the poster is used.
- At most one report per element every 500 ms, except play/pause changes. When the Extension is reloaded or updated,
  the old script stops quietly (its messages fail). Pages already open then need a reload to get pictures again.

### Worker (`background.js`) and the pure module `players.js`

- State in `chrome.storage.session`, one key per tab `players:<tabId>`: `{ players: { [id]: Player }, hits: { [mediaKey]: { frameId, at: [ms] } } }`
  (`players.js` works on `{ [tabId]: that }`).
  - Player = the last report, plus `frameId` (Chrome's, from the message sender), `attachedAt` (time of its last
    `loadstart`: a source was set), `playing`, `playedAt` (last time it started playing), `spans` (last 5 playing
    periods `[start, end|null]`), `seenAt`.
  - Hits: times the tab's network got a response for a Detected Video's address (the first time and later ones:
    players ask the same file again for each range), with the frame that asked. At most one per second, 30 kept per
    address, 100 addresses per tab.
  - Reports are checked before they are kept (ids, addresses http(s) only and at most 2048 characters, picture only
    `data:image/jpeg;base64,` up to 40 000 characters, numbers in range). At most 40 Players per tab (the least
    recently reported goes; never one playing). Pictures have 400 000 characters of room per tab: the Players
    playing keep theirs first, then the most recently reported (a usual picture is 5 to 10 thousand).
  - Times are the worker's own clock on receipt (same clock as webRequest).
- A frame that loads a new document forgets its Players; a new page in the tab (main frame load) or a closed tab
  forgets the tab's Players and hits. A history change (Facebook's own navigation) keeps them, like the Detected Videos.
- **Linking** (`linkVideos`, pure): each listed Detected Video gets at most one Player:
  1. **Same address**: a Player whose `src` is the entry's media address (hash dropped). Sure.
  2. **Timing, same frame**: otherwise, for the frame the entry's responses came from. Each hit is a vote for the one
     Player there that was busy at that moment: its source was set less than 5 s before to 10 s after, or it was
     playing (from 1 s before to 3 s after). A hit with two or more busy Players counts for no one, and neither does
     one whose only busy Player is linked by address (it was its own file's traffic). Most votes wins; a tie links
     nothing. Votes only from playing need at least 2 (a feed fetches the next video ahead while one plays); one
     vote at the moment the source was set is enough.
  3. **Page player**: the page entry of a page that plays a stream the Extension doesn't list (YouTube) gets the
     main frame's stream Player that played last.
  One Player may get several entries (a master and a media playlist; Facebook's separate picture and sound files).
- **Playing now** (`pinned`): the Player playing now that started last; if none plays, the one that played last.
  Its linked entries come first, in the order spotted, marked `now` or `last`. When that Player has no linked entry,
  nothing is pinned and the popup says "The video playing now isn't matched to a row yet." (or "...played last...").
- Prepared Formats: the pinned entries are prepared first. A prepare is planned when a Player starts playing, and
  when a response comes in while one plays (its file may only now be linked), unless one is already planned.

### Popup

- Each row: a 64×36 picture on the left (the Player's frame, else its poster, else the Formats' picture), the
  length over its corner ("3:24", "1:02:10", "Live"). Without a picture: a grey box with the kind ("MP4", "HLS"), as
  the kind badge today.
- Detail line: as today ("File · clip.mp4 · up to 720p"); when the Formats aren't known yet, or name no height
  ("Original (mp4)"), and the row is the whole video the Player plays (linked by address, the page entry, or a
  playlist: HLS, DASH): the Player's height ("720p"). Not for a single file linked by timing: it may be the sound,
  or another quality.
- Pinned rows: a light green background and a first line "▶ Playing now" or "Played last".
- The order is fixed when the popup opens; pictures, lengths and qualities update while it is open.
- A click on a row opens its format picker right under that row (the row stays highlighted), scrolled into view,
  so a list of 30 videos needs no scrolling to reach the Download buttons. A new render keeps it under its row.

### The "Download" button on a video (`video-button.content.js`, `permalink.js`)

- Asked after Nicolas's test: on Facebook, matching files to players doesn't find the video played, so a second,
  simpler way: point at a video on the page, press its button.
- In every frame, a small "⬇ Download" button shows at the top right of the video under the pointer (at least
  160×90; the topmost when several overlap; found by position, since players lay their own controls over the video).
  It lives in a closed shadow root on a fixed element outside the page's body; the page's styles don't reach it, and
  its clicks don't reach the page. Scrolling hides it until the pointer moves.
- Its address (`permalink.js`, pure): from the video's containers, nearest first, stopping before a container that
  holds another video (a feed), the links in each; the nearest container with a video's own link (`/videos/`, `/reel/`,
  `/watch/?v=`, `/share/v/`, `/shorts/`...) or a post's link (`/posts/`, `permalink.php?story_fbid=`, `/status/`...)
  decides, a video's own link first. Links are kept only on the page's own site (www., m., web. are the same site),
  with tracking parameters (`__cft__`, `__tn__`, `fbclid`, `utm_*`) and the hash dropped; patterns read the path (a
  query value like `?next=/video/1` never counts). A video's own page with only one video (TikTok, YouTube) is that
  video, whatever it links to. Without a link: the page when it is itself a video's link, else the video's own file
  when the tab already lists it, else the page. Up to 60 containers are looked at (on a click only).
- The worker checks the message (from this Extension's content script, the page address http(s) and on the sending
  frame's site, a file only when the tab already lists it, then taken as listed with its player's headers: the page
  chooses the video's address, and the App would fetch it with the site's cookies), keeps it as the tab's chosen video for 2 minutes (`chosen:<tabId>` in storage.session), and
  opens the popup (`chrome.action.openPopup`). When the popup can't open (another window has focus), the button says
  "Click the Download Manager icon" and the video waits for that click; a refused one says "Can't download this one".
  The button keeps the player's focus, and hides when the pointer leaves the window.
- The popup shows the chosen video first ("⬇ Chosen on the page", "Its own link · /reel/123") and opens its picker at
  once. The App reads a page address with yt-dlp, without the page's cookies, as for the page row today.
- When the popup was still starting the App, the chosen video's picker opens only if no other row was clicked meanwhile.
- Settings: "Show a Download button on videos" (on by default, `videoButton` in storage.local).
- Limits: real Facebook not checked (no account used); a video only shown to signed-in people may need cookies,
  which the App doesn't send for page addresses; a page whose posts have no link near the video gets the page or the
  file.

### App: length and picture in List Formats

- `FormatList` and the List Formats answer get `durationSeconds` (number or null) and `thumbnail` (http(s) address
  or null). From yt-dlp's `duration` and `thumbnail`; from Quick Formats for HLS (the sum of the pieces). A plain
  file read by Quick Formats has neither.
- The popup uses them for rows the Extension couldn't link (a page entry, a file that never played).

## What can't be matched (honest limits)

- On Facebook, the files have no page names. A video is matched by timing: a video that played for a few seconds is
  matched well; a video in a feed that was only loaded ahead, while others loaded at the same moment, is not matched
  (no picture, no length from the page). Facebook can also list one video as several rows (picture and sound, several
  qualities); item 5 of the plan would merge those.
- HLS (`.m3u8`): the playlists are fetched once, when the video loads. Matching relies on that moment; two videos
  that load together stay unmatched.
- A video that starts playing right away gets its link after a second response or two, a few seconds in.
- On Facebook the first pinned row may be the sound file of the video (both are linked to it).
- A video from another site without CORS: no frame, only the poster (if any) and the length.
- Videos inside shadow roots (some custom players) are not seen.
- Pages open before the Extension was installed or updated: reload them for pictures.
- Not checked on real Facebook (no account used); the check uses a local page that behaves like one.

## Testing Decisions

- Extension (`node --test`): `players.js`: report cleaning, address link, timing votes (one busy Player, two busy =
  no vote, tie = no link), page player, pinned now/last/none, frame and tab forgetting, limits; row facts (length text,
  picture choice); `toPrepare` order with pinned entries.
- App (xUnit): yt-dlp `duration` / `thumbnail` parsed (thumbnail only http(s)); HLS Quick Formats duration; List
  Formats answer carries them.
- Real Chrome (`e2e/run.mjs`): a local page with 20 videos: plain files (`<video src>`), Media Source players fed by
  `fetch` (like Facebook), one HLS-style playlist, one in an iframe from another port, one cross-site without CORS with a
  poster. Checks: the row of the video playing is first and marked; after pause it is "Played last"; switching videos
  moves the pin; each matched row has a picture and the right length; the cross-site one shows its poster; a video
  only loaded ahead together with another stays unmatched (no wrong picture).

## Out of Scope

- Show on page (hover), right-click to download, hiding short clips, merging qualities (items 3-5).
- A frame grab by the App (ffmpeg) for rows that were never on screen: it would download from every row's address.
