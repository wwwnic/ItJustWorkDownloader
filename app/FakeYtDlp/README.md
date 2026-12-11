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

    yt-dlp -J --no-playlist --no-warnings -- <url>

stdout = one JSON object (yt-dlp info dict: `title`, `formats[]` with `format_id`, `ext`, `vcodec`,
`acodec`, `height`, `filesize`, `filesize_approx`, `format_note`...). The fake prints `FakeScenario.Info`
verbatim. `Info` null → `InfoFailure` (stderr + exit code).

Download (`YtDlpEngine.DownloadArgs`):

    yt-dlp --newline --no-playlist --no-warnings --continue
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

## Verified against real yt-dlp

Checked by hand with yt-dlp 2026.10.21 on Windows, 2026-12-10 (`file:///` URL + `--enable-file-urls`):
exact Download flags above → DMPROG lines then DMFILE on stdout, exit 0, final file present;
`-J` → one JSON object with `title` + `formats[]`. `--print` + `--progress` still shows progress.
Not checked: Linux, HLS, partial-resume behaviour.

Ticket 02, same version, YouTube `-f 160+139` through the App's HTTP API: two DMPROG runs (one per
stream, bytes restart at 0, each ends `finished`), then one DMFILE with the merged file; non-ASCII
title round-trips into the file name. The Engine sums bytes across streams (percent dips once at the
switch). Partials are `<stem>.f160.mp4.part` etc. Failure: stderr `ERROR: [youtube] <id>: Requested
format is not available...`, exit 1; stderr may also carry non-ERROR lines (e.g. Python deprecation)
despite `--no-warnings`, so the Engine takes the last `ERROR:` line.
