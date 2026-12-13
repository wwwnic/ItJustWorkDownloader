# Spec: the App lives in the tray, and the Extension pairs itself

Status: ready-for-agent (Nicolas's answers to the open questions are in the last section)

## Problem Statement

The App still looks like a dev tool. When it starts (by the `.cmd` launcher, or by Chrome through the Native Host) a console window opens and stays in the taskbar; closing that window is the only way to stop the App, and the only place its messages show. I'd like it to behave like a normal Windows program: no terminal, an icon in the notification area (tray) that opens the download list and quits the App.

Setting it up is also fiddly: I start the App, copy the token it prints, open the Extension's settings and paste it. Only after that can Chrome start the App by itself, because the App only learns the Extension's id from a request that carries the token. I'd like the Extension to pair itself the first time, without weakening what websites and other extensions can reach.

The installer (Start menu shortcut, Start with Windows, registering with Chrome at install time) is not in this spec; what would make it easy later is noted at the end.

## Solution

1. **No console, a Tray Icon.** On Windows the App's exe becomes a GUI program (no console window at all, whoever starts it). While the App runs, a Tray Icon offers Open download list, Open downloads folder, Open log and Quit; its tooltip says how many Downloads are running and waiting. What used to print in the console goes to a log file. A start error shows in a message box when I started the App myself, and in the popup (as today) when Chrome started it. Linux and macOS keep the console and get no tray for now.
2. **Automatic pairing.** The Extension gets a fixed id (a public `key` in its manifest), which the App knows in advance and registers with Chrome from its very first start. The Extension then asks the Native Host for the token (Chrome's direct channel to the App's exe, which Chrome only opens for the ids the App registered), stores it and is paired. No copying. Pasting the token by hand stays as a fallback, and the App's page shows the token for that.

Each part works without the other; tickets 01-02 are the tray, 03-04 the pairing, 05 the real Chrome and Windows checks.

## User Stories

1. As a user, I want no terminal window when the App starts, so that it looks and behaves like a normal program.
2. As a user, I want an icon in the notification area while the App runs, so that I can see it is running and reach it.
3. As a user, I want the icon's menu to open the download list and my downloads folder, so that I don't need Chrome open to get to them.
4. As a user, I want to quit the App from the icon, with a warning when Downloads are running, so that I don't stop them by accident.
5. As a user, I want the icon's tooltip to say how many Downloads are running, so that I can tell at a glance whether it's busy.
6. As a user, I want to see why the App didn't start (message box, or the popup when Chrome started it), so that an error isn't lost now that there is no console.
7. As a user, I want a log file I can open from the icon, so that there's still a place to look when something goes wrong.
8. As a user, I want starting the App a second time to open the download list instead of doing nothing, so that the Start menu shortcut is always useful.
9. As a user, I want the Extension to pair with the App by itself the first time, so that I never copy a token.
10. As a user, I want the Extension to fix itself when the token changes (new settings file, token reset), so that I don't see "The App rejected the token".
11. As a user, I want only my Extension to be able to get the token this way, so that pairing stays as safe as today.
12. As a user, I want to still be able to paste the token by hand, so that I'm not stuck if automatic pairing can't work (another browser, a copy of the Extension with another id).

## Implementation Decisions

### 1. No console

- `DownloadManager.App.csproj`: `<OutputType>WinExe</OutputType>`. On Windows the exe is a GUI-subsystem program: Windows opens no console for it, whether Explorer, the `.cmd` launcher or Chrome starts it. On Linux and macOS `WinExe` builds the same exe as today (no effect), so the console stays there.
- **Native Host still works**: Chrome hands the Native Host its pipes as the process's standard handles, which a GUI-subsystem exe reads and writes like a console one (`Console.OpenStandardInput/Output`). To check on Windows (ticket 05); if Chrome on Windows can't talk to a GUI exe after all, fallback: a tiny console exe for the Native Host only, started hidden by Chrome (Chrome already starts native hosts without a visible window).
- **Started by**: `AppLauncher` (Native Host) starts the App with `--StartedBy=chrome`; the `.cmd` launcher with `--StartedBy=launcher`; anything else (Explorer, Start menu, a terminal) passes nothing. Read from configuration (`StartedBy`). It decides who gets told about a start error and whether a second launch opens the list.
- **AppLauncher on Windows**: drop `CREATE_NEW_CONSOLE` and the minimized window (`STARTF_USESHOWWINDOW`), keep `CREATE_BREAKAWAY_FROM_JOB` with today's retry without it, keep no inherited handles.
- **Log file** (`Logging/FileLogger.cs`, an `ILoggerProvider`, all OSes): `logs/app.log` in the settings folder (`%APPDATA%\DownloadManager\logs\app.log` by default). One line per entry: time, level, category (short), message, exception. At 1 MB it is renamed `app.1.log` (the old one is replaced) and a new one starts: at most 2 MB on disk. Same levels as the console (`Logging` section of appsettings). Writes go through one lock; a write that fails is dropped, never thrown. The console logger stays (Linux, macOS, a terminal on Windows).
- **The token is never written to the log.** `StartupChecks` stops printing it (`Console.WriteLine`); it logs "Pairing token created" on first run and the settings file's path. The token is still in the settings file (as today) and on the App's page (Settings, ticket 04).
- **Run from a terminal on Windows** (development): before anything touches `Console`, the App calls `AttachConsole(ATTACH_PARENT_PROCESS)`. When the App was started from a terminal this succeeds and the console logger writes there, as today; otherwise it fails and nothing changes. Not in Native Host mode (Chrome's pipes are stdout there). The terminal gets its prompt back at once (a GUI program doesn't hold it); the log lines still appear in it.
- **Start errors**: as today, `start-error.txt` (Native Host reads it) plus the log. New: when the App was not started by Chrome (`StartedBy` is not `chrome`) and runs on Windows, a message box (`MessageBoxW`, title "Download Manager", the message, an OK button) before exiting with code 1. The message for a missing yt-dlp / ffmpeg already says which setting to change and where the settings file is.
- **Quit endpoint**: `POST /api/app/quit` (token required, like every `/api`): answers 202 and calls `IHostApplicationLifetime.StopApplication()`. Running Downloads stop as they do today when the App stops (they are Paused on the next start). Used by the Tray Icon's Quit, by `Build Download Manager.cmd` and by the e2e scripts. Not shown in the web page or the Extension.
- **`.cmd` launcher** (`Start Download Manager.cmd`): starts the exe with `--StartedBy=launcher` (no `-WindowStyle Minimized`). When it didn't start: prints the text of `start-error.txt` if there is one, and points at the log file instead of "run it in a terminal".
- **`Build Download Manager.cmd`**: stops the App with `POST /api/app/quit` (token read from the settings file, as it already reads the port), waits up to 10 s for the process to end; only then today's fallback (stop its yt-dlp/ffmpeg children, then the App). `CloseMainWindow()` goes (a tray program has no main window). It starts the rebuilt App with `--StartedBy=launcher` and no `-WindowStyle`. The final text says "running in the notification area".

### 2. Tray Icon (Windows only)

- **How**: plain Win32 through P/Invoke in `Tray/TrayIcon.cs` (`Shell_NotifyIconW`, a hidden message-only window, `TrackPopupMenuEx`), in the style of `AppLauncher`. No change of target framework (`net10.0-windows` + WinForms would split the App and the test project by OS), nothing to install, the code compiles everywhere and only runs on Windows (`OperatingSystem.IsWindows()`). What the menu shows and does is plain C# in `Tray/TrayMenu.cs` (no Win32), so it is unit-tested on Linux.
- **Hosted service** `TrayIcon`: on `StartedAsync` (the server is listening) starts one background thread that creates the window and the icon and runs the message loop. On `StoppingAsync` it posts `WM_CLOSE`; the icon is removed (`NIM_DELETE`) before the thread ends, so no dead icon stays in the tray. Off when configuration `Tray=off` (the in-process test host sets it, also when the tests run on Windows) and on Linux / macOS.
- **Icon**: `app/DownloadManager.App/app.ico` made from `extension/icons/icon128.png` (16, 24, 32, 48, 256 px), also the exe's own icon (`<ApplicationIcon>`), so Explorer, Task Manager and a later Start menu shortcut show it. The tray loads it from the exe (`LoadImage` at the small-icon size of the current DPI).
- **Menu** (left or right click, the usual tray menu; more items can join it later):
  - **Open download list** (bold, the default): the App's page `http://127.0.0.1:<port>/` in the default browser (`ShellExecute`, as `Start Download Manager.cmd` does today). The page gets its token as it does in a tab Chrome opened (a navigation from outside a browser is `Sec-Fetch-Site: none`). Not the side panel: nothing outside Chrome can open it.
  - **Open downloads folder**: the download folder from Settings in Explorer.
  - separator
  - **Open log**: `app.log` in the default text editor.
  - separator
  - **Quit**: when Downloads are Downloading, a message box first: "2 Downloads are running. They will be Paused, and you can resume them from the list. Quit anyway?" (Yes / No). Then `StopApplication()`.
- **Double click**: Open download list (the menu's default, shown in bold), the usual shortcut for it.
- **Tooltip**: "Download Manager" when nothing runs; "Download Manager: 2 downloading, 3 waiting" otherwise (zero parts left out). Counted from the Download List every 2 s, the icon only updated when the text changes. Kept under the 127 characters Windows allows.
- **Explorer restarts** (crash, or a Windows update): the window listens for the `TaskbarCreated` message and adds the icon again.
- **First time**: Windows 11 puts a new icon in the hidden part of the tray. The first time the App runs with a Tray Icon, it shows one notification balloon ("Download Manager is running. Click its icon in the notification area to open the download list or quit."), then remembers it in the settings file (`TrayHintShown`). Only when not started by Chrome.
- **Second launch**: when the App finds another App holding `app.lock` and the other one answers on its port, it opens the download list in the default browser before exiting with code 3, unless it was started by Chrome or by the `.cmd` launcher (`StartedBy` set: those open the list themselves, or don't need it).

### 3. A fixed Extension id, and the Native Host hands out the token

**Why it is as safe as today.** The token protects the App's API from websites (any page can send requests to 127.0.0.1) and from other extensions. Today an Extension gets it only when I paste it; Chrome lets an Extension start the Native Host only if its id is in `allowed_origins`, and the App puts an id there only after a request with the token. After this change:

- Websites still can't use native messaging at all, and still need the token for HTTP. Nothing changes for them.
- Another extension from the Chrome Web Store: Chrome refuses `sendNativeMessage` for any id not in `allowed_origins`, so it can't ask for the token. Store extensions can't choose their id (the store assigns the key). Same as today.
- `allowed_origins` holds only our built-in id and ids that already held the token (learned as today). So the Native Host gives the token only to Extensions that either are ours or already have it. It checks that the caller's origin (Chrome passes it as the first argument and the caller can't change it) is in that list before answering.
- The weak spot is an unpacked extension with our public key: it gets the same id. Loading one needs Chrome's developer mode and a deliberate install on this account, and Chrome can't hold two extensions with one id (it would replace ours). Anyone who can do that can already read the token in the settings file, which is the same as today.
- The token travels over Chrome's pipe to the Native Host, never over the network. The Native Host never logs it.

**Fixed id.**
- Generate an RSA 2048 key pair once (`openssl genrsa 2048 | openssl rsa -pubout -outform DER | base64 -w0`). Only the public key goes in `extension/manifest.json` as `"key"`; the private key is not committed and isn't needed (it only signs `.crx` packages, which we don't make; an unpacked Extension and the store don't use it).
- The id follows from it: the first 16 bytes of SHA-256 of the DER key, written in hex with `0-9a-f` mapped to `a-p`. The Extension then has this id from whatever folder it is loaded, on every PC.
- App: `ChromeRegistration.BuiltInExtensionIds` holds that id. `allowed_origins` = built-in ids + `ChromeExtensions` from settings (learned, as today, at most 10). So Chrome can start the App for our Extension from the App's first start, before any pairing.
- A test reads `extension/manifest.json`, computes the id from `key` and checks it equals the built-in id, so the two can't drift.
- Chrome Web Store later: the store gives the item its own key and id. Either put the store's public key in `manifest.json` (dev and store builds then share one id, the usual way), or add the store id to `BuiltInExtensionIds`.
- Learning from `X-Extension` stays: it still covers a copy without our key (store build with another id, a test copy) paired by hand.

**Native Host `pair` message.**
- `{ "type": "pair" }` → `{ "status": "paired", "token", "port" }`, or `{ "status": "failed", "message" }`.
- It reads the settings file the App uses (`SettingsPath`, else the default) and does not start the App: pairing must work while the App is closed, and must not start it when a page merely has a video. No settings file or no token in it → `failed`, "The App hasn't run yet. Start it once."
- Caller check: the origin in `args[0]` must be a built-in id or in the settings' `ChromeExtensions`, else `failed` ("This Extension isn't allowed to pair automatically. Paste the token in its settings."). This only matters if the manifest on disk lists more than the settings do.
- `start` replies keep `port` and add nothing else. The Extension takes the port from `start` and `pair` replies (below).

### 4. The Extension pairs itself (0.7.0)

- `manifest.json`: `"key"` (above), version 0.7.0.
- New `pairing.js`: `autoPair()` → `sendNativeMessage(HOST_NAME, { type: 'pair' })` with a 10 s timeout → `{ kind: 'paired', token, port } | { kind: 'not-set-up', message } | { kind: 'failed', message }` ("not found" / "forbidden" from Chrome → `not-set-up`, as in `launch.js`). On `paired` it saves `token`, `port` and `pairedBy: 'auto'` in `chrome.storage.local` (Health is re-checked by the existing storage listener).
- When it runs:
  - `runtime.onInstalled` and `runtime.onStartup` when there is no token.
  - In `ensureApp` (popup opened, a Chrome download to take over, Open download list, side panel, settings page): when Health is `unpaired` or `bad-token`, pair first, check Health again, then the existing start when it is `offline`. So a first popup with the App closed goes: pair (token from the settings file), then start the App, then the list.
  - Not from the health alarm or Prepared Formats, like starting.
  - After a `pair` that failed, no new automatic try for a minute (like `START_RETRY_MS`), so a broken setup doesn't start a Native Host on every download. The settings page's button always tries.
- **Port**: when a `pair` or `start` reply carries a port different from the stored one, the Extension stores it. Today a port changed in the App's settings file leaves the Extension "offline" until I change it by hand.
- **Texts** (`health.js`): `unpaired`: "Not paired yet. Start the App once, or paste its token in Settings." `bad-token` (only after the automatic fix failed): "The App rejected the token. Open Settings to pair again." `paired`: unchanged; the settings page adds "(automatically)" when `pairedBy` is `auto`.
- **Settings page**: on top, the pairing state and a **Pair with the App** button (`autoPair()` then Health; shows the `not-set-up` / `failed` text when it doesn't work). Below, the token and port fields move under a closed "Pair by hand" section with one line: "The token is on the App's page, under Settings." Saving there sets `pairedBy: 'manual'`.
- **The App's page** (`web/src/Settings.jsx`): a "Pairing token" line with the token hidden and a Copy button, for pairing by hand. The page already holds the token (meta tag, or from the side panel), so this shows it to nobody new. In the side panel's frame it is the token the Extension gave it, so it's left out there (`embedded`).
- **Existing install** (my current unpacked Extension): its id comes from its folder path, so the `key` gives it a new id. Remove it on `chrome://extensions` and Load unpacked again once. Its settings (token, port, Prepare video info) and a changed keyboard shortcut are lost with the old id; it pairs itself, and the old id stays harmlessly in `ChromeExtensions` until it falls off the list of 10.

### Glossary

Add **Tray Icon** (the App's icon in the Windows notification area, with its menu) and **Pairing** (how the Extension gets the App's token: automatically from the Native Host, or pasted by hand). Native Host: "starts the App in the background if it isn't running, or gives a paired Extension the token, answers and exits."

### Not changed

The HTTP API (but the quit endpoint), CORS, token auth, the side panel's token handoff, the Native Host's `start`, Linux and macOS behaviour (console, no tray).

## Testing Decisions

Tests go through the App's public seams, as before: the in-process test host (`Tray=off`, `ChromeHosts=off`), `NativeHost` with fakes, and `node --test` for the Extension's pure modules.

- **App** (`TrayAndPairingTests`):
  - File logger: writes a line, rolls over at the size limit keeping one old file, a write to a locked/missing folder doesn't throw. No token in the log after a first run.
  - `TrayMenu`: tooltip texts (nothing running, downloading only, both, length cap); Quit asks only when something is Downloading; menu actions call the right seam (browser opener, folder opener, quit) with fakes.
  - Quit endpoint: 401 without token; 202 with it and the host's stop requested.
  - Second launch: lock held + other App answers + no `StartedBy` → opens the list (fake opener); with `StartedBy=chrome` or `launcher` → doesn't.
  - Registration: `allowed_origins` contains the built-in id with an empty `ChromeExtensions`; learned ids still added; built-in id not duplicated.
  - Key → id: the id computed from `extension/manifest.json`'s `key` equals `BuiltInExtensionIds[0]`.
  - Native Host `pair`: returns token and port from the settings file; doesn't launch (fake launcher not called) and doesn't create the settings file; no settings file → `failed`; caller origin not allowed → `failed`; the token isn't in anything written besides stdout.
- **Extension**: `pairing.js` outcome mapping with a fake `chrome.runtime` (paired, not found, forbidden, timeout); `ensureApp` order with fakes (unpaired → pair → offline → start; bad-token → pair once; failed pair → no retry for a minute); port taken from replies.
- **Real Chrome** (Chrome for Testing 160, Linux, `.scratch/tray-and-pairing/e2e/run.mjs`, built on `start-on-demand/e2e`): App started once and registered into the test profile; Extension loaded unpacked from a temporary copy in a random folder → `chrome.runtime.id` equals the built-in id; fresh profile, nothing typed → popup shows Paired and the list; App closed and fresh profile → popup pairs, starts the App and shows the list; token changed in the settings file while the App runs → next popup heals it; manifest removed → "Start the App once" text and pasting the token by hand still pairs; a second unpacked extension without our key gets "forbidden" for `pair`; quit endpoint stops the App and Downloads come back Paused; the log file exists and holds no token.
- **On Windows by hand** (checklist in ticket 05, no Windows here): no console window from the `.cmd` launcher, a double-click on the exe, the Build script, or Chrome starting it; Tray Icon appears with the right icon at 100% and 150% scaling; left and right click show the menu; each menu item; double click opens the list; tooltip changes while downloading; Quit warning and Downloads Paused after; Explorer restarted (Task Manager) → icon back; second launch opens the list; first-run balloon once; a missing yt-dlp → message box when started by hand, the reason in the popup when Chrome started it; `app.log` written; `dotnet run` in a terminal shows log lines; Build script stops the App without killing it; Chrome talks to the GUI exe as Native Host (start and pair); fresh Chrome profile pairs with no typing.

## Later (not in this spec)

- **Installer** (point 3). What this spec already gives it: the App registers with Chrome and knows our Extension's id on its first start (the installer can simply start it once, or write the same manifest and registry key itself); no console to hide; `--StartedBy` for a "Start with Windows" entry that shouldn't open anything (`--StartedBy=login`, HKCU `Run` key); the exe's icon for the shortcut; quit endpoint for the uninstaller and for updates.
- **Firefox**: native messaging there uses `allowed_extensions` (a fixed id from `browser_specific_settings.gecko.id` instead of a key), its own registry key / folder (`HKCU\Software\Mozilla\NativeMessagingHosts`), and starts the host with the manifest path and the extension id as arguments (`IsChromeLaunch` must recognise that). The `pair` message and the Extension's `pairing.js` work the same way.
- **Tray on Linux / macOS**: needs a toolkit (StatusNotifierItem / AppIndicator, NSStatusItem). Not needed for me now.
- **Notifications** from the tray (a Download Done or Failed): easy to add on the same icon once wanted.

## Answers from Nicolas (2026-12-12)

1. Open download list from the tray: in the default browser.
2. Quit while Downloads are running: ask first, since quitting stops them.
3. Left click shows the menu (Open download list, Open downloads folder, Open log, Quit), like right click; it's the classic behaviour and leaves room for more items. Double click opens the list.
4. Pairing by hand: Claude's pick, the token with a Copy button on the App's page (Settings).
5. Current Extension gets a new id: Claude's pick, go ahead (needed for automatic pairing); remove it and Load unpacked once, it pairs itself.
6. First-run balloon: yes, with a short message saying where the icon is and what clicking it does.


## What changed while building (2026-12-12)

- **Linux gets a simple tray after all** (Nicolas: "a small thought for Linux, doesn't need to be as cool but I'd like it to work"). `Tray/YadTrayIcon.cs` runs `yad --notification`: a left click opens the download list (yad 0.40, in Ubuntu and Debian, can't show a menu on a left click), a right click shows the same menu as on Windows. Quit is yad's own "quit"; the App then asks with `yad --question` while Downloads run. Without yad, or without a display, the App runs with no icon and the log says how to stop it. Tried for real under Xvfb with a tray (stalonetray): the icon shows, every menu item works, Quit stops the App.
- **Linux scripts**: `Start Download Manager.sh` (starts the App in its own session with `--StartedBy=launcher`, waits, opens the list) and `Stop Download Manager.sh` (the quit endpoint with the token on curl's stdin, then `pkill` after 10 s). The Native Host manifest on Linux goes to `~/.config/google-chrome/NativeMessagingHosts`, as before.
- **Windows file names**: the Win32 code is `Tray/WindowsTrayIcon.cs` (a hidden top-level window, so it gets `TaskbarCreated` when Explorer restarts), behind `Tray/TrayHost.cs`, which picks the Windows icon or yad. `Tray/TrayActions.cs` holds what the menu does (unit-tested on Linux).
- **Quit endpoint**: the stop starts once the 202 is sent, so the caller always gets its answer.
- **Who started the App**: `--StartedBy=chrome|launcher`. A start by hand (Explorer, Start menu) that finds the App running opens its list; a start error shows in a message box unless Chrome started it (`notify-send` on Linux).
- **Extension**: `src/pairing.js` (`autoPair`, `makeEnsureApp`); the popup also pairs when it opens unpaired. A pair that didn't work isn't retried by itself for a minute.
