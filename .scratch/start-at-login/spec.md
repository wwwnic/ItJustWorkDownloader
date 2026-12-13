# Spec: the App starts at login

Status: ready-for-agent

## Problem Statement

Chrome starts the App when the Extension needs it (start on demand), but that first start takes a second or two: the popup says "Starting the App…" and a Chrome download waits. I'd like the App to be already running when I use Chrome, because it started with Windows. Some people won't want a program starting with Windows, so it's a setting, on by default.

## Solution

**Start at login**: the App registers itself to start when I log in, quietly (Tray Icon only: no window, no browser, no message). A checkbox in Settings on the App's page ("Start with Windows"; "Start when I log in" on Linux) turns it off or on again, at once.

- Windows: a value in `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` (per user, no admin), the usual place; Task Manager's Startup apps lists it.
- Linux: an XDG autostart file, `~/.config/autostart/ItJustWorkDownloader.desktop` (`$XDG_CONFIG_HOME` honoured). Works in GNOME, KDE, Xfce, Cinnamon and others that follow the XDG autostart spec.
- macOS: not supported (the checkbox shows why).

## User Stories

1. As a user, I want the App running when I open Chrome after logging in, so that the popup and my downloads never wait for it to start.
2. As a user, I want it on without doing anything after pulling and starting the App once, so that it just works.
3. As a user, I want to turn it off in Settings, so that the App starts only when Chrome needs it.
4. As a user, I want the start at login to show nothing (no window, no browser, no message box), so that logging in stays quiet.
5. As a user, I want only one App, even when Chrome starts it at the same moment as the login start, so that nothing is paused or lost.
6. As a user, I want the entry to follow the App if I move or rebuild it, so that it never points at an old copy.

## Implementation Decisions

### App

- Setting `StartAtLogin` (settings file), **true by default**, also for an existing settings file without it.
- `LoginStart` (hosted service, `Startup/LoginStart.cs`), on every normal start: setting on → write the entry when it's missing or different (exe path or arguments changed); setting off → remove it if there. Failures logged, never fatal. Same pattern as `ChromeRegistration`.
- The entry runs the App's own exe (`AppLauncher.OwnExe()`) with `--StartedBy=login`. No exe (run as `dotnet x.dll`) → nothing written, the checkbox says why.
- Linux file: `Type=Application`, `Exec=` the quoted exe + `--StartedBy=login`, `Path=` the App's working folder (`AppLauncher.WorkingFolder`), `Terminal=false`, `X-GNOME-Autostart-enabled=true`.
- Windows value name `ItJustWorkDownloader`, data `"<exe>" --StartedBy=login`. The Run key can't set a working folder, so an App started with `--StartedBy=login` changes to its working folder itself before anything else (it's where a built-from-source App finds its web page).
- `PUT /api/settings` takes `startAtLogin`: the entry is written or removed first; if that fails → 500 `login_start_failed` and nothing is saved. Turning it on from Settings on Windows also clears Task Manager's "Disabled" mark for it (`...\Explorer\StartupApproved\Run`), since the person just asked for it on. Only turning it on when it was off (in the App, or in Task Manager) does that; a normal start or saving other settings doesn't touch the mark (Task Manager's choice stays; the page sends `startAtLogin` only when the checkbox changed). Linux likewise: a file the desktop turned off (`Hidden=true`, `X-GNOME-Autostart-enabled=false`) is left as it is at start.
- `GET /api/settings` adds `startAtLogin` (what really happens at login: false when Task Manager or the desktop turned it off, so the checkbox shows unticked and ticking it turns it on again), `startAtLoginAvailable` and `startAtLoginNote` (why it isn't available, else null) and `platform` (`windows` / `linux` / `other`, for the label).
- `StartedBy.Login = "login"`:
  - no message box or notification on a start error (logged, and in `start-error.txt`, which Chrome shows in the popup if the Extension later can't start it);
  - a second App (one already runs, e.g. Chrome started it first) exits with code 3 and opens nothing;
  - no first-run Tray hint at login (it waits for a start by a person).
- One App at a time is the existing `app.lock`: Chrome's start and the login start can race, the loser exits (code 3) before touching anything.
- Configuration for tests: `LoginStart=off` does nothing (the in-process test host, real-App tests, e2e scripts); `LoginStartDir=<folder>` writes the XDG file in that folder on any OS; `LoginStartExe` names the exe.

### Web page

- Settings: a checkbox under the connection settings, saved with the Save button like the rest. Disabled with the note when not available.

### Not changed

The Extension, start on demand, the launchers.

## Testing Decisions

- App (in-process, `LoginStartDir`): on by default → file written with the exe, `--StartedBy=login` and `Path=`; setting off at start → file removed; PUT off/on removes/writes it and saves the setting; PUT with a failure (folder can't be written) → 500 and setting unchanged; no exe → not available with a note, PUT still saves; old settings file without the field → on; exe path with spaces and `$` quoted for Exec; `StartedBy` rules for login (no box, no list on second launch, no hint).
- Web: unit test for the label / disabled state where it's plain logic.
- Real App on Linux: built exe with `LoginStartDir`, then run the written `Exec` line the way a session would (`gio launch` or by parsing it): the App starts in its working folder, answers, opens nothing; a second start while running exits 3.
- Not testable here: the Windows Run key, Task Manager, an actual Windows login. Checklist in ticket 02.
