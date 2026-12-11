# 01: App skeleton + pairing

Spec: `.scratch/video-download-v1/spec.md`

**What to build:** The App starts on Windows and Linux, generates a token on first run, listens on 127.0.0.1 only, and answers a Health request when the token is right. If yt-dlp or ffmpeg can't be found, startup fails with a clear message. Includes the test project with the in-process test host and the fake yt-dlp executable (Seam B) that later tickets reuse.

**Blocked by:** None (can start immediately)

**Status:** ready-for-agent

- [ ] App runs from one solution on Windows and Linux
- [ ] Settings: download folder, port, token, yt-dlp path, ffmpeg path; token generated and persisted on first run and printed to the console
- [ ] Binds to 127.0.0.1 only
- [ ] Health returns OK with correct token, 401 without or with wrong token
- [ ] CORS allows chrome-extension origins
- [ ] Missing yt-dlp or ffmpeg → clear startup error naming the missing tool
- [ ] Test project: in-process test host + scriptable fake yt-dlp executable
- [ ] Tests through the HTTP API cover the above

**Shared contract for later tickets (02, 03 build on this in parallel):**

- Target .NET 10 (`global.json` pins it).
- Fake yt-dlp is a tiny C# console app in the test suite. Behaviour picked by env var / scenario file, never by editing its code. Scenarios: formats JSON, progress lines then success, failure (stderr + non-zero exit), hang until killed. Design it so 02 and 03 only add scenario data, not restructure it.
- Engine talks to yt-dlp in machine-readable mode only: JSON metadata for Formats, a progress template for progress lines. Fake emits exactly that shape. Document the exact flags + line format in a short note next to the fake.
- Tests point the yt-dlp path setting at the fake's built apphost (`.exe` on Windows, no extension on Linux); fixture resolves name per OS and ensures it's built.
- Engine module skeleton exists (interface + process runner) even if 01 only uses it for the startup check.
