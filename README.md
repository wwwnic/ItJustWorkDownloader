# Download Manager

A small personal tool for Chrome. The Extension spots videos playing on a page, and the App downloads them
with yt-dlp, so saving a video takes a few clicks. It can also take over Chrome's own downloads and keeps a
list of everything you downloaded.

When the App accepts a video from the extension, a confirmation appears for five seconds at the bottom
right of the video's webpage. Chrome downloads taken over by the App show the same card on the active
page, with the filename only when the referrer matches the site's origin. Hover to keep the card open
or choose **View downloads**. Chrome blocks the card on protected pages.
The picker closes after a successful confirmation and any requested playback launch. If the card is
blocked or you turn off **Show download confirmations on webpages** in the Extension settings,
the picker shows its own confirmation and Chrome takeovers use a green check on the extension icon.
Successful downloads do not trigger a Windows notification.

Windows is the main target. Linux works too (see below).

## You need

- Google Chrome
- [.NET 10 SDK](https://dotnet.microsoft.com/download) and [Node.js](https://nodejs.org) (LTS), to build it
- [yt-dlp](https://github.com/yt-dlp/yt-dlp) and [ffmpeg](https://ffmpeg.org), on your PATH

On Windows, winget installs all four (open a new terminal afterwards so the PATH is fresh):

```
winget install Microsoft.DotNet.SDK.10
winget install OpenJS.NodeJS.LTS
winget install yt-dlp.yt-dlp
winget install Gyan.FFmpeg
```

## Try it on Windows

1. Get the code: `git clone https://github.com/wwwnic/itjustworkdownloader`, or download the ZIP and unzip it.
2. Double-click **Build Download Manager.cmd**. It builds everything and starts the App. The App has no window:
   its icon sits in the notification area (it may be hidden under the ^ arrow).
3. In Chrome, open `chrome://extensions`, turn on **Developer mode**, click **Load unpacked** and pick the
   `extension` folder.
4. Open a page with a video and play it. Click the Extension's icon, click the video, pick a format and
   click **Download**.
5. To see your downloads, click **Open download list** in the Extension, or press **Alt+Shift+L**.

Files go to `Downloads\DownloadManager` in your user folder.

### Find a playlist again with Collections

In **All downloads**, search for a course or playlist, tick the matching downloads and choose
**Add to collection → + New collection**. Give it a name and choose **Create and add**.
Use **Select all** to include matches beyond the rows already on screen. You can untick exceptions.

Open the Collection in the sidebar or use **Collections ▾** in the Side Panel. The search box now
searches just that Collection. Choose **Add URLs** here to file new links in the same place.
Use the **•••** menu to pin a favorite, rename it or delete the Collection.

One download can belong to several Collections without copying its file. **Remove from collection**
keeps it in All downloads. **Move to** changes just the open membership and keeps the others.
**Uncategorized** shows downloads with no memberships. Deleting a Collection leaves all downloads
and files intact. **Delete download** removes the download from every Collection.

### Resume in VLC

Choose **Play** in the app or extension. With **Settings > Playback > Resume playback in VLC**
on, each launch opens its own VLC window. The app checks VLC roughly every five seconds through
a password-protected interface on 127.0.0.1. It stores the latest position locally, including
backward seeks. Keep the app running. Opening a file outside the app or copying a player link
doesn't start tracking.

Choose **Continue watching** in the sidebar, or **In progress** in a collection's watch
filter. **Resume** starts 15 seconds before the saved time by default, never earlier than zero.
Choose **Settings > Playback > Rewind when resuming** to turn this off or select 5, 10, 15, 30
or 60 seconds. The list shows the saved time. Hover over **Resume** to see where VLC will start.
**More actions > Start over** starts at zero.
**Reset progress** clears the bookmark and stops tracking that session. Closing VLC immediately
after a seek may leave the previous sample saved. Seeking depends on the media and the
available parts of a download.

At 95% the app marks the video **Watched** and clears its bookmark. Skipping ahead counts.
Seeking back before 95% in the same session resumes tracking. Replaying an already watched
video keeps its mark unless you choose **Start over** or **Mark as unwatched**.
If VLC reports no duration, mark it watched manually. Turning off automatic marking clears
the bookmark at 95% without marking it watched. Turning off resume returns control to VLC,
with an optional **Mark as watched on Play** switch.

**Unwatched** shows media with neither a bookmark nor a watched mark. Collection counts show
unwatched media / total downloads. A video in two collections inside one folder counts once
in that folder. Search, date and download state work alongside watch status.

### Find a saved video in Chrome

Open the extension on a video page. **Already downloaded** shows the saved title, format,
size when known, date and watch status. Choose **Play** or **Show in folder**, or click
the detected video to pick another format. Only completed media files still on disk qualify.
The lookup uses the detected page or stream address, ignoring fragments. Standard YouTube
watch links can also match an existing www.youtube.com/watch?v= link by video ID even
if the timestamp or playlist changed. A changed stream address may not match.

### Add several links at once

Open the download list, choose **Add URLs**, paste one HTTP or HTTPS link per line, and click **Add to queue**.
Accepted links appear immediately. The App checks a few links ahead, starting checks for the same host
at least two seconds apart. Paste individual video links for a batch. A channel URL won't import all its videos.
**Settings → Max simultaneous downloads** controls how many files and videos
can download at once (1–16, default 3), including downloads started by **Play**. Raising the limit starts
waiting downloads immediately. Lowering it lets active downloads finish before filling free slots.

Temporary network failures get up to three retries after 5, 15 and 60 seconds. The retry count resets
when the download finishes more segments or fragments than it did on any earlier failed attempt.
Repeating the same portion of a file does not reset it. While offline, the App
waits for connectivity and staggers the first checks and downloads when it returns.
A site's rate limit suspends active downloads from that site and takes priority over scheduled retries. The App waits for the
server's deadline or shows **Resume site** for an explicit stop or a rate limit without a usable deadline. Other sites can
continue. The App monitors yt-dlp warnings while it runs. When multiple delays are reported, the
latest deadline applies. A 429 without its own usable delay still requires **Resume site**.
When the pause ends, parallel requests wait for one trial response before continuing.
This wait does not use up the network timeout for file probes or quick format checks.
Progress made before a site pause or a network outage still counts toward recovery.
After restarting the App, resume unfinished downloads yourself. Site limits still apply.

For partial HTTP files, the App checks the original and final URLs, size and file version before reusing
saved bytes. A matching strong ETag is required. A Last-Modified date alone can match different versions
created in the same second, so in that case the App starts over.

For generated AllDebrid links, paste one per line and choose **Direct file**. Auto also recognizes AllDebrid
MKV links. Each AllDebrid file uses one continuous connection to avoid repeated range requests. On retry
the App keeps the contiguous beginning of a matching partial file. If the server ignores a resume request
and returns the full file, the transfer starts over from byte zero.

**Auto** recognizes common file links and chooses the best available video format for supported pages.
Choose **Direct file** for file links without an extension, or **Video** to treat every link as a video.
For sites that need your browser session or a running embedded player, use the Extension on that page.
You can close the box while links are being checked. Reopen it to review skipped lines, fix them, or choose
**Download anyway** for a duplicate.

### Starting the App

The Extension pairs with the App by itself. Once the App has run once, it starts with Windows (you can
turn that off in the App's Settings), and Chrome starts it when needed if it isn't running. Next time you only need **Start Download Manager.cmd**, or nothing at all. After a `git pull`, run the Build
script again and reload the Extension on `chrome://extensions`.

Before you delete this folder for good, untick **Start with Windows** in the App's Settings, so
Windows doesn't keep trying to start an App that isn't there.

## Try it on Linux

Same requirements (install them with your package manager). Then, in the repo folder:

```sh
(cd web && npm ci && npm run build)
dotnet build app/DownloadManager.slnx -c Release
./"Start Download Manager.sh"
```

Then do steps 3 to 5 above. Install `yad` to use the tray icon or **Locate file**. The App also runs without it, and
`./"Stop Download Manager.sh"` stops it. Files go to `~/Downloads/DownloadManager`. It starts when you log in
(an entry in `~/.config/autostart`), unless you turn that off in the App's Settings.

## If something goes wrong

- **The App doesn't start**: it usually can't find yt-dlp or ffmpeg. Its log says why:
  `%APPDATA%\DownloadManager\logs\app.log` on Windows, `~/.config/DownloadManager/logs/app.log` on Linux.
  You can also set `YtDlpPath` and `FfmpegPath` in `settings.json`, one folder up from `logs`.
- **The Extension says it isn't paired**: start the App once, then open the Extension again. If it still
  isn't paired, copy the token from the App's page (Settings) into the Extension's Settings.
- **A video isn't found**: play it for a moment first, then open the Extension.

The words used across the project (Extension, App, Pairing and so on) are explained in [GLOSSARY.md](GLOSSARY.md).
