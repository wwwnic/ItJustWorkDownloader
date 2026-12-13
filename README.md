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
