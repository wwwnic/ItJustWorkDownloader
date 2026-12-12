# Download Manager

A small personal tool that spots videos playing in the browser and downloads them, takes over the files Chrome downloads, and keeps track of every download.

## Language

**Extension**:
The browser add-on that watches pages and spots videos.
_Avoid_: Plugin, watchdog, sniffer

**App**:
The desktop program that performs and tracks downloads.
_Avoid_: Client, server, manager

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
One byte range of a File Download, fetched over its own connection and resumed on its own.
_Avoid_: Thread, chunk, piece, part

**Format**:
One quality option for a video (resolution, or audio only), chosen before a Download starts.
_Avoid_: Quality, stream, variant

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
