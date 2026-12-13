# 01: No console window, a log file instead

Spec: `.scratch/tray-and-pairing/spec.md` (part 1)

**What to build:** On Windows the App's exe is a GUI program (`WinExe`), so no console opens whoever starts it. What it printed goes to `logs/app.log` next to the settings file (all OSes). `--StartedBy=chrome|launcher` tells the App who started it; a start error shows in a message box when I started it myself. `POST /api/app/quit` stops it cleanly. The two `.cmd` files and `AppLauncher` follow.

**Blocked by:** none

**Status:** ready-for-agent

- [ ] `<OutputType>WinExe</OutputType>`; Linux build unchanged
- [ ] `FileLogger` provider: `logs/app.log`, 1 MB then `app.1.log`, never throws; console logger kept
- [ ] Token no longer printed or logged; first run logs "Pairing token created" and the settings file path
- [ ] `AttachConsole(ATTACH_PARENT_PROCESS)` on Windows before any Console use, not in Native Host mode
- [ ] `StartedBy` from configuration; `AppLauncher` passes `--StartedBy=chrome`, drops `CREATE_NEW_CONSOLE` and the minimized window, keeps the job breakaway and its retry
- [ ] Start error: `start-error.txt` and log as today; message box on Windows when not started by Chrome
- [ ] `POST /api/app/quit` (token) → 202, `StopApplication()`
- [ ] `Start Download Manager.cmd`: `--StartedBy=launcher`, shows `start-error.txt` / points at the log when it didn't start
- [ ] `Build Download Manager.cmd`: stops through the quit endpoint (token from settings), waits 10 s, today's kill as fallback; starts with `--StartedBy=launcher`
- [ ] Tests: logger roll-over and failure, no token in the log, quit endpoint 401/202
