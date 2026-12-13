# 05: Real Chrome check, and the Windows checklist

Spec: `.scratch/tray-and-pairing/spec.md` (Testing Decisions)

**What to build:** `.scratch/tray-and-pairing/e2e/run.mjs` (from `start-on-demand/e2e`): Chrome for Testing 160 on Linux with the real App, the Extension loaded from a copy in a random folder. Then the Windows checklist below, done by hand by Nicolas (no Windows here), with results appended under Comments.

**Blocked by:** 01, 03, 04 (02 for the tray lines of the checklist)

**Status:** ready-for-agent

Real Chrome (Linux):
- [ ] Loaded id equals the built-in id
- [ ] Fresh profile, nothing typed → popup Paired, list shows
- [ ] App closed + fresh profile → popup pairs, starts the App, shows the list
- [ ] Token changed in the settings file → next popup heals it
- [ ] Native Host manifest removed → "Start the App once" text; pasting the token by hand pairs
- [ ] Another unpacked extension (no key) → `pair` forbidden
- [ ] Quit endpoint stops the App; Downloads come back Paused
- [ ] `app.log` exists, holds no token
- [ ] run.mjs passes twice; start-on-demand and side-panel e2e still pass

Windows, by hand:
- [ ] No console window: `.cmd` launcher, double-click on the exe, Build script, Chrome starting it
- [ ] Tray Icon shows (100% and 150% scaling); left and right click show the menu; each menu item; double click opens the list once and no menu pops up after it
- [ ] While the Quit question is open, clicking the icon opens no second menu or question
- [ ] Chrome starting the App shows no busy (spinning) cursor for seconds
- [ ] Tooltip changes while downloading
- [ ] Quit while downloading asks; Downloads Paused after a restart
- [ ] Explorer restarted from Task Manager → icon back
- [ ] Second launch (double-click the exe again) opens the list
- [ ] First-run balloon once, never again
- [ ] yt-dlp path broken → message box when started by hand; reason in the popup when Chrome starts it
- [ ] `%APPDATA%\DownloadManager\logs\app.log` written; `dotnet run` in a terminal shows log lines
- [ ] Build script stops the App without killing it (no "stopping it" fallback line)
- [ ] Chrome talks to the GUI exe as Native Host (start, pair). Check this first: it's the one change that could stop the Extension starting the App on Windows. If it fails, the fix is a small console exe just for the Native Host.
- [ ] Old Extension removed, Load unpacked again → pairs with no typing
