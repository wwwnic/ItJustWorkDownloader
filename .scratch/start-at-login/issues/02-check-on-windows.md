# Check start at login on Windows

Status: ready-for-human

After "Build Download Manager.cmd" on this branch:

1. Open the App's page, Settings: "Start with Windows" is ticked.
2. Task Manager, Startup apps: the App is listed and Enabled (or `reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v ItJustWorkDownloader`).
3. Sign out and in (or restart): the Tray Icon appears; no window, no browser tab, no message. The popup shows the list at once (no "Starting the App…").
4. Untick it, Save: the entry is gone from Startup apps. Sign out and in: the App doesn't start; the popup starts it on demand as before.
5. Tick it again, Save: back in Startup apps.
6. With it on, quit the App, then sign in again and open Chrome right away: still only one App (one Tray Icon, one `DownloadManager.App.exe` in Task Manager, Details).
7. Task Manager, Startup apps: Disable it. Reload the App's page: "Start with Windows" is unticked. Tick it, Save: Task Manager shows it Enabled again (reopen Task Manager to refresh).
