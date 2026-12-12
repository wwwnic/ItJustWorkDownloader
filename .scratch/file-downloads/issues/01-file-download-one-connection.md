# 01: File Download over one connection

Spec: `.scratch/file-downloads/spec.md`

**What to build:** A File Download can be created through the HTTP API with a URL (plus page URL, referrer, cookies, user agent, suggested name). The App probes the URL first: unreachable → 422 and nothing created; reachable → the File Download joins the Download List and is fetched over one connection into a partial file, then renamed to its final name. It follows the existing states and actions (pause, resume from the start, retry, delete with file, open folder) and counts in the max-3 rule. The web page shows it with a file icon.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] Create File Download: 201 + File Download; probe failure (403/404/500/network/timeout) → 422 `unreachable`; missing or non-http URL → 400
- [ ] Download kind stored (existing rows are videos), shown in List Downloads
- [ ] Name: Content-Disposition, else suggested name, else URL's last part; sanitised; clash suffix
- [ ] Partial file "stem.ext.part" until complete, then the final file; byte-identical to the served file
- [ ] Cookies, referrer and user agent sent on every request; cookies cleared once Done or deleted
- [ ] Pause / resume / retry / delete (with partials) / open folder work; App startup → Paused
- [ ] Max 3 at once across both kinds
- [ ] Page: file icon vs video icon, Format label "1 connection"
- [ ] Tests via HTTP API + local file server (Seam C)
