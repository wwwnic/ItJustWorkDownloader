# 01: File Download over one connection

Spec: `.scratch/file-downloads/spec.md`

**What to build:** A File Download can be created through the HTTP API with a URL (plus page URL, referrer, cookies, user agent, suggested name). The App probes the URL first: unreachable → 422 and nothing created; reachable → the File Download joins the Download List and is fetched over one connection into a partial file, then renamed to its final name. It follows the existing states and actions (pause, resume from the start, retry, delete with file, open folder) and counts in the max-3 rule. The web page shows it with a file icon.

**Blocked by:** None (can start immediately)

**Status:** resolved

- [x] Create File Download: 201 + File Download; probe failure (403/404/500/network/timeout) → 422 `unreachable`; missing or non-http URL → 400
- [x] Download kind stored (existing rows are videos), shown in List Downloads
- [x] Name: Content-Disposition, else suggested name, else URL's last part; sanitised; clash suffix
- [x] Partial file "stem.ext.part" until complete, then the final file; byte-identical to the served file
- [x] Cookies, referrer and user agent sent on every request; cookies cleared once Done or deleted
- [x] Pause / resume / retry / delete (with partials) / open folder work; App startup → Paused
- [x] Max 3 at once across both kinds
- [x] Page: file icon vs video icon, Format label "1 connection"
- [x] Tests via HTTP API + local file server (Seam C)

## Answer

API: POST `/api/downloads/file` `{url, pageUrl?, referrer?, cookies?, userAgent?, fileName?, size?}` → 201 + Download (`kind: "File"`, `formatId: "file"`, `mediaUrl` = file URL, `title` = file name). Probe failure → 422 `{error:"unreachable",message}`; bad URL → 400. No duplicate check; video duplicate check now ignores File Downloads.

File Engine (`IFileEngine`, `FileEngine`): probe = GET `Range: bytes=0-0` (15 s timeout); run = one connection into `target.part`, then renamed. Redirects followed by hand: Cookie only sent while the host is the original one. `Accept-Encoding: identity`. `DownloadProgress.Connections` feeds the Format label.

For a File Download, `OutputStem` is the full target path (with extension), reserved by `FileNames.FreeFilePath` ("name (1).ext"). Store: columns kind, referrer, cookies, user_agent (ALTER TABLE). Cookies set to null when Done (not in the API, so not asserted by tests).

Tests: `app/DownloadManager.Tests/FileDownloadTests.cs` with Seam C `Support/FileServer.cs`. Page: kind icon in `web/src/DownloadList.jsx`.
