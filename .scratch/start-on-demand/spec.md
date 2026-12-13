# Spec: Chrome starts the App when the Extension needs it

Status: ready-for-agent

## Problem Statement

The Extension can't do anything without the App, and the App only runs when I start it myself (double-click `Start Download Manager.cmd`). When I forget, the popup says "App offline", my Chrome downloads stay in Chrome, and the download list doesn't open. I'd like the App to start by itself the moment I use the Extension, and not to run when I don't.

## Solution

**Start on demand** with Chrome native messaging. Chrome can start a program that the Extension names (a **Native Host**), registered once with Chrome. The App's own exe plays that part, so nothing else is installed:

- When the Extension needs the App and it isn't answering, it sends one message to the Native Host. Chrome runs `DownloadManager.App.exe` with the Extension's origin as its first argument; in that mode the App doesn't start its server: it starts a normal App in the background (minimized window on Windows, like the `.cmd` launcher), waits until it answers, replies and exits. The started App keeps running when Chrome closes the Native Host.
- **Registration**: every time the App starts normally it (re)writes its Native Host manifest and, on Windows, the registry key Chrome reads (`HKCU\Software\Google\Chrome\NativeMessagingHosts\com.itjustwork.downloadmanager`). No step for me beyond starting the App once after updating.
- **Which Extension may start it**: Chrome only lets the origins listed in the manifest's `allowed_origins` start it, and an unpacked Extension's id comes from its folder path. So the App learns it: an `/api` request with the right token and the Extension's id (`X-Extension` header, else an `Origin: chrome-extension://<id>` header) adds that id to the manifest (kept in the settings file, `ChromeExtensions`). A paired Extension is the one that holds the token, so pairing is what allows it. (Chrome sends no Origin on the Extension's GET requests, such as the health check: found in real Chrome, hence the header.)

Option 1 (start with Windows at login) is left out for now.

## User Stories

1. As a user, I want the popup to start the App when it isn't running, so that I never have to start it by hand first.
2. As a user, I want a Chrome download to still go to the App when the App was closed, so that it doesn't quietly stay in Chrome.
3. As a user, I want "Open download list" to start the App first, so that the list opens instead of an error.
4. As a user, I want the App not to start just because a page has a video, so that it only runs when I use it.
5. As a user, I want a clear reason when the App can't be started (not set up yet, or it stopped with an error), so that I know what to fix.
6. As a user, I want nothing to install or register by hand, so that pulling and restarting the App once is enough.

## Implementation Decisions

### App

- **Native Host mode** (`NativeHost`): `Program` checks `args[0]` before building the web app. If it starts with `chrome-extension://`, it runs the Native Host and returns; nothing is ever written to stdout but framed replies (Chrome reads stdout).
  - Message framing: 4-byte little-endian length + UTF-8 JSON, both ways. Messages over 64 KB are refused.
  - `{ "type": "start" }` → `{ "status": "running" | "started" | "failed", "message"?, "port" }`.
  - Settings: the same file the App uses (`SettingsPath` from the environment, else the default). Port from there.
  - "Running": any HTTP answer on `http://127.0.0.1:<port>/api/health` within 1 s.
  - Start: deletes `start-error.txt` in the settings folder, launches its own exe with no arguments and the App's usual working folder (the project folder that holds `wwwroot` for a built-from-source App, else the exe's folder), then polls health every 250 ms for up to 30 s. `start-error.txt` appearing → `failed` with its text; time out → `failed`.
  - Windows launch: `CreateProcess` with a new console window shown minimized without focus, no inherited handles, `CREATE_BREAKAWAY_FROM_JOB` (so a job Chrome may put the Native Host in doesn't close the App), retried without it if Windows refuses the breakaway.
  - Linux / macOS launch: `/bin/sh -c` with `setsid` when present, stdin/stdout/stderr to `/dev/null`, in the background, so the App outlives the Native Host and its process group.
- **Start error file**: when the App stops at startup (`StartupException`, or any exception out of `app.Run`), it also writes the message to `start-error.txt` next to the settings file.
- **Registration** (`ChromeRegistration`, a hosted service, on every normal start, failures only logged):
  - Native Host name `com.itjustwork.downloadmanager`; manifest `{ name, description, path, type: "stdio", allowed_origins }`, `path` = the App's own exe (`AppContext.BaseDirectory` + `DownloadManager.App[.exe]`; skipped with a log line if there's none, e.g. run as `dotnet x.dll`).
  - Windows: manifest in the settings folder + `HKCU\Software\Google\Chrome\NativeMessagingHosts\<name>` = its path.
  - Linux: `~/.config/google-chrome/NativeMessagingHosts/<name>.json` (and `~/.config/chromium/...` when that folder exists). macOS: `~/Library/Application Support/Google/Chrome/NativeMessagingHosts/`.
  - `ChromeHostsDir` (configuration) writes only there instead (tests: a Chrome `--user-data-dir`'s `NativeMessagingHosts`). `ChromeHosts=off` turns registration off (the in-process test host).
  - `allowed_origins` = `chrome-extension://<id>/` for each id in settings `ChromeExtensions`. The file is only rewritten when its content changes.
- **Learning the Extension**: middleware after token auth: an authorised `/api` request with `X-Extension: <32 a-p>` (else `Origin: chrome-extension://<32 a-p>`) whose id isn't known yet → add it to `ChromeExtensions`, save settings, rewrite the manifest. At most 10 ids kept (newest last).

- **One App at a time** (`InstanceLock`, added after the code review): the App takes `app.lock` next to the settings file (no sharing; flock on Linux / macOS) right after the host is built, before anything opens the settings or the Download List. A second App finds it taken, prints "already running" and exits with code 3, touching nothing (a second App used to pause the first one's running Downloads and delete finished videos' work files before failing on the port). The Native Host doesn't launch while the lock is held: it waits for that App to answer, and launches only if the lock is let go. The `.cmd` launcher keeps waiting on exit code 3.
- **Stuck App**: no answer within 30 s (launched, or holding the lock) → `failed` with `stuck: true` and a text saying the App is not responding and how to end it (Windows: `DownloadManager.App.exe` in Task Manager, Details tab; else `pkill -f DownloadManager.App`), then try again.

### Extension

- Manifest: `nativeMessaging` permission (0.5.0).
- `api.apiFetch` sends `X-Extension: chrome.runtime.id` with the token (CORS allows the header).
- `launch.js`: `startApp()` → `chrome.runtime.sendNativeMessage('com.itjustwork.downloadmanager', { type: 'start' })` with a 40 s timeout → `{ kind: 'started' | 'running' | 'not-set-up' | 'failed', message }`. "Specified native messaging host not found" and "Access to the specified native messaging host is forbidden" are `not-set-up`.
- Background `ensureApp()`: one start at a time (a second caller waits for the same one). Only when health is `offline` (never when unpaired or bad token). After it, Health is checked again and the badge repainted.
- Called when I use the Extension: popup opened, a Chrome download that would be taken over (capture on, everything else says capture; Health is checked again first, as the last check may be 30 s old), "Open download list" (popup button, settings page link, shortcut, notification). Not from the health alarm or Prepared Formats.
- Popup: while starting, the status line shows a spinner "Starting the App…"; then the usual view. Failure texts:
  - `not-set-up`: "The App isn't running. Start it once yourself; after that, Chrome starts it when you need it."
  - `failed`: "The App could not start: <message>"
- A Captured Download waits for the start (Chrome keeps downloading meanwhile); if it fails, Chrome keeps the download as today, with one notification giving the reason (e.g. the stuck App text). After a start that ran and failed, Chrome downloads don't try again for a minute (popup and download list still do). Chrome stops waiting for the Extension after about 15 s and saves the file itself; a start that took longer gives the App no second copy.

### Not changed

The `.cmd` launcher, pairing (the token is still pasted once), the App's API.

## Testing Decisions

- App: framing (round trip, too long, closed stdin), the start logic with a fake health check / launcher (running, started, start-error text, time out), registration (manifest content, origin learned once from an authorised request, not from a 401 or a non-extension origin), start-error file.
- Extension: `launch.js` outcome mapping with a fake `chrome.runtime`; `ensureApp` single flight.
- Real Chrome (Chrome for Testing 160, Linux, `.scratch/start-on-demand/e2e/run.mjs`): App registered into the test profile, Extension paired, App stopped → popup open starts it and shows the list; App stopped → a link download is taken over; the App still runs after Chrome closes the Native Host; manifest removed → "Start it once yourself"; bad yt-dlp path → the reason shows.
- Not testable here: Windows (registry, `CreateProcess`, job breakaway, minimized window). To check by hand.
