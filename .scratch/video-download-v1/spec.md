# Spec: Video Download Manager v1

Status: ready-for-agent

## Problem Statement

I watch videos in Chrome and sometimes want to keep a copy. Existing tools like Ant Download Manager do this, but they are bloated (torrents, schedulers, browser-wide capture) and Windows-only. I want a small personal tool that spots the video I'm watching, lets me pick a Format, downloads it, and keeps a clean Download List I can pause, resume, retry and delete. I develop in a Linux cloud environment, so it must run on both Windows and Linux.

## Solution

Two parts that talk over localhost:

- An **Extension** (Chrome, Manifest V3) that spots Detected Videos on the current tab, shows them in its popup, asks the App for available Formats, and sends the chosen one to the App.
- An **App** (C#, ASP.NET Core) that runs locally, downloads using yt-dlp + ffmpeg, stores the Download List in SQLite, and serves a React web page for managing Downloads.

The user starts the App by hand. The Extension is paired once with a secret token shown by the App.

## User Stories

### Detecting videos

1. As a user, I want the Extension to spot videos on the page I'm watching, so that I don't have to hunt for media URLs.
2. As a user, I want the Extension icon to show a badge count of Detected Videos on the current tab, so that I know at a glance something is downloadable.
3. As a user, I want the popup to list only Detected Videos from the current tab, so that the list stays short and relevant.
4. As a user, I want each Detected Video to show a readable label (page title, or file name for raw media), so that I can tell them apart.
5. As a user, I want streaming videos (HLS .m3u8) to be detected, so that most modern sites work.
6. As a user, I want direct files (.mp4, .webm) to be detected, so that simple sites work.
7. As a user, I want YouTube-style sites to work from the page URL alone, so that I don't depend on sniffing.
8. As a user, I want the Detected Videos of a tab to reset when I navigate to a new page, so that stale entries don't pile up.
9. As a user, I want the same media detected twice on one page to appear once, so that the popup has no duplicates.

### Picking a Format

10. As a user, I want to click a Detected Video and see a list of Formats, so that I choose the quality.
11. As a user, I want the best Format preselected, so that one more click starts the Download.
12. As a user, I want an "audio only" Format option, so that I can keep just the sound.
13. As a user, I want a spinner while Formats load, so that I know the App is working.
14. As a user, I want a clear message when no Formats can be found, so that I know the video is not supported.
15. As a user, I want the App to try the page URL first and fall back to the raw media URL, so that the most videos succeed.

### Starting a Download

16. As a user, I want confirming a Format to create a Download in the App, so that it starts fetching.
17. As a user, I want a warning when the same video is already in the Download List, so that I don't download it twice by mistake.
18. As a user, I want to continue anyway after that warning, so that I can deliberately re-download.
19. As a user, I want the popup to confirm the Download was accepted, so that I can close it with confidence.
20. As a user, I want a Download to become Waiting when 3 are already Downloading, so that my connection isn't overloaded.
21. As a user, I want Waiting Downloads to start automatically in the order they were added, so that I don't babysit the list.

### Managing the Download List

22. As a user, I want a web page listing every Download, so that I see past and present activity in one place.
23. As a user, I want each Download to show title, Format, state, progress percent, speed and size, so that I know where it stands.
24. As a user, I want progress to update live while I watch the page, so that I don't have to refresh.
25. As a user, I want to pause a Downloading Download, so that I can free bandwidth.
26. As a user, I want to resume a Paused Download from where it stopped, so that I don't lose progress.
27. As a user, I want to retry a Failed Download, so that temporary errors don't force me to start over.
28. As a user, I want to see why a Download Failed, so that I can decide whether retrying makes sense.
29. As a user, I want to delete a Download from the list, so that the list stays tidy.
30. As a user, I want the file kept on disk by default when I delete, so that I never lose a video by accident.
31. As a user, I want an "also delete file" checkbox when deleting, so that I can clean disk space on purpose.
32. As a user, I want to open the folder containing a Done Download, so that I can find the file quickly.
33. As a user, I want newest Downloads at the top, so that recent activity is visible first.

### Files

34. As a user, I want all files saved in one configurable folder, so that I always know where they are.
35. As a user, I want files named after the video title, so that they're recognisable.
36. As a user, I want unsafe filename characters replaced, so that saving works on Windows and Linux.
37. As a user, I want a name clash to get a numeric suffix instead of overwriting, so that existing files are safe.

### App lifetime and reliability

38. As a user, I want to start the App by hand, so that it only runs when I want.
39. As a user, I want the Extension badge to show "offline" when the App isn't running, so that I know why nothing happens.
40. As a user, I want the Download List to survive App restarts, so that history isn't lost.
41. As a user, I want Downloads that were Downloading or Waiting when the App closed to come back as Paused, so that nothing uses bandwidth without my say.
42. As a user, I want a clear startup error if yt-dlp or ffmpeg is missing, so that I know what to install.
43. As a user, I want to set custom paths to yt-dlp and ffmpeg, so that non-PATH installs work.

### Pairing and security

44. As a user, I want the App to show a secret token on first run, so that I can pair the Extension.
45. As a user, I want to paste the token once in the Extension settings, so that pairing takes seconds.
46. As a user, I want the App to reject requests without the right token, so that random websites can't trigger downloads.
47. As a user, I want the App to listen only on my own machine, so that nobody on the network can use it.
48. As a user, I want the Extension to tell me when the token is wrong, so that I can fix pairing.

### Cross-platform

49. As a developer, I want the App to run on Linux and Windows from the same code, so that I can develop in my Linux cloud environment.
50. As a developer, I want the App testable without a browser or internet, so that tests run fast in the cloud.

## Implementation Decisions

### Repo layout

Single repo with three parts: the App (C#), the web page (React), and the Extension (Chrome, Manifest V3). The App serves the built React page as static files.

### App modules

- **Engine**: the only module that knows yt-dlp exists. Two operations: list Formats for a URL (returns title + Formats), and run a Download for a URL + Format into a target path, reporting progress and supporting cancel. Runs yt-dlp as a child process and parses its output. yt-dlp path and ffmpeg path come from Settings. Deep module: callers never see command-line flags.
- **Download Scheduler**: owns the Download state machine and the max-3-at-once rule. Starts Waiting Downloads in insertion order when a slot frees. Pause = cancel the Engine run, keep partial files; resume = run again with yt-dlp's continue behaviour.
- **Download Store**: persists the Download List in SQLite. One table of Downloads; schema is the Download fields below.
- **HTTP API**: the single entry point for both the Extension and the web page.
- **Settings**: download folder, port, token, yt-dlp path, ffmpeg path. Stored in a local config file; token generated on first run.
- **Startup checks**: verify yt-dlp and ffmpeg are reachable; fail with a clear message if not. On startup, move every Downloading or Waiting Download to Paused.

### Download fields

Id, page URL, media URL (optional), title, chosen Format id + label, state, progress percent, bytes downloaded, total bytes (if known), speed, file path, error message (Failed only), created time.

### Download state machine

States: Waiting, Downloading, Paused, Done, Failed. Delete removes the Download entirely; it is not a state.

- new → Waiting (or Downloading if a slot is free)
- Waiting → Downloading (slot frees)
- Downloading → Done | Failed | Paused (user)
- Waiting → Paused (user)
- Paused → Waiting (user resume)
- Failed → Waiting (user retry)
- App startup: Downloading, Waiting → Paused

### HTTP API contract

- Binds to 127.0.0.1 only.
- Every request must carry the token in a request header; missing or wrong → 401.
- CORS allows the Extension origin and the App's own page.
- Health: returns OK when the App is running and the token is valid. Used by the Extension for the offline badge and pairing check.
- List Formats: input page URL + optional media URL. Tries page URL, falls back to media URL. Returns title + Formats (id, label, approximate size if known), with best first and an audio-only entry. Returns a "not supported" error if neither URL yields Formats.
- Create Download: input page URL, optional media URL, Format id, title, and a "force" flag. If the same video (same page URL, or same media URL when no page URL) already exists in the Download List and force is not set → 409 with the existing Download. Otherwise creates the Download and returns it.
- List Downloads: returns the full Download List, newest first.
- Pause, Resume, Retry: one action each on a Download id. Invalid transition → 409.
- Delete: on a Download id, with an "also delete file" flag (default off). Deleting a Downloading Download cancels it first.
- Open folder: opens the OS file manager at the Download's file (Windows Explorer / Linux xdg-open).
- Live progress: the web page polls List Downloads about once a second. (Simplest option for v1; push updates can replace it later.)

### Files

One download folder. Filename = sanitised title + extension chosen by yt-dlp. Characters invalid on Windows or Linux are replaced. Clash → append " (1)", " (2)", etc.

### Extension

- **Background worker**: watches network requests per tab for media responses (.mp4, .webm, .m3u8, and video content types) and records Detected Videos per tab. Also records the tab's page URL as a Detected Video candidate so YouTube-style sites work without sniffing. Clears a tab's list on navigation. Dedupes by URL. Updates the badge count. Periodically checks App health to show "offline".
- **Popup**: lists the current tab's Detected Videos. Click → calls List Formats → shows Formats with best preselected → confirm → Create Download. Handles the 409 duplicate warning with a "download anyway" button (resends with force).
- **Settings page**: token field (and App port). Shows pairing status.

### Web page (React)

Single page: the Download List with per-row actions (pause, resume, retry, delete with "also delete file" checkbox, open folder) and live progress via polling.

## Testing Decisions

- Good tests check external behaviour only: what goes in through the HTTP API and what comes out (responses, Download states, files on disk). No tests of private classes or internal calls.
- **Seam A: HTTP API.** The main test entry point. Tests run the App in-process and call the API exactly like the Extension or web page would. Example: create a Download → it appears Waiting/Downloading → eventually Done with the file present.
- **Seam B: the yt-dlp executable.** Tests point the yt-dlp path in Settings at a small fake executable (a tiny cross-platform C# console program in the test suite) that prints scripted output: a Formats list, progress lines, success, failure, or hangs until killed. This keeps the Engine's real process handling and output parsing under test while needing no internet.
- Covered through these seams: Format listing + fallback, duplicate 409 + force, max-3 rule and Waiting order, pause/resume/retry transitions, invalid transitions → 409, delete with and without file, filename sanitising and clash suffix, startup Downloading/Waiting → Paused, missing token → 401, missing yt-dlp → clear startup error.
- Not tested automatically in v1: Extension detection and popup, React page. Checked manually in Chrome.
- Prior art: none yet (empty repo). Use the standard ASP.NET Core in-process test host with xUnit.

## Out of Scope

- Torrents.
- DRM-protected content (Netflix, Disney+, etc.).
- Scheduler, speed limits, auto-start with the OS.
- Browser-wide capture of all file downloads.
- Firefox (Chrome, Edge, Brave work via the same Extension).
- App auto-downloading or updating yt-dlp / ffmpeg.
- Native desktop window (Photino.NET wrapper is a possible later step).
- Multiple users, remote access, installer polish.
- Automated tests for the Extension and React page.

## Further Notes

- Resuming HLS downloads after pause relies on yt-dlp's continue behaviour; partial HLS resume may restart some fragments. To verify early.
- Photino.NET support on Linux is believed to work but should be verified before committing to the desktop window later.
- Live progress via polling is a v1 simplification; revisit if it feels laggy.
