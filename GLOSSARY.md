# Download Manager

A small personal tool that spots videos playing in the browser and downloads them, takes over the files Chrome downloads, and keeps track of every download.

## Language

**Extension**:
The browser add-on that watches pages and spots videos.
_Avoid_: Plugin, watchdog, sniffer

**App**:
The desktop program that performs and tracks downloads.
_Avoid_: Client, server, manager

**Native Host**:
The App's own exe when Chrome starts it for the Extension (Chrome native messaging): it starts the App in the background if it isn't running, answers and exits. The App registers it with Chrome every time it starts.
_Avoid_: Helper, launcher, bridge

**Start at login**:
The App starting by itself, quietly, when the person logs in (Windows Run key, Linux XDG autostart). A setting, on by default; the App keeps the entry pointing at its own exe every time it starts.
_Avoid_: Autostart, startup

**Tray Icon**:
The App's icon in the notification area (Windows) or yad's icon (Linux). Its menu opens the download list, the downloads folder or the log, and quits the App (asking first while Downloads run).
_Avoid_: Systray, taskbar icon, status icon

**Pairing**:
Giving the Extension the App's token and port. The Extension pairs itself through the Native Host (our fixed Extension id is always allowed); pasting the token from the App's page (Settings) is the way by hand.
_Avoid_: Linking, connecting, login

**Detected Video**:
A video the Extension has spotted on a page, not yet sent to the App.
_Avoid_: Capture, find, media

**Download**:
One video or file the App has been asked to fetch, with its current state.
_Avoid_: Job, task, item

**File Download**:
A Download of a plain file fetched over HTTP by the App (not through yt-dlp), usually a Captured Download.
_Avoid_: Direct download, transfer

**Captured Download**:
A download Chrome started that the Extension took over and handed to the App.
_Avoid_: Intercept, hijack, grab

**Segment**:
One small byte range of a plain file (1 to 8 MiB), fetched over one connection and resumed on its own. The connections take them in order from the Play Position.
_Avoid_: Thread, chunk, piece, part

**Fragment**:
One piece of an HLS or DASH stream as its playlist lists it (yt-dlp's word), saved as its own file until the video is assembled.
_Avoid_: Chunk, segment (that's a byte range), part

**Track**:
One stream a video is fetched as: the whole video, or its video and its audio separately.
_Avoid_: Stream, rendition, part

**Connections**:
How many Segments or Fragments of one Download are fetched at the same time. Set for files and for streams on the web page, and per Download.
_Avoid_: Threads, workers

**Play Position**:
Where a player last read a Download's Track; the connections fetch from there onward, then fill what's missing before it.
_Avoid_: Play head, cursor

**Playback Link**:
The App's local address (127.0.0.1) where a player such as VLC reads a Download, also while it downloads.
_Avoid_: Stream URL, play URL

**Format**:
One quality option for a video (resolution, or audio only), chosen before a Download starts.
_Avoid_: Quality, stream, variant

**Prepared Formats**:
The Formats of a Detected Video that the Extension asked the App for in the background, kept so the popup shows them at once.
_Avoid_: Cache, prefetch, preload

**Quick Formats**:
Formats the App lists itself from a plain file or an HLS playlist, without starting yt-dlp.
_Avoid_: Fast path, native formats

**Site Verdict**:
What the App remembers about a site: whether yt-dlp has a real extractor for its pages (page) or not (media), so it knows whether to try the page.
_Avoid_: Site cache, support flag

**Already downloaded check**:
Before adding any Download, the App looks in the Download List for one asked for at the same address that you still have: not finished yet, or Done with its file still on disk. Deleting the row (or the file) forgets it. There is no separate history. For videos with a different address, the App can also suggest a possible match from the duration, size, page, title and resolution already available. You can always choose **Download anyway**.
_Avoid_: Download History, log, archive, cache

### Download states

**Waiting**:
A Download not started yet because the App is busy with others.
_Avoid_: Queued, pending

**Downloading**:
A Download currently being fetched.
_Avoid_: Running, active

**Paused**:
A Download stopped by the user, resumable later.
_Avoid_: Stopped, suspended

**Done**:
A Download whose file is complete on disk.
_Avoid_: Finished, completed

**Failed**:
A Download that stopped because of an error, retryable.
_Avoid_: Error, broken

**Download List**:
Every Download the App knows about, past and present.
_Avoid_: Queue, history

**Collection**:
A named group of Downloads chosen by the user. A Download can belong to several Collections. Opening one filters the Download List and leaves files in place.
_Avoid_: Folder, playlist

**Folder**:
A group of Collections in the sidebar. Opening a Folder shows each Download in its Collections once. Deleting the Folder returns its Collections to the top level and leaves files in place.

**Uncategorized**:
The view of Downloads that belong to no Collection.

**Search**:
Words typed above the Download List. A Download matches when its title, file name or site contains every word, ignoring case and accents ("great show s01" finds a whole season). Enter keeps the typed words as a **Search tag** (a round tag with an x); every tag must match.
_Avoid_: Filter (the State and Date choices next to it are the quick filters), pill, chip (the State buttons are chips)

**Running block**:
The Downloading and Waiting Downloads, always shown on top of the Download List and never paged. When one stops (Paused, Done, Failed) it moves to its place in the list.
_Avoid_: Queue, active list

**Selection**:
The Downloads ticked in the Download List, or "all results" of the current Search and filters (minus the ones unticked), for Pause, Resume, Retry, Open folder or Delete in one go.
_Avoid_: Batch, multi-select

**Side Panel**:
Chrome's panel beside the page, where the Extension shows the App's web page (the Download List). "Open download list" opens it; the full page in a tab is one click away.
_Avoid_: Drawer, sidebar (Firefox's name for the same thing)
