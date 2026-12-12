# Spec: File Downloads (Chrome downloads taken over, Segments)

Status: ready-for-agent

## Problem Statement

The App only fetches videos the Extension spots, through yt-dlp. Every other download (an installer, an archive, a PDF, a disk image) still goes through Chrome's own downloader: one connection, slow on servers that cap speed per connection, no list beside the videos, and a dropped connection often means starting over. I use Ant Download Manager for this today. I want the same thing in my own tool: when I download something in Chrome, the App takes it over, puts it in the Download List with my videos, and fetches it over several connections at once, resuming where it stopped after a pause, an error or an App restart.

## Solution

- The **Extension** takes over the downloads Chrome starts: it cancels Chrome's download and hands the App everything needed to fetch the same file as Chrome would (final URL, page it came from, the site's cookies, Chrome's user agent, suggested file name, size). This is a **Captured Download**. If the App is not running, the Extension leaves the download to Chrome. If the App can't fetch the file, the Extension starts it again in Chrome, so a download is never lost. A switch in the popup turns capture on or off.
- The **App** gets a second kind of Download, the **File Download**, fetched over plain HTTP by a new engine. When the server accepts byte-range requests, the file is split into up to 8 **Segments**, each fetched over its own connection and written straight to its place in one partial file. Progress of each Segment is kept next to the partial file, so pausing, a network error or restarting the App continues each Segment where it stopped. When the server doesn't accept ranges, the File Download uses one connection.
- File Downloads live in the same Download List as video Downloads, with the same states, actions, max-3-at-once rule and web page.

## User Stories

### Capturing Chrome downloads

1. As a user, I want a file I download in Chrome to be taken over by the App automatically, so that I don't have to copy links by hand.
2. As a user, I want Chrome's own download to disappear once the App has it, so that the file isn't downloaded twice.
3. As a user, I want the App to fetch the file with the same cookies Chrome has for the site, so that downloads from sites where I'm signed in work.
4. As a user, I want the App to send the page the download came from and Chrome's user agent, so that sites checking them still serve the file.
5. As a user, I want the App to use the file's final URL after redirects, so that short links and mirrors work.
6. As a user, I want the file named as Chrome would name it (the site's suggested name, else the URL's last part), so that I recognise it.
7. As a user, I want a short notification saying the App took the download, so that I know where it went.
8. As a user, I want clicking that notification to open the Download List page, so that I can watch it.
9. As a user, I want downloads Chrome can't hand over (blob:, data:, file:, form posts) left to Chrome, so that they still work.
10. As a user, I want downloads from incognito windows left to Chrome, so that incognito cookies never reach the App.
11. As a user, I want Chrome to keep a download when the App isn't running, so that nothing is lost while it's closed.
12. As a user, I want Chrome to start the download again when the App refuses it or can't reach the file, so that nothing is lost when capture fails.
13. As a user, I want a download that Chrome restarted this way not to be captured a second time, so that it doesn't loop.
14. As a user, I want a switch in the popup to turn capture on or off, so that I can let Chrome handle downloads for a while.
15. As a user, I want capture on by default once the Extension is paired, so that it works without setup.
16. As a user, I want the switch's position remembered across browser restarts, so that I set it once.
17. As a user, I want Detected Videos to keep working exactly as before, so that the video flow isn't affected.

### Fetching faster with Segments

18. As a user, I want a File Download split into several Segments fetched at once when the server allows it, so that it downloads faster.
19. As a user, I want up to 8 connections per File Download, so that it's fast without hammering the server.
20. As a user, I want small files split into fewer Segments (each at least 1 MiB), so that tiny files don't open needless connections.
21. As a user, I want a File Download to use one connection when the server doesn't accept ranges, so that those servers still work.
22. As a user, I want a File Download of unknown size to work over one connection, so that streamed responses still save.
23. As a user, I want progress, speed and size shown for File Downloads like for videos, so that I know where they stand.
24. As a user, I want a Segment that hits a network error to be retried a few times on its own, so that a short drop doesn't fail the whole File Download.
25. As a user, I want a File Download to fail with a readable reason when the server keeps refusing (403, 404, server error, network down), so that I know whether retrying makes sense.
26. As a user, I want the final file to appear under its real name only when complete, so that I never open a half-written file by mistake.

### Resuming

27. As a user, I want pausing a File Download to keep every Segment's progress, so that resuming loses nothing.
28. As a user, I want resuming to continue each Segment from where it stopped, so that I don't download bytes twice.
29. As a user, I want retrying a Failed File Download to continue from its Segments too, so that an error late in a big file doesn't cost the whole file.
30. As a user, I want File Downloads to resume after an App restart, so that closing the App doesn't lose progress.
31. As a user, I want the App to start over when the file changed on the server since the partial download, so that I never get a file stitched from two versions.
32. As a user, I want a File Download without range support to start over when resumed, so that its file is always whole.

### The Download List

33. As a user, I want File Downloads and video Downloads in the same Download List, so that everything is in one place.
34. As a user, I want to tell a File Download from a video at a glance, so that the list stays readable.
35. As a user, I want File Downloads to count in the max-3-at-once rule, so that my connection isn't overloaded.
36. As a user, I want pause, resume, retry, delete and open folder to work on File Downloads like on videos, so that I learn one set of actions.
37. As a user, I want "also delete file" to remove a File Download's partial file and its Segment progress too, so that no leftovers stay on disk.
38. As a user, I want File Downloads saved in the same download folder, with the same name sanitising and clash suffix, so that files are where I expect.
39. As a user, I want the cookies the App keeps for a File Download to be forgotten once it is Done or deleted, so that they don't stay around longer than needed.

### Cross-platform and testing

40. As a developer, I want File Downloads to run on Linux and Windows from the same code, so that I can develop in my Linux cloud environment.
41. As a developer, I want File Downloads testable against a local test server (with and without ranges) with no internet, so that tests run fast in the cloud.

## Implementation Decisions

### App modules

- **File Engine** (new): the only module that speaks HTTP to file servers. Two operations, shaped like the Engine's:
  - **Probe**: for a request (URL, referrer, cookies, user agent), one GET asking for the first byte only. Returns whether ranges work (206 with a total size), the total size if known, the validators (ETag, Last-Modified) and the file name from Content-Disposition if any. Throws a user-readable error on a non-success status, a network error or a timeout (about 15 s).
  - **Run**: fetch a File Download into a partial file next to the target, reporting progress, supporting cancel, and returning the final file. With ranges: plan Segments, preallocate the partial file, run one connection per Segment, each writing at its own offset. Without ranges or size: one connection, from the start.
  - Segment plan: count = min(8, ceil(size / 1 MiB)), equal Segments. Each Segment retries network errors and 5xx up to 3 times with growing waits before the File Download fails. A response that is not the asked range fails the File Download with a clear message.
  - Segment progress is kept in a small control file beside the partial file (URL, total size, validators, each Segment's start, end and bytes done), written about once a second and when a run stops. On a new run, the File Engine probes again: same size and validators → continue each Segment; different, or no control file → start over. The partial file and control file are the File Engine's own business; callers see only progress and the final file.
  - On success the partial file is renamed to the final name and the control file deleted.
- **Engine** (yt-dlp): unchanged.
- **Download Scheduler**: unchanged rules (states, max 3, Waiting order, pause = cancel the run keeping partials, App startup → Paused). It picks the engine by the Download's kind. Pause, resume, retry and delete need no File Download specific logic beyond that.
- **Download Store**: adds a kind column (video or file, existing rows video) and the request details a File Download needs to run again (referrer, cookies, user agent), added by ALTER TABLE like waiting_order. Cookies are cleared when the Download becomes Done or is deleted.
- **File names**: a File Download's stem comes from the file name (Content-Disposition from the Probe, else the Extension's suggested name, else the URL's last path part), sanitised with the same rules; the extension is kept from that name. Clash suffix as today. The partial file and control file are "stem.ext.part" and "stem.ext.part.ctrl", and delete's file listing includes them.

### Download fields

Adds: kind (video or file), and for File Downloads the referrer, cookies and user agent. The media URL holds the file's URL; the page URL holds the page it came from. Format id is "file" and Format label shows the number of Segments when known ("8 connections") or "1 connection".

### Download state machine

Unchanged. A File Download follows the same states and transitions as a video Download.

### HTTP API contract

- **Create File Download** (new): input URL, page URL (optional), referrer, cookies, user agent, suggested file name, size if Chrome knew it. The App probes before answering:
  - probe works → 201 with the new File Download (Waiting or Downloading).
  - probe fails → 422 `{error: "unreachable", message}`, nothing created. The Extension then gives the download back to Chrome.
  - missing URL or not http/https → 400.
  - No duplicate check: downloading the same file twice is allowed, as in Chrome.
- List Downloads, Pause, Resume, Retry, Delete, Open folder: unchanged, and work for both kinds. Each Download carries its kind.
- Token, CORS, 127.0.0.1 binding: unchanged.

### Extension

- New permissions: downloads, cookies, notifications.
- **Capture module** (new, pure functions, tested with node --test like detection and tabs): decides whether a Chrome download item is captured (capture on, App paired and online, http/https URL, not incognito, not started by this Extension, not a form post when Chrome says so) and builds the Create File Download body from the item, the cookies and the user agent.
- **Background worker**: on Chrome's "determining filename" event (the response headers, final URL and suggested name are known then), if the Capture module says so: cancel and erase Chrome's download, read the cookies for the final URL, call Create File Download. 201 → notification "Taken over by the App: name" (click opens the App's page). 422, network error or timeout → start the same URL again with Chrome's download API and remember it so it isn't captured again. App offline or unpaired → do nothing; Chrome keeps the download.
- **Popup**: a "Take over Chrome downloads" switch, stored in extension storage, on by default.

### Web page (React)

Same Download List. File Downloads show a file icon (videos a video icon) and their Format label ("8 connections"). Same row actions.

## Testing Decisions

- Good tests check external behaviour only: what goes in through the HTTP API (or a module's exported functions) and what comes out (responses, Download states, files on disk, requests the test server saw). No tests of private classes, the control file's layout or internal calls.
- **Seam A: HTTP API** (existing). Tests run the App in-process and call the API like the Extension or web page would.
- **Seam C: a local file server** (new, beside the fake yt-dlp of Seam B). Tests start a small in-process HTTP server that serves generated files and is scripted per test: with or without range support, with ETag / Last-Modified, slowed down, failing a request now and then, changing the file between runs, answering 403 / 404 / 500, cookie or referrer required. It also records the requests it saw (ranges asked, headers, how many at once). The File Engine's real networking, Segment writing and resume are under test, with no internet.
- Covered through Seams A + C: probe answers (201 / 422 / 400); segmented fetch gives a byte-identical file and opens the expected number of connections at once; small file → fewer Segments; no range support → one connection, whole file; unknown size → one connection; cookies, referrer and user agent sent on every request; pause then resume continues each Segment (no byte range asked twice beyond the in-flight one); App restart then resume continues; file changed on the server → starts over and ends byte-identical to the new file; a failing Segment is retried and the file still completes; persistent 403/404/500 → Failed with a readable reason, retry continues; delete with file removes the final, partial and control files; cookies cleared once Done; max-3 rule with mixed kinds; kind shown in List Downloads; existing video tests still pass.
- **Extension Capture module**: node --test on its exported functions (which items are captured, the body built), like the existing detection, tabs, picker and health tests.
- Checked by hand (scripted in the cloud with Chrome for Testing, not in the repo): real Chrome captures a download from a local test page and the App completes it; offline App → Chrome keeps it; App refusal → Chrome restarts it, not captured twice; switch off → Chrome keeps it; notification click opens the page; Detected Videos still work.
- Prior art: the existing xUnit in-process App tests (Support/AppFactory) and the fake yt-dlp program; extension tests under node --test.

## Out of Scope

- Rules on what to capture (file types, minimum size, excluded sites, a key to skip capture), a configurable number of connections, categories or per-type folders. Possible next step.
- Dynamic re-splitting (a finished connection taking over half of the slowest Segment), speed limits, scheduling.
- Asking where to save each file, or a rename dialog.
- Duplicate warning for File Downloads.
- Downloads that need a form post body or other request headers than cookies, referrer and user agent.
- FTP, torrents, magnet links.
- Firefox, Windows-specific testing (Linux cloud only; Windows checked by hand by the user).
- Re-checking a Done file against a checksum.

## Further Notes

- Glossary: Download now covers a video or a file; new terms File Download, Captured Download, Segment (see GLOSSARY.md).
- v1's spec listed "Browser-wide capture of all file downloads" as out of scope; this spec reverses that on purpose.
- Some servers refuse many connections from one client or behave oddly with ranges; if that shows up, a lower default or the configurable count from the next step is the fix.
- Chrome erases its own entry for a captured download, so Chrome's download bar stays clean; the notification is the user's sign the App has it.
