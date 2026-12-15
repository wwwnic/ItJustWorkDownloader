# Download Manager

A small personal tool for Chrome. The Extension spots videos playing on a page, and the App downloads them
with yt-dlp, so saving a video takes a few clicks. It can also take over Chrome's own downloads and keeps a
list of everything you downloaded.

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

### Add several links at once

Open the download list, choose **Add URLs**, paste one HTTP or HTTPS link per line, and click **Add to queue**.
The App checks links in order. **Settings → Max simultaneous downloads** controls how many files and videos
can download at once (1–16, default 3), including downloads started by **Play**. Raising the limit starts
waiting downloads immediately. Lowering it lets active downloads finish before filling free slots.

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

Then do steps 3 to 5 above. Install `yad` if you want a tray icon; without it the App still runs, and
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
