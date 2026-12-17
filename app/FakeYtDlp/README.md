# Fake yt-dlp (test Seam B)

Tiny console app standing in for yt-dlp in tests. The Engine runs it exactly like real yt-dlp.
Tests set the App's `YtDlpPath` setting to its apphost: `FakeYtDlp.exe` (Windows) / `FakeYtDlp` (Linux),
copied into the test bin by the project reference (`YtDlpFake.ExecutablePath` resolves it).

## Picking behaviour (never edit the code per test)

- Env var `FAKE_YTDLP_SCENARIOS` = scenario directory. Set once per test run by `YtDlpFake` (constant value).
- Scenario file per URL: `<dir>/<key(url)>.json`, key = first 32 hex of SHA-256(url). Model: `FakeScenario.cs`.
- Tests: `YtDlpFake.Register(url, new FakeScenario { ... })`, use `YtDlpFake.UniqueUrl()` per test (parallel-safe).
- Every call appends its argv (JSON array) to `<dir>/<key(url)>.calls.jsonl` → `YtDlpFake.Calls(url)`.
- No scenario for a URL → `ERROR: Unsupported URL: <url>` on stderr, exit 1.

Add new behaviour as new **data** fields on `FakeScenario` / `FakeDownload`.

## Flags the Engine uses (and the fake understands)

Version (startup check):

    yt-dlp --version                      → one line, exit 0

List Formats (`YtDlpEngine.FormatsArgs`):

    yt-dlp -J --no-playlist [--use-extractors default,-generic] -- <url>

`--use-extractors default,-generic` (the App's first look at a page, see `FormatsEndpoint`): a scenario with
`GenericOnly` (or none at all) fails with `ERROR: No suitable extractor found for URL <url>`, unless
`HasExtractor` says a real extractor matches (it then fails with `InfoFailure`, like a private video). `InfoDelayMs`
makes the listing slow.

stdout = one JSON object (yt-dlp info dict: `title`, `formats[]` with `format_id`, `ext`, `vcodec`,
`acodec`, `height`, `filesize`, `filesize_approx`, `format_note`...). The fake prints `FakeScenario.Info`
verbatim. `Info` null → `InfoFailure` (stderr + exit code).

Resolve a Format's streams (`YtDlpEngine.ResolveArgs`, before each Download):

    yt-dlp -J --no-playlist -f <format_id> [header args] -- <url>

Set `ResolveWarning` to simulate a warning during a lookup. Set `AfterWarningDelayMs`
to keep the process alive after flushing the warning. The App monitors stderr during the run,
stops the process on a restriction and reads any remaining buffered headers.

stdout = the info dict of the chosen Format: `requested_formats[]` (picture + sound) or a top-level `url`,
`protocol` (`https`, `m3u8_native`, `http_dash_segments` with `fragments[]` / `fragment_base_url`), `ext`,
`vcodec`, `acodec`, `http_headers`. The App then fetches those streams itself (`StreamEngine`). The fake
prints `FakeScenario.Resolved`. A null value returns an empty object for a format only yt-dlp can download.
Set `ResolveFailure` to report a failure instead. All three network operations use
`--retries 0 --fragment-retries 0 --extractor-retries 0 --abort-on-unavailable-fragments`.
`YtDlpFake.Calls(url)` leaves these calls out; `YtDlpFake.ResolveCalls(url)` lists them.

Download (`YtDlpEngine.DownloadArgs`):

    yt-dlp --newline --no-playlist --continue
           --progress --progress-template "download:DMPROG|%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s"
           --print "after_move:DMFILE|%(filepath)s"
           --ffmpeg-location <ffmpeg> -f <format_id> -o "<folder>/<name>.%(ext)s" -- <url>

stdout lines:

    DMPROG|downloading|<downloaded>|<total or NA>|<estimate or NA>|<speed B/s or NA>
    DMPROG|finished|<total>|<total>|NA|<speed>
    DMFILE|<absolute final path>

All on **stdout** (stderr only carries warnings/`ERROR:` lines). Unknown values print `NA`.
Byte counts are integers; speed is a float (e.g. `15117514.47725689`); estimate is `NA` when the
total is known. The Engine must set `PYTHONIOENCODING=utf-8` (ProcessRunner does) or non-ASCII
paths come out as `?` on Windows.
Failure → `ERROR: ...` on stderr, non-zero exit. Partial data lives in `<final path>.part`;
re-running with `--continue` resumes from it. `%` in the `-o` path must be escaped as `%%`.

## Scenario behaviours

- Formats JSON: `Info = {...}`.
- Progress then success: `Download = new() { TotalBytes, ProgressSteps, StepDelayMs }` (End = Success).
- Failure: `End = FakeEnd.Failure, Failure = { Stderr, ExitCode }` (after the progress steps; final file not created).
- Hang until killed: `End = FakeEnd.Hang` (after the progress steps; `.part` kept).
- Unknown total: `TotalKnown = false` (total_bytes = NA, estimate given).
- Merged Format ("video+audio"): `Streams = 2` → one progress run per stream (per-stream bytes), each
  ending in `finished`; DMFILE only after the last.
- Clean exit before the output ends: `LingerAfterExitMs = n` → after success, a helper child (the fake
  itself, `--fake-linger n`) keeps stdout/stderr open n ms, then exits on its own.

## Verified against real yt-dlp

Checked by hand with yt-dlp 2026.10.21 on Windows, 2026-12-10 (`file:///` URL + `--enable-file-urls`):
exact Download flags above → DMPROG lines then DMFILE on stdout, exit 0, final file present;
`-J` → one JSON object with `title` + `formats[]`. `--print` + `--progress` still shows progress.
Not checked: Linux, HLS.

Pause/resume (ticket 06), same version, YouTube `397+251` through the App's HTTP API, Windows:
- Pause in stream 1 → yt-dlp tree killed, `<stem>.f397.mp4.part` kept (size stable). Resume → `--continue`
  picks it up (bytes go on from the .part size, no restart).
- Pause in stream 2 → `<stem>.f397.mp4` complete + `<stem>.f251.webm.part`. Resume → yt-dlp reports stream 1
  `finished` at once (bytes = its size), then fetches stream 2. Once it got `HTTP Error 403: Forbidden` (Failed);
  Retry continued the `.part` and finished. Looks like a transient YouTube 403, not resume itself.
- Pause during the ffmpeg merge (`<stem>.temp.webm`) → resume re-merges, Done, no leftovers. Once ffmpeg
  outlived the kill for a few seconds and finished the merge (tree kill race); resume still fine.
- The fake's single `.part` for all streams is a simplification (real: one `.fNNN.<ext>.part` per stream).

Formats verified (2026-12-10, real yt-dlp 2026.10.21, Windows) via POST /api/formats: YouTube video →
`395+251` 240p, `278+251` 144p, `251` audio only; direct .mp4 → one `mp4` Format, no codecs/size (generic
extractor), and `-f bestaudio` fails there. Unsupported URL → exit 1,
`ERROR: Unsupported URL`. A Python deprecation notice appears on stderr even on success.

Audio-only without a separate audio stream (`dm:extract-audio` → `-f bestaudio/best -x`), same version,
2026-12-10, Windows, through the App's HTTP API on a direct .mp4 (samplelib `sample-5s.mp4`): Done,
DMFILE = the extracted `<stem>.m4a` (aac), no `.mp4` left. A .mp4 with no audio track fails with
`Postprocessing: WARNING: unable to obtain file audio codec with ffprobe`. The fake ignores `-x`:
script the extracted extension as `Ext` (e.g. `m4a`).

Download (ticket 02), same version, YouTube `-f 160+139` through the App's HTTP API: two DMPROG runs (one per
stream, bytes restart at 0, each ends `finished`), then one DMFILE with the merged file; non-ASCII
title round-trips into the file name. The Engine sums bytes across streams (percent dips once at the
switch). Merged partials are expected as `<stem>.fNNN.<ext>.part` (not checked). Failure: stderr
`ERROR: [youtube] <id>: Requested format is not available...`, exit 1; the Engine takes the last
`ERROR:` line (stderr also carries non-ERROR lines despite `--no-warnings`).

## Player headers (hosting sites)

List Formats and Download may also carry, before `--`:

    --referer <url> --user-agent <ua> --add-headers "Origin:<origin>" --plugin-dirs <dir> --cookies <netscape cookie file>

`--plugin-dirs` comes only with `--cookies`: it loads the App's plugin that keeps the cookies on their exact host
(the fake ignores it).

The fake records each call's cookie file contents in `<dir>/<key(url)>.cookies.txt` (the App deletes the file once
yt-dlp exits) → `YtDlpFake.CookieFiles(url)`. `FakeDownload.ContentFrom` copies a real file (e.g. an MPEG-TS) into
the final file, for the remux tests.
