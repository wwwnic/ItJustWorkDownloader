# 02: Tray Icon

Spec: `.scratch/tray-and-pairing/spec.md` (part 2)

**What to build:** A Windows Tray Icon while the App runs, in plain Win32 (`Tray/TrayIcon.cs`, a hosted service with its own message-loop thread) with the menu logic in testable C# (`Tray/TrayMenu.cs`). Menu on left or right click: Open download list (default, also double click), Open downloads folder, Open log, Quit (asks when Downloads are Downloading). Tooltip with downloading / waiting counts. Icon back after Explorer restarts. First-run balloon. A second launch opens the list.

**Blocked by:** 01

**Status:** done, waiting for review (built 2026-12-12, local commits; Windows parts not run yet, see 05)

- [x] `app.ico` (16-256 px) from the Extension's icon; `<ApplicationIcon>`
- [x] `TrayIcon`: message-only window, `Shell_NotifyIconW` add / modify / delete, `TaskbarCreated` re-add, removed on stop; off with `Tray=off` and off Windows
- [x] `TrayMenu`: items, default item, tooltip text (≤127 chars, counts every 2 s, updated on change), Quit confirmation only while Downloading
- [x] Left and right click show the menu; double click opens the list
- [x] Open download list: `http://127.0.0.1:<port>/` in the default browser; Open downloads folder; Open log
- [x] Quit → `StopApplication()`
- [x] First run by hand: one balloon, `TrayHintShown` saved
- [x] Second launch with no `StartedBy` while another App answers → opens the list, exits 3
- [x] Test host sets `Tray=off`; tests: tooltip texts, Quit rule, actions through fakes, second-launch rule
- [x] GLOSSARY: Tray Icon
