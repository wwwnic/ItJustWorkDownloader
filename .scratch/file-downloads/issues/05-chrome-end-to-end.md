# 05: Check in real Chrome

Spec: `.scratch/file-downloads/spec.md`

**What to build:** In real Chrome (Chrome for Testing in the cloud), a download from a local test page is captured and completed by the App with Segments; the same with a server without ranges; offline App → Chrome keeps it; App refusal → Chrome restarts it once; switch off → Chrome keeps it; notification click opens the page; Detected Videos still work. Windows checked by hand by the user afterwards.

**Blocked by:** 03, 04

**Status:** ready-for-agent

- [ ] Captured download with ranges → Done, byte-identical, Chrome's entry erased
- [ ] Captured download without ranges → Done over one connection
- [ ] App offline → Chrome keeps the download
- [ ] App refuses (422) → Chrome restarts it, not captured twice
- [ ] Switch off → Chrome keeps the download
- [ ] Detected Videos flow unchanged
